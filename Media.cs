using System.Security.Cryptography;
using NAudio.CoreAudioApi;
using Windows.Media.Control;
using Windows.Storage.Streams;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace YanPanel;

/// <summary>Windows'un ortam oturumları: Spotify, tarayıcı, oynatıcılar.</summary>
public sealed class Media
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private string _key = "";
    private int _tries;
    private volatile Cover? _cover;
    public sealed record Cover(string Id, byte[] Bytes, string Type);
    public Cover? Art => _cover;
    public object? Current { get; private set; }

    private async Task<GlobalSystemMediaTransportControlsSession?> Session()
    {
        _manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        // Çalan bir oturum varsa o, yoksa Windows'un seçtiği
        return _manager.GetSessions().FirstOrDefault(s => s.GetPlaybackInfo()?.PlaybackStatus == Status.Playing) ?? _manager.GetCurrentSession();
    }

    public async Task Refresh()
    {
        try
        {
            var s = await Session();
            if (s is null) { Current = null; _cover = null; _key = ""; return; }
            var p = await s.TryGetMediaPropertiesAsync();
            var info = s.GetPlaybackInfo(); var line = s.GetTimelineProperties();
            var playing = info.PlaybackStatus == Status.Playing;
            var key = $"{s.SourceAppUserModelId}|{p.Title}|{p.Artist}";
            if (key != _key) { _key = key; _tries = 0; _cover = null; }
            // Kapak bazı uygulamalarda şarkıdan birkaç saniye sonra gelir
            if (_cover is null && _tries++ < 6 && p.Thumbnail is not null) _cover = await ReadCover(p.Thumbnail);
            var len = (line.EndTime - line.StartTime).TotalSeconds;
            var pos = line.Position.TotalSeconds;
            if (playing && line.LastUpdatedTime.Year > 2000) pos += (DateTimeOffset.Now - line.LastUpdatedTime).TotalSeconds;
            Current = string.IsNullOrWhiteSpace(p.Title) ? null : new
            {
                title = p.Title, artist = p.Artist, album = p.AlbumTitle, app = AppName(s.SourceAppUserModelId), playing,
                length = Math.Round(len), position = Math.Round(Math.Clamp(pos, 0, Math.Max(len, 0))),
                cover = _cover?.Id,
                canPrev = info.Controls.IsPreviousEnabled, canNext = info.Controls.IsNextEnabled,
            };
        }
        catch { _manager = null; Current = null; throw; }
    }

    private static async Task<Cover?> ReadCover(IRandomAccessStreamReference r)
    {
        using var s = await r.OpenReadAsync();
        if (s.Size is 0 or > 8_000_000) return null;
        using var ms = new MemoryStream();
        await s.AsStreamForRead().CopyToAsync(ms);
        var b = ms.ToArray();
        var type = b.Length > 4 && b[0] == 0x89 && b[1] == 0x50 ? "image/png" : b.Length > 2 && b[0] == 0xFF && b[1] == 0xD8 ? "image/jpeg" : null;
        return type is null ? null : new Cover(Convert.ToHexString(SHA256.HashData(b))[..16], b, type);
    }

    private static string AppName(string id)
    {
        var n = id.Contains('!') ? id.Split('!')[^1] : Path.GetFileName(id);
        if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n[..^4];
        return n.ToLowerInvariant() switch { "msedge" => "Edge", "308046b0af4a39cb" => "Firefox", "app" => id.Split('_')[0].Split('.')[^1], _ => n.Length > 0 ? char.ToUpperInvariant(n[0]) + n[1..] : id };
    }

    public async Task<bool> Do(string action)
    {
        var s = await Session();
        if (s is null) return false;
        return action switch
        {
            "oynat" => await s.TryTogglePlayPauseAsync(),
            "sonraki" => await s.TrySkipNextAsync(),
            "onceki" => await s.TrySkipPreviousAsync(),
            _ => false,
        };
    }
}

