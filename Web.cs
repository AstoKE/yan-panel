using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace YanPanel;

/// <summary>
/// Paneli iki ayrı kapıdan sunar. Yerel kapı yalnızca bu bilgisayardan açılır ve her şeyi yapabilir.
/// Ağ kapısı varsayılan olarak kapalıdır, anahtar ister; ayarlara ve işlem kapatmaya izin vermez.
/// </summary>
public sealed class Web(Hub hub, Store store)
{
    private const string Cookie = "yanpanel";
    private WebApplication? _local, _lan;
    private readonly SemaphoreSlim _lanGate = new(1, 1);
    /// <summary>Ağ kapısının dinlediği adres; --ag-adresi ile tek bir adrese daraltılabilir.</summary>
    public IPAddress LanBind { get; init; } = IPAddress.Any;
    public string? LanError { get; private set; }
    public int Port { get; private set; }

    public sealed record MediaReq(string Action);
    public sealed record VolumeReq(int? Level, bool? Muted);
    public sealed record DeviceReq(string Id);
    public sealed record AppReq(string Id, string Do);
    public sealed record MicReq(bool Muted);
    public sealed record MixReq(string Id, int? Level, bool? Muted);
    public sealed record TimerReq(string Do, int Minutes = 0);
    public sealed record KillReq(string Name);
    public sealed record SettingsReq(string? Theme, List<string>? Hidden, City? City, bool ClearCity = false, Dictionary<string, List<List<string>>>? Layouts = null, Dictionary<string, int>? Sizes = null);
    public sealed record LanReq(bool? On, bool NewKey = false);

    public async Task StartLocal(int wanted)
    {
        for (var p = wanted; ; p++)
        {
            var app = Build(false, p);
            try { await app.StartAsync(); _local = app; Port = p; return; }
            catch (IOException) when (p < wanted + 20) { await app.DisposeAsync(); } // port dolu: sıradakini dene
        }
    }

    public async Task ApplyLan()
    {
        await _lanGate.WaitAsync();
        try
        {
            if (_lan is { } old) { _lan = null; await old.StopAsync(); await old.DisposeAsync(); }
            LanError = null;
            var (on, port) = store.Read(s => (s.Lan, s.LanPort));
            if (!on) return;
            var app = Build(true, port);
            try { await app.StartAsync(); _lan = app; }
            catch (Exception e) when (e is IOException or SocketException) { await app.DisposeAsync(); LanError = $"{port} portunu başka bir program kullanıyor."; }
        }
        finally { _lanGate.Release(); }
    }

    private WebApplication Build(bool lan, int port)
    {
        var b = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        b.Logging.ClearProviders();
        b.WebHost.ConfigureKestrel(o => { o.Listen(lan ? LanBind : IPAddress.Loopback, port); o.AddServerHeader = false; o.Limits.MaxRequestBodySize = 64 << 10; });
        b.WebHost.UseShutdownTimeout(TimeSpan.FromSeconds(1));
        var app = b.Build();

        app.Use(async (ctx, next) =>
        {
            var host = ctx.Request.Host.Host;
            // Yabancı bir site kendi alan adını bu bilgisayara yönlendirip paneli okuyamasın
            if (lan ? !IPAddress.TryParse(host, out _) : host is not ("127.0.0.1" or "localhost")) { ctx.Response.StatusCode = 421; return; }
            var h = ctx.Response.Headers;
            h["X-Content-Type-Options"] = "nosniff"; h["Referrer-Policy"] = "no-referrer"; h["X-Frame-Options"] = "DENY"; h.CacheControl = "no-store";
            h["Content-Security-Policy"] = "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; manifest-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
            if (!HttpMethods.IsGet(ctx.Request.Method) && (ctx.Request.Headers["X-Yan-Panel"] != "1" || ctx.Request.Headers["Sec-Fetch-Site"].ToString() is not ("" or "same-origin")))
            { ctx.Response.StatusCode = 403; return; }
            if (lan && ctx.Request.Path != "/giris" && !Same(ctx.Request.Cookies[Cookie]))
            { ctx.Response.StatusCode = 401; ctx.Response.ContentType = "text/html; charset=utf-8"; await ctx.Response.WriteAsync("<!doctype html><meta name=viewport content='width=device-width'><title>Yan Panel</title><p style='font:18px system-ui;padding:2em'>Bu cihaz eşleştirilmemiş. Bilgisayardaki panelde Ayarlar → Telefon ve diğer cihazlar bölümündeki QR kodunu okut."); return; }
            try { await next(); }
            catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested) { }
        });

