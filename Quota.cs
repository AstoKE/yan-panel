using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace YanPanel;

public sealed record QuotaLimit(string Name, double Percent, long? Resets);
/// <summary>Bir hizmetin son okunan kotası. Okuma başarısız olursa eski değerler kalır, Error nedenini söyler.</summary>
public sealed record QuotaInfo(string Name, string Plan, QuotaLimit[] Limits, long? At, string? Error);

/// <summary>
/// Claude ve Codex kotaları. Kart gizliyken hiçbir şey okunmaz ve gönderilmez.
/// Claude: Claude Code'un oturum anahtarı diskten okunur ve yalnızca api.anthropic.com adresine gönderilir. Anahtar saklanmaz,
/// yenilenmez, kayda yazılmaz. Codex: anahtara dokunulmaz, kota Codex'in kendi programına sorulur.
/// </summary>
public sealed class Quota(Store store)
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(5);
    private readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(15) };
    private volatile QuotaInfo? _claude, _codex;
    private DateTime _claudeDue, _codexDue;
    private int _claudeFails;
    private string? _refused;

    public QuotaInfo[]? Current
    {
        get
        {
            if (Off) return null;
            var all = new[] { _claude, _codex }.OfType<QuotaInfo>().ToArray();
            return all.Length == 0 ? null : all;
        }
    }
    private bool Off => store.Read(s => s.Hidden.Contains("quota"));

    private static string Home(string variable, string folder) =>
        Environment.GetEnvironmentVariable(variable) is { Length: > 0 } d ? d : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), folder);

    // ---- Claude
    public async Task ReadClaude()
    {
        if (Off) return;
        var file = Path.Combine(Home("CLAUDE_CONFIG_DIR", ".claude"), ".credentials.json");
        if (!File.Exists(file)) { _claude = null; return; }
        // Kota yenilenme anı geçtiyse sıradaki okumayı bekleme
        if (DateTime.UtcNow < _claudeDue && !(_claudeFails == 0 && Passed(_claude))) return;

        string token, plan; long expires;
        try
        {
            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(file));
            if (Get(doc.RootElement, "claudeAiOauth") is not { ValueKind: JsonValueKind.Object } o || Text(o, "accessToken") is not { Length: > 0 } t) { _claude = null; return; }
            (token, plan, expires) = (t, Title(Text(o, "subscriptionType")), (long)(Num(o, "expiresAt") ?? 0));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return; } // Claude Code o an yazıyor olabilir

        if (token == _refused || expires > 0 && expires <= Now) { _claude = Keep(_claude, "Claude", plan, "Oturumun süresi dolmuş. Claude Code'u açınca yenilenir."); return; }

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.anthropic.com/api/oauth/usage");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Headers.Add("anthropic-beta", "oauth-2025-04-20");
            using var res = await _http.SendAsync(req);
            if (res.StatusCode == HttpStatusCode.Unauthorized) { _refused = token; _claude = Keep(_claude, "Claude", plan, "Oturum kabul edilmedi. Claude Code'u açınca yenilenir."); return; }
            if (!res.IsSuccessStatusCode)
            {
                Failed(res.Headers.RetryAfter?.Delta ?? (res.Headers.RetryAfter?.Date is { } d ? d - DateTimeOffset.UtcNow : null));
                _claude = Keep(_claude, "Claude", plan, res.StatusCode == HttpStatusCode.TooManyRequests ? "Çok sık soruldu, birazdan yeniden denenecek." : $"Kota alınamadı (HTTP {(int)res.StatusCode}).");
                return;
            }
            using var body = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            var limits = ClaudeLimits(body.RootElement);
            if (limits.Length == 0) { Failed(null); _claude = Keep(_claude, "Claude", plan, "Kota yanıtı tanınmadı."); return; }
            _claude = new("Claude", plan, limits, Now, null);
            _claudeFails = 0;
            _claudeDue = DateTime.UtcNow + Every;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException) { Failed(null); _claude = Keep(_claude, "Claude", plan, "Anthropic'e ulaşılamadı."); }

        void Failed(TimeSpan? wait)
        {
            var back = TimeSpan.FromMinutes(Math.Min(60, 2 * Math.Pow(2, _claudeFails++)));
            _claudeDue = DateTime.UtcNow + (wait > back ? wait.Value : back);
        }
    }

    public static QuotaLimit[] ClaudeLimits(JsonElement root)
    {
        var list = new List<QuotaLimit>();
        if (Get(root, "limits") is { ValueKind: JsonValueKind.Array } limits)
            foreach (var l in limits.EnumerateArray())
            {
                if ((Num(l, "percent_precise") ?? Num(l, "percent")) is not { } p) continue;
                var model = Text(Get(Get(l, "scope"), "model"), "display_name");
                var name = Text(l, "group") == "session" ? "5 saatlik" : Text(l, "kind") == "weekly_scoped" && model is null ? "Haftalık, modele özel" : "Haftalık";
                list.Add(new(model is null ? name : $"{name}, {model}", Math.Max(0, p), Date(l)));
            }
        if (list.Count == 0)
            foreach (var (key, name) in new[] { ("five_hour", "5 saatlik"), ("seven_day", "Haftalık"), ("seven_day_opus", "Haftalık, Opus"), ("seven_day_sonnet", "Haftalık, Sonnet") })
                if (Get(root, key) is { ValueKind: JsonValueKind.Object } w && Num(w, "utilization") is { } p) list.Add(new(name, Math.Max(0, p), Date(w)));
        return [.. list];

        static long? Date(JsonElement e) => DateTimeOffset.TryParse(Text(e, "resets_at"), CultureInfo.InvariantCulture, out var d) ? d.ToUnixTimeMilliseconds() : null;
    }

    // ---- Codex
    public async Task ReadCodex()
    {
        if (Off) return;
        if (!File.Exists(Path.Combine(Home("CODEX_HOME", ".codex"), "auth.json"))) { _codex = null; return; }
        if (DateTime.UtcNow < _codexDue && !(_codex?.Error is null && Passed(_codex))) return;
        _codexDue = DateTime.UtcNow + Every;
        if (FindCodex() is not { } exe) { _codex = null; return; }
        try { _codex = CodexLimits(await AskCodex(exe)); }
        catch (Exception e) when (e is IOException or OperationCanceledException or JsonException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Once("Codex kotası", e);
            _codex = Keep(_codex, "Codex", "", "Codex'ten kota alınamadı.");
        }
    }

    /// <summary>PATH'teki, VS Code eklentisindeki ya da Codex uygulamasının indirdiği codex.exe; birden çoksa en yenisi.</summary>
    private static string? FindCodex()
    {
        var found = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(d => Path.Combine(d.Trim('"', ' '), "codex.exe")).Where(File.Exists).ToList();
        void Look(string root, string pattern, string rest)
        {
            if (Directory.Exists(root)) found.AddRange(Directory.GetDirectories(root, pattern).Select(d => Path.Combine(d, rest)).Where(File.Exists));
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var editor in new[] { ".vscode", ".vscode-insiders", ".cursor", ".windsurf" })
            Look(Path.Combine(home, editor, "extensions"), "openai.chatgpt-*", @"bin\windows-x86_64\codex.exe");
        Look(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"OpenAI\Codex\bin"), "*", "codex.exe");
        Look(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"npm\node_modules\@openai"), "codex*", @"vendor\x86_64-pc-windows-msvc\codex\codex.exe");
        return found.OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
    }

    private async Task<JsonElement> AskCodex(string exe)
    {
        var info = new ProcessStartInfo(exe, "app-server") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = store.Dir };
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var p = Process.Start(info) ?? throw new IOException("Codex başlatılamadı");
        try
        {
            p.ErrorDataReceived += (_, _) => { }; // dolup programı bekletmesin; içeriği saklanmaz
            p.BeginErrorReadLine();
            await Send(new { id = 1, method = "initialize", @params = new { clientInfo = new { name = "yanpanel", title = "Yan Panel", version = "1.1" } } });
            await Answer(1);
            await Send(new { method = "initialized" });
            await Send(new { id = 2, method = "account/rateLimits/read" });
            return await Answer(2);
        }
        finally { try { p.Kill(true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { } }

        async Task Send(object o) { await p.StandardInput.WriteLineAsync(JsonSerializer.Serialize(o).AsMemory(), limit.Token); await p.StandardInput.FlushAsync(limit.Token); }
        async Task<JsonElement> Answer(int id)
        {
            while (await p.StandardOutput.ReadLineAsync(limit.Token) is { } line)
            {
                JsonDocument doc;
                try { doc = JsonDocument.Parse(line); } catch (JsonException) { continue; }
                using (doc)
                {
                    if (Get(doc.RootElement, "method").ValueKind != JsonValueKind.Undefined || Num(doc.RootElement, "id") != id) continue;
                    var r = Get(doc.RootElement, "result");
                    return r.ValueKind == JsonValueKind.Object ? r.Clone() : throw new IOException("Codex isteği geri çevirdi");
                }
            }
            throw new IOException("Codex yanıt vermeden kapandı");
        }
    }

    public static QuotaInfo CodexLimits(JsonElement result)
    {
        var rate = Get(Get(result, "rateLimitsByLimitId"), "codex");
        if (rate.ValueKind != JsonValueKind.Object) rate = Get(result, "rateLimits");
        var list = new List<QuotaLimit>();
        foreach (var key in new[] { "primary", "secondary" })
        {
            var w = Get(rate, key);
            if (Num(w, "usedPercent") is not { } p) continue;
            var min = Num(w, "windowDurationMins") ?? 0;
            var name = min == 10080 ? "Haftalık" : min >= 1440 ? $"{min / 1440:0} günlük" : min > 0 ? $"{min / 60:0.#} saatlik" : "Kota";
            list.Add(new(name, Math.Max(0, p), Num(w, "resetsAt") is { } r ? (long)r * 1000 : null));
        }
        if (list.Count == 0) throw new JsonException("Codex yanıtında kota yok");
        return new("Codex", Title(Text(rate, "planType")), [.. list], Now, null);
    }

    // ---- ortak
    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private static bool Passed(QuotaInfo? q) => q is { At: { } at } && Now - at > 60_000 && q.Limits.Any(l => l.Resets is { } r && r > at && r < Now - 5000);
    private static QuotaInfo Keep(QuotaInfo? old, string name, string plan, string error) => old is null ? new(name, plan, [], null, error) : old with { Error = error };
    private static string Title(string? s) => string.IsNullOrEmpty(s) ? "" : char.ToUpperInvariant(s[0]) + s[1..].Replace('_', ' ');
    private static JsonElement Get(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) ? v : default;
    private static string? Text(JsonElement e, string k) => Get(e, k) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
    private static double? Num(JsonElement e, string k) => Get(e, k) is { ValueKind: JsonValueKind.Number } v ? v.GetDouble() : null;
}