/// <summary>
/// Varsayılan ses çıkışının düzeyi. Cihazı ve adını baştan sormak her seferinde yaklaşık 0,1 sn işlemci harcadığı için cihaz
/// açık tutulur; varsayılan çıkışın değişip değişmediğine üç saniyede bir bakılır.
/// </summary>
public sealed class Audio
{
    private readonly object _gate = new();
    private MMDeviceEnumerator? _list;
    private MMDevice? _device;
    private string _name = "";
    private long _checked;

    private T? With<T>(Func<MMDevice, T> f) where T : class
    {
        lock (_gate)
        {
            try
            {
                if (_device is null || Environment.TickCount64 - _checked > 3000)
                {
                    _checked = Environment.TickCount64;
                    _list ??= new MMDeviceEnumerator();
                    if (!_list.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)) { Drop(); return null; }
                    var d = _list.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                    if (_device is null || d.ID != _device.ID) { Drop(); _device = d; _name = d.FriendlyName; }
                    else d.Dispose();
                }
                return f(_device);
            }
            catch (System.Runtime.InteropServices.COMException) { Drop(); return null; } // cihaz tam o anda çıkarıldı
        }
    }
    /// <summary>Varsayılan çıkış az önce değişti: sıradaki okumada yeniden bak.</summary>
    public void Recheck() { lock (_gate) _checked = 0; }
    private void Drop() { _device?.Dispose(); _device = null; }

    public object? Read() => With<object>(d => new { name = _name, level = (int)Math.Round(d.AudioEndpointVolume.MasterVolumeLevelScalar * 100), muted = d.AudioEndpointVolume.Mute });
    public bool Set(int? level, bool? mute) => With<object>(d =>
    {
        if (level is { } l) d.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(l, 0, 100) / 100f;
        if (mute is { } m) d.AudioEndpointVolume.Mute = m;
        return _name;
    }) is not null;
}

/// <summary>Takılı ses giriş ve çıkış aygıtları; Windows'un varsayılan aygıtını değiştirir.</summary>
public sealed class AudioDevices
{
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _names = new(); // adı sormak yavaş, bir kez sorulur
    private volatile object? _current;
    public object? Current => _current;

    public Task Refresh()
    {
        lock (_gate)
        {
            using var list = new MMDeviceEnumerator();
            var (outs, o) = Read(list, DataFlow.Render); var (ins, i) = Read(list, DataFlow.Capture);
            _current = new { outs, @out = o, ins, @in = i, muted = MicMuted(list) };
        }
        return Task.CompletedTask;
    }

    private (object[] All, string? Current) Read(MMDeviceEnumerator list, DataFlow flow)
    {
        var all = new List<(string Id, string Name)>();
        foreach (var d in list.EnumerateAudioEndPoints(flow, DeviceState.Active))
            using (d)
            {
                if (!_names.TryGetValue(d.ID, out var name)) _names[d.ID] = name = d.FriendlyName;
                all.Add((d.ID, name));
            }
        string? now = null;
        if (list.HasDefaultAudioEndpoint(flow, Role.Multimedia)) using (var d = list.GetDefaultAudioEndpoint(flow, Role.Multimedia)) now = d.ID;
        return (all.OrderBy(a => a.Name, StringComparer.CurrentCulture).Select(a => (object)new { id = a.Id, name = a.Name }).ToArray(), now);
    }