        if (lan) app.MapGet("/giris", (HttpContext c, string? k) =>
        {
            if (!Same(k)) return Results.Text("Bağlantı geçersiz. Bilgisayardaki panelden yeni QR kodunu okut.", statusCode: 403);
            c.Response.Cookies.Append(Cookie, k!, new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Lax, MaxAge = TimeSpan.FromDays(365), Path = "/" });
            return Results.Redirect("/");
        });

        foreach (var (path, file, type) in new[] { ("/", "index.html", "text/html"), ("/panel.css", "panel.css", "text/css"), ("/panel.js", "panel.js", "text/javascript"), ("/manifest.json", "manifest.json", "application/manifest+json") })
        {
            var bytes = Embedded("web/" + file);
            app.MapGet(path, () => Results.Bytes(bytes, type + "; charset=utf-8"));
        }
        app.MapGet("/ikon.png", () => Results.Bytes(IconPng.Value, "image/png"));

        app.MapGet("/api/durum", () => Results.Text($"{{\"local\":{(lan ? "false" : "true")},\"prefs\":{Prefs()},\"history\":{System.Text.Json.JsonSerializer.Serialize(hub.History(), Hub.Json)},\"now\":{hub.Latest}}}", "application/json"));
        app.MapGet("/api/akis", async (HttpContext c) =>
        {
            c.Response.ContentType = "text/event-stream";
            using var both = CancellationTokenSource.CreateLinkedTokenSource(c.RequestAborted, app.Lifetime.ApplicationStopping);
            try { while (true) { var json = await hub.Next().WaitAsync(both.Token); await c.Response.WriteAsync($"data: {json}\n\n", both.Token); await c.Response.Body.FlushAsync(both.Token); } }
            catch (OperationCanceledException) { }
        });
        app.MapGet("/api/kapak", () => hub.Media.Art is { } a ? Results.Bytes(a.Bytes, a.Type) : Results.NotFound());
        app.MapGet("/api/tercihler", () => Results.Text(Prefs(), "application/json"));

        app.MapPost("/api/medya", async (MediaReq r) => Results.Json(new { ok = await hub.Media.Do(r.Action) }));
        app.MapPost("/api/ses", (VolumeReq r) => Results.Json(new { ok = hub.Audio.Set(r.Level, r.Muted) }));
        app.MapPost("/api/aygit", (DeviceReq r) => { var ok = hub.Devices.Use(r.Id); hub.Audio.Recheck(); return Results.Json(new { ok }); });
        app.MapPost("/api/mikrofon", (MicReq r) => { hub.Devices.Mute(r.Muted); return Results.Json(hub.Devices.Current); });
        app.MapPost("/api/karistirici", (MixReq r) => Results.Json(new { ok = hub.Mixer.Set(r.Id, r.Level, r.Muted) }));
        app.MapPost("/api/sayac", (TimerReq r) => Results.Json(new { ok = hub.Countdown.Do(r.Do, r.Minutes), timer = hub.Countdown.Current }));
        app.MapGet("/api/simge", (HttpContext c, string id) =>
        {
            if (hub.Apps.Icon(id, lan) is not { } b) return Results.NotFound();
            c.Response.Headers.CacheControl = "private, max-age=86400";
            return Results.Bytes(b, "image/png");
        });
        app.MapPost("/api/yapilacaklar", (List<Todo> list) =>
        {
            if (list.Count > 100 || list.Any(t => t?.Text is null || t.Text.Length > 200)) return Results.BadRequest();
            store.Change(s => s.Todos = list);
            return Results.Json(new { ok = true });
        });
        if (lan) return app;

        // ---- buradan sonrası yalnızca bu bilgisayardan
        app.MapPost("/api/kapat", (KillReq r) => { var (ok, bad) = Hub.Kill(r.Name); return Results.Json(new { ended = ok, failed = bad }); });
        app.MapGet("/api/uygulamalar", () => Results.Json(store.Read(s => s.Files.ToArray()).Concat(hub.Apps.Catalog()).Select(a => new { id = a.Id, name = a.Name, admin = a.Admin })));
        app.MapPost("/api/favoriler", async (List<string> ids) => { await hub.Apps.SetFavorites(ids); return Results.Json(hub.Apps.Current); });
        app.MapPost("/api/uygulama", async (AppReq r) => r.Do switch
        {
            "ac" => Results.Json(new { error = hub.Apps.Open(r.Id) }),
            "kapat" or "zorla" => await hub.Apps.Close(r.Id, r.Do == "zorla") is { } left ? Results.Json(new { left }) : Results.NotFound(),
            _ => Results.BadRequest(),
        });
        app.MapPost("/api/ayarlar", (SettingsReq r) =>
        {
            if (r.City is { } c && (c.Lat is < -90 or > 90 || c.Lon is < -180 or > 180)) return Results.BadRequest();
            if (r.Layouts is { } l && (l.Count > 4 || l.Any(x => x.Value is null || x.Value.Count > 4 || x.Value.Any(c => c is null || c.Count > 40 || c.Any(i => i is null || i.Length > 20)))) || r.Sizes is { Count: > 40 }) return Results.BadRequest();
            store.Change(s =>
            {
                if (r.Layouts is not null) s.Layouts = r.Layouts;
                if (r.Sizes is not null) s.Sizes = r.Sizes;
                if (r.Theme is "koyu" or "acik" or "sistem") s.Theme = r.Theme;
                if (r.Hidden is not null) s.Hidden = r.Hidden.Where(x => x.Length < 20).Distinct().Take(20).ToList();
                if (r.City is not null) s.City = r.City; else if (r.ClearCity) s.City = null;
            });
            if (r.City is not null || r.ClearCity) hub.WeatherChanged();
            return Results.Text(Prefs(), "application/json");
        });
        app.MapPost("/api/takvim", async (List<string> urls) => Results.Json(new { error = await hub.Agenda.Set([.. urls.Select(u => u.Trim()).Where(u => u.Length > 0).Distinct()]) }));
        app.MapGet("/api/sehir", async (string q) =>
        {
            if (q.Trim().Length < 2) return Results.Json(Array.Empty<object>());
            try { return Results.Json(await hub.FindCity(q.Trim())); }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { return Results.StatusCode(502); }
        });
        app.MapGet("/api/ag", () => Results.Json(LanState()));
        app.MapPost("/api/ag", async (LanReq r) =>
        {
            store.Change(s => { if (r.On is { } on) s.Lan = on; if (r.NewKey) s.LanKey = Store.NewKey(); });
            await ApplyLan();
            return Results.Json(LanState());
        });
        return app;
    }

    private string Prefs() => store.Read(s => System.Text.Json.JsonSerializer.Serialize(new { theme = s.Theme, hidden = s.Hidden, city = s.City?.Name, todos = s.Todos, layouts = s.Layouts, sizes = s.Sizes, calendars = s.Calendars.Count }, Hub.Json));

    private object LanState()
    {
        var (on, port, key) = store.Read(s => (s.Lan, s.LanPort, s.LanKey));
        var ip = LanAddress();
        var url = _lan is not null && ip is not null ? $"http://{ip}:{port}/giris?k={key}" : null;
        string? qr = null;
        if (url is not null)
        {
            using var g = new QRCoder.QRCodeGenerator();
            using var d = g.CreateQrCode(url, QRCoder.QRCodeGenerator.ECCLevel.M);
            qr = "data:image/png;base64," + Convert.ToBase64String(new QRCoder.PngByteQRCode(d).GetGraphic(6));
        }
        return new { on, url, qr, error = on && url is null ? LanError ?? "Bilgisayar bir ev ağına bağlı görünmüyor." : null };
    }

    private static string? LanAddress()
    {
        var idx = Sys.InternetInterface();
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            try
            {
                var p = n.GetIPProperties();
                if (p.GetIPv4Properties()?.Index == idx) return p.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString();
            }
            catch (NetworkInformationException) { }
        }
        return null;
    }

    private bool Same(string? given) => given is not null && CryptographicOperations.FixedTimeEquals(
        SHA256.HashData(Encoding.UTF8.GetBytes(given)), SHA256.HashData(Encoding.UTF8.GetBytes(store.Read(s => s.LanKey))));

    public static byte[] Embedded(string name)
    {
        using var s = typeof(Web).Assembly.GetManifestResourceStream(name) ?? throw new FileNotFoundException(name);
        using var m = new MemoryStream(); s.CopyTo(m); return m.ToArray();
    }
    private static readonly Lazy<byte[]> IconPng = new(() =>
    {
        using var i = new Icon(new MemoryStream(Embedded("yanpanel.ico")), 256, 256);
        using var bmp = i.ToBitmap(); using var m = new MemoryStream();
        bmp.Save(m, System.Drawing.Imaging.ImageFormat.Png); return m.ToArray();
    });
}