    /// <summary>Bütün mikrofonlar kapalıysa true, biri bile açıksa false, mikrofon yoksa null.</summary>
    private static bool? MicMuted(MMDeviceEnumerator list)
    {
        bool? all = null;
        foreach (var d in list.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)) using (d) all = (all ?? true) && d.AudioEndpointVolume.Mute;
        return all;
    }

    /// <summary>Programlar farklı mikrofon seçmiş olabilir; o yüzden takılı mikrofonların hepsi birden kapanır ya da açılır.</summary>
    public void Mute(bool on)
    {
        lock (_gate)
        {
            using var list = new MMDeviceEnumerator();
            foreach (var d in list.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)) using (d) d.AudioEndpointVolume.Mute = on;
            Refresh();
        }
    }

    /// <summary>Aygıtı üç rolde de (genel, müzik, görüşme) varsayılan yapar; Windows ayarlarındaki seçimle aynıdır.</summary>
    public bool Use(string id)
    {
        lock (_gate)
        {
            using (var list = new MMDeviceEnumerator())
            {
                var known = false;
                foreach (var d in list.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active)) using (d) known |= d.ID == id;
                if (!known) return false;
            }
            var config = (IPolicyConfig)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9"))!)!;
            var ok = true;
            for (var role = 0; role < 3; role++) ok &= config.SetDefaultEndpoint(id, role) == 0;
            System.Runtime.InteropServices.Marshal.ReleaseComObject(config);
            Refresh();
            return ok;
        }
    }

    // Windows'un belgelenmemiş ama yıllardır değişmeyen arayüzü; ses ayarlarının kendisi de bunu kullanır
    [System.Runtime.InteropServices.ComImport, System.Runtime.InteropServices.Guid("f8679f50-850a-41cf-9c72-430f290290c8"), System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        void GetMixFormat(); void GetDeviceFormat(); void ResetDeviceFormat(); void SetDeviceFormat(); void GetProcessingPeriod(); void SetProcessingPeriod();
        void GetShareMode(); void SetShareMode(); void GetPropertyValue(); void SetPropertyValue();
        [System.Runtime.InteropServices.PreserveSig] int SetDefaultEndpoint([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] string id, int role);
    }
}

/// <summary>Windows ses karıştırıcısı: ses çıkaran her programın kendi düzeyi.</summary>
public sealed class Mixer(Store store)
{
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _titles = new(StringComparer.OrdinalIgnoreCase);
    private volatile object? _current;
    public object? Current => _current;

    public Task Refresh()
    {
        if (store.Read(s => s.Hidden.Contains("mixer"))) { _current = null; return Task.CompletedTask; }
        var found = new Dictionary<string, (float Level, bool Muted, bool Active)>(StringComparer.OrdinalIgnoreCase);
        Each((name, s) =>
        {
            var active = s.State == NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateActive;
            var v = s.SimpleAudioVolume; var had = found.TryGetValue(name, out var o);
            found[name] = had ? (Math.Max(o.Level, v.Volume), o.Muted && v.Mute, o.Active || active) : (v.Volume, v.Mute, active);
        });
        _current = found.OrderBy(f => Title(f.Key), StringComparer.CurrentCultureIgnoreCase).Select(f => new { id = f.Key, name = Title(f.Key), level = (int)Math.Round(f.Value.Level * 100), muted = f.Value.Muted, active = f.Value.Active }).ToArray();
        return Task.CompletedTask;
    }

    public bool Set(string id, int? level, bool? mute)
    {
        var hit = false;
        Each((name, s) =>
        {
            if (!name.Equals(id, StringComparison.OrdinalIgnoreCase)) return;
            hit = true;
            if (level is { } l) s.SimpleAudioVolume.Volume = Math.Clamp(l, 0, 100) / 100f;
            if (mute is { } m) s.SimpleAudioVolume.Mute = m;
        });
        Refresh();
        return hit;
    }

    // Program varsayılandan başka bir aygıta çalıyor olabilir (SteelSeries Sonar gibi), o yüzden hepsine bakılır
    private void Each(Action<string, AudioSessionControl> f)
    {
        lock (_gate)
        {
            using var list = new MMDeviceEnumerator();
            foreach (var d in list.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                using (d)
                {
                    var all = d.AudioSessionManager.Sessions;
                    for (var i = 0; i < all.Count; i++)
                    {
                        using var s = all[i];
                        if (s.IsSystemSoundsSession || s.State == NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateExpired) continue;
                        if (NameOf((int)s.GetProcessID) is { } name) f(name, s);
                    }
                }
        }
    }

    private string? NameOf(int pid)
    {
        if (Apps.PathOf(pid) is not { } path) return null;
        var name = Path.GetFileNameWithoutExtension(path);
        if (!_titles.ContainsKey(name))
        {
            string? t = null;
            try { t = System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileDescription; } catch (IOException) { }
            _titles[name] = string.IsNullOrWhiteSpace(t) || t.Length > 40 ? name : t.Trim();
        }
        return name;
    }
    private string Title(string name) => _titles.GetValueOrDefault(name, name);
}
