using System.Globalization;
using System.IO.Pipes;
using System.Net.NetworkInformation;
using System.Text.Json;
using Microsoft.Win32;

namespace YanPanel;

/// <summary>Bütün verileri toplar ve saniyede bir tek bir anlık görüntü yayınlar.</summary>
public sealed class Hub
{
    public const int HistoryLength = 180;
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Store _store;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(12) };
    private readonly HttpClient _docker;
    private readonly Dictionary<string, Queue<double>> _history = new();
    private readonly object _gate = new();
    private readonly string _cpuName;
    private TaskCompletionSource<string> _next = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Yavaş kaynaklar kendi döngülerinde güncellenir, hızlı döngü yalnızca son değeri okur
    private volatile object? _disks, _procs, _containers, _weather;
    private volatile object? _ping, _cpuTemp;
    private volatile bool _weatherDirty = true;

    public Media Media { get; } = new();
    public Audio Audio { get; } = new();
    private readonly Quota _quota;
    public Apps Apps { get; }
    public Mixer Mixer { get; }
    public Agenda Agenda { get; }
    public Countdown Countdown { get; } = new();
    public AudioDevices Devices { get; } = new();
    public string Latest { get; private set; } = "{}";

    public Hub(Store store)
    {
        _store = store;
        _quota = new Quota(store);
        Apps = new Apps(store);
        Mixer = new Mixer(store);
        Agenda = new Agenda(store);
        _cpuName = (Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", "") as string ?? "").Trim();
        _docker = new HttpClient(new SocketsHttpHandler
        {
            ConnectCallback = async (_, ct) =>
            {
                var pipe = new NamedPipeClientStream(".", "docker_engine", PipeDirection.InOut, PipeOptions.Asynchronous);
                try { await pipe.ConnectAsync(1500, ct); return pipe; } catch { pipe.Dispose(); throw; }
            }
        }) { BaseAddress = new Uri("http://docker"), Timeout = TimeSpan.FromSeconds(5) };
    }

    public void Start(CancellationToken stop)
    {
        new Thread(() => FastLoop(stop)) { IsBackground = true, Name = "olcum" }.Start();
        Loop(2, ReadProcesses, stop);
        Loop(10, ReadDisks, stop);
        Loop(5, ReadPing, stop);
        Loop(8, ReadDocker, stop);
        Loop(5, ReadCpuTemp, stop);
        Loop(1, Media.Refresh, stop);
        Loop(2, Apps.Refresh, stop);
        Loop(3, Devices.Refresh, stop);
        Loop(2, Mixer.Refresh, stop);
        Loop(5, Agenda.Refresh, stop); // indirme 10 dakikada bir
        Loop(5, _quota.ReadClaude, stop); // çoğu turda yalnızca süresi geldi mi diye bakar
        Loop(5, _quota.ReadCodex, stop);
        _ = Task.Run(async () =>
        {
            var due = DateTime.MinValue;
            while (!stop.IsCancellationRequested)
            {
                if (_weatherDirty || DateTime.UtcNow >= due)
                {
                    _weatherDirty = false;
                    var ok = await ReadWeather();
                    due = DateTime.UtcNow.AddMinutes(ok ? 15 : 1);
                }
                await Task.Delay(1000, stop);
            }
        }, stop);
    }

    public void WeatherChanged() { _weather = null; _weatherDirty = true; }
    public Task<string> Next() { lock (_gate) return _next.Task; }

    private static void Loop(int seconds, Func<Task> work, CancellationToken stop) => _ = Task.Run(async () =>
    {
        while (!stop.IsCancellationRequested)
        {
            // Tek bir kaynağın hatası paneli durdurmaz; bir sonraki turda yeniden denenir
            try { await work(); } catch (Exception e) when (!stop.IsCancellationRequested) { Log.Once(work.Method.Name, e); }
            await Task.Delay(TimeSpan.FromSeconds(seconds), stop);
        }
    }, stop);

    private static double R(double v, int digits = 1) => double.IsFinite(v) ? Math.Round(v, digits) : 0;

    private void FastLoop(CancellationToken stop)
    {
        using var pdh = new Pdh();
        var cUtil = pdh.Add(@"\Processor Information(*)\% Processor Utility");
        var cPerf = pdh.Add(@"\Processor Information(_Total)\% Processor Performance");
        var cFreq = pdh.Add(@"\Processor Information(_Total)\Processor Frequency");
        var cRead = pdh.Add(@"\LogicalDisk(*)\Disk Read Bytes/sec");
        var cWrite = pdh.Add(@"\LogicalDisk(*)\Disk Write Bytes/sec");
        pdh.Collect();
        var nvml = new Nvml();
        NetworkInterface? nic = null;
        long rx = 0, tx = 0, rx0 = 0, tx0 = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        double last = 0, nextNic = 0;
        var nextTick = clock.Elapsed.TotalSeconds + 1;

        while (!stop.IsCancellationRequested)
        {
            var wait = nextTick - clock.Elapsed.TotalSeconds;
            if (wait > 0) { if (stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(wait))) return; }
            else nextTick = clock.Elapsed.TotalSeconds; // bilgisayar uyudu: kaçan saniyeleri yakalamaya çalışma
            nextTick += 1;
            try
            {
                Countdown.Tick();
                pdh.Collect();
                var util = pdh.Values(cUtil);
                var cpu = Math.Clamp(util.GetValueOrDefault("_Total"), 0, 100);
                var cores = util.Where(k => !k.Key.Contains("_Total")).OrderBy(k => CoreOrder(k.Key)).Select(k => R(Math.Clamp(k.Value, 0, 100), 0)).ToArray();
                var mhz = pdh.Values(cPerf).GetValueOrDefault("_Total") / 100 * pdh.Values(cFreq).GetValueOrDefault("_Total");
                var read = pdh.Values(cRead); var write = pdh.Values(cWrite);
                var mem = Sys.Memory();
                var memPct = mem.TotalPhys == 0 ? 0 : (mem.TotalPhys - mem.AvailPhys) * 100.0 / mem.TotalPhys;
                var gpu = nvml.Read();

                var now = clock.Elapsed.TotalSeconds;
                double down = 0, up = 0;
                var fresh = false;
                if (now >= nextNic || nic is null)
                {
                    nextNic = now + 15;
                    var idx = Sys.InternetInterface();
                    var found = idx is null ? null : NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n =>
                    {
                        try { return n.GetIPProperties().GetIPv4Properties()?.Index == idx; } catch (NetworkInformationException) { return false; }
                    });
                    fresh = found?.Id != nic?.Id;
                    nic = found;
                }
                if (nic is not null)
                {
                    var s = nic.GetIPStatistics();
                    if (fresh || last == 0) { rx0 = s.BytesReceived; tx0 = s.BytesSent; }
                    else { var dt = Math.Max(0.2, now - last); down = Math.Max(0, (s.BytesReceived - rx) / dt); up = Math.Max(0, (s.BytesSent - tx) / dt); }
                    rx = s.BytesReceived; tx = s.BytesSent;
                }
                last = now;

                Push("cpu", cpu); Push("gpu", gpu?.Load ?? 0); Push("ram", memPct); Push("down", down); Push("up", up);
                Push("read", read.GetValueOrDefault("_Total")); Push("write", write.GetValueOrDefault("_Total"));

                var stamp = DateTimeOffset.Now;
                var json = JsonSerializer.Serialize(new
                {
                    t = stamp.ToUnixTimeMilliseconds(),
                    uptime = Environment.TickCount64 / 1000,
                    host = Environment.MachineName,
                    cpu = new { name = _cpuName, load = R(cpu), mhz = R(mhz, 0), cores, temp = _cpuTemp },
                    gpu,
                    ram = new { load = R(memPct), used = mem.TotalPhys - mem.AvailPhys, total = mem.TotalPhys, commit = mem.TotalPage - mem.AvailPage, commitTotal = mem.TotalPage },
                    net = new { name = nic?.Name, speed = nic?.Speed, down = R(down, 0), up = R(up, 0), rx = rx - rx0, tx = tx - tx0, ping = _ping },
                    disk = new { read = R(read.GetValueOrDefault("_Total"), 0), write = R(write.GetValueOrDefault("_Total"), 0), volumes = _disks },
                    procs = _procs,
                    docker = _containers,
                    weather = _weather,
                    quota = _quota.Current,
                    media = Media.Current,
                    audio = Audio.Read(),
                    devices = Devices.Current,
                    apps = Apps.Current,
                    mixer = Mixer.Current,
                    timer = Countdown.Current,
                    agenda = Agenda.Current,
                }, Json);
                TaskCompletionSource<string> done;
                lock (_gate) { Latest = json; done = _next; _next = new(TaskCreationOptions.RunContinuationsAsynchronously); }
                done.SetResult(json);
            }
            catch (Exception e) { Log.Once("FastLoop", e); }
        }
    }

    private static int CoreOrder(string name)
    {
        var p = name.Split(',');
        return p.Length == 2 && int.TryParse(p[0], out var a) && int.TryParse(p[1], out var b) ? a * 1000 + b : int.MaxValue;
    }

    private void Push(string key, double v)
    {
        lock (_history)
        {
            if (!_history.TryGetValue(key, out var q)) _history[key] = q = new Queue<double>();
            q.Enqueue(R(v));
            while (q.Count > HistoryLength) q.Dequeue();
        }
    }
    public Dictionary<string, double[]> History() { lock (_history) return _history.ToDictionary(k => k.Key, k => k.Value.ToArray()); }

    // ---- işlemler
    private Dictionary<(int, string), long> _cpuBefore = new();
    private DateTime _procsAt;
    /// <summary>Kapatılması Windows'u çökertecek ya da oturumu bozacak işlemler.</summary>
    private static readonly HashSet<string> Untouchable = new(StringComparer.OrdinalIgnoreCase)
    { "System", "Registry", "Memory Compression", "Secure System", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso", "svchost", "dwm", "fontdrvhost", "explorer", "sihost", "MsMpEng", "vmmemWSL", "vmmem", "conhost", "RuntimeBroker", "ctfmon", "audiodg", "YanPanel", "msedgewebview2" };

    public static bool IsProtected(string name) => Untouchable.Contains(name);
    private static string Base(string n) => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n;

    private Task ReadProcesses()
    {
        var now = DateTime.UtcNow;
        var all = Sys.Processes();
        var span = (now - _procsAt).TotalSeconds * 1e7 * Environment.ProcessorCount;
        var before = _cpuBefore;
        _cpuBefore = all.ToDictionary(p => (p.Pid, p.Name), p => p.Cpu);
        var first = _procsAt == default;
        _procsAt = now;
        if (first) return Task.CompletedTask;
        var groups = all.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(g => new
        {
            name = Base(g.Key),
            count = g.Count(),
            cpu = R(Math.Clamp(g.Sum(p => before.TryGetValue((p.Pid, p.Name), out var b) ? Math.Max(0, p.Cpu - b) : 0) * 100 / span, 0, 100)),
            mem = g.Sum(p => p.Mem),
            kill = !Untouchable.Contains(Base(g.Key)),
        }).ToList();
        _procs = new
        {
            total = all.Count,
            cpu = groups.OrderByDescending(g => g.cpu).ThenByDescending(g => g.mem).Take(16).ToArray(),
            mem = groups.OrderByDescending(g => g.mem).Take(16).ToArray(),
        };
        return Task.CompletedTask;
    }

    public static (int Ended, int Failed) Kill(string name)
    {
        if (Untouchable.Contains(name)) return (0, 0);
        int ok = 0, bad = 0;
        foreach (var p in System.Diagnostics.Process.GetProcessesByName(name))
            using (p)
                try { p.Kill(); ok++; }
                catch (InvalidOperationException) { ok++; } // bu arada kendisi kapanmış
                catch (System.ComponentModel.Win32Exception) { bad++; }
        return (ok, bad);
    }

    // ---- diskler, ping, docker, işlemci sıcaklığı
    private Task ReadDisks()
    {
        _disks = DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady).Select(d => new
        {
            letter = d.Name[..2],
            label = d.VolumeLabel,
            total = d.TotalSize,
            free = d.AvailableFreeSpace,
            temp = Sys.DiskTemp(d.Name[0]),
        }).ToArray();
        return Task.CompletedTask;
    }

    private async Task ReadPing()
    {
        using var p = new Ping();
        try { var r = await p.SendPingAsync("1.1.1.1", 2000); _ping = r.Status == IPStatus.Success ? r.RoundtripTime : -1; }
        catch (PingException) { _ping = -1; }
    }

    private async Task ReadDocker()
    {
        try
        {
            using var doc = JsonDocument.Parse(await _docker.GetStringAsync("/containers/json?all=1"));
            _containers = doc.RootElement.EnumerateArray().Select(c => new
            {
                name = c.GetProperty("Names").EnumerateArray().Select(n => n.GetString()!.TrimStart('/')).FirstOrDefault() ?? "?",
                state = c.GetProperty("State").GetString(),
                status = c.GetProperty("Status").GetString(),
            }).OrderByDescending(c => c.state == "running").ThenBy(c => c.name).ToArray();
        }
        catch (Exception e) when (e is HttpRequestException or TimeoutException or IOException or OperationCanceledException or JsonException) { _containers = null; }
    }

    /// <summary>
    /// İşlemci sıcaklığı Windows'ta sürücü ister. Yan Panel sürücü kurmaz; LibreHardwareMonitor'ün web sunucusu açıksa oradan okur.
    /// </summary>
    private async Task ReadCpuTemp()
    {
        try
        {
            using var limit = new CancellationTokenSource(2500);
            using var doc = JsonDocument.Parse(await _http.GetStringAsync("http://127.0.0.1:8085/data.json", limit.Token));
            _cpuTemp = FindCpuTemp(doc.RootElement, false);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException) { _cpuTemp = null; }
    }
    private static object? FindCpuTemp(JsonElement n, bool inCpu)
    {
        var text = n.TryGetProperty("Text", out var t) ? t.GetString() ?? "" : "";
        inCpu |= n.TryGetProperty("ImageURL", out var img) && (img.GetString() ?? "").Contains("cpu");
        if (inCpu && (text.Contains("Tctl") || text is "CPU Package" or "Core Average") && n.TryGetProperty("Value", out var v)
            && (v.GetString() ?? "").Contains("°C")
            && double.TryParse(v.GetString()!.Split(' ')[0].Replace(',', '.'), CultureInfo.InvariantCulture, out var c)) return R(c, 0);
        if (n.TryGetProperty("Children", out var kids)) foreach (var k in kids.EnumerateArray()) if (FindCpuTemp(k, inCpu) is { } r) return r;
        return null;
    }

    // ---- hava durumu (Open-Meteo; yalnızca seçilen şehrin koordinatı gönderilir)
    private async Task<bool> ReadWeather()
    {
        var city = _store.Read(s => s.City);
        if (city is null) { _weather = null; return true; }
        try
        {
            var url = string.Create(CultureInfo.InvariantCulture, $"https://api.open-meteo.com/v1/forecast?latitude={city.Lat}&longitude={city.Lon}&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,wind_speed_10m,is_day&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max&hourly=temperature_2m,precipitation_probability,precipitation,weather_code&forecast_hours=24&timezone=auto&forecast_days=5");
            using var doc = JsonDocument.Parse(await _http.GetStringAsync(url));
            var c = doc.RootElement.GetProperty("current"); var d = doc.RootElement.GetProperty("daily"); var h = doc.RootElement.GetProperty("hourly");
            double N(JsonElement e) => e.ValueKind == JsonValueKind.Number ? e.GetDouble() : 0;
            var result = new
            {
                city = city.Name,
                temp = N(c.GetProperty("temperature_2m")), feels = N(c.GetProperty("apparent_temperature")),
                humidity = N(c.GetProperty("relative_humidity_2m")), wind = N(c.GetProperty("wind_speed_10m")),
                code = (int)N(c.GetProperty("weather_code")), day = N(c.GetProperty("is_day")) == 1,
                hours = Enumerable.Range(0, h.GetProperty("time").GetArrayLength()).Select(i => new
                {
                    at = h.GetProperty("time")[i].GetString(), temp = N(h.GetProperty("temperature_2m")[i]), rain = N(h.GetProperty("precipitation_probability")[i]), mm = N(h.GetProperty("precipitation")[i]), code = (int)N(h.GetProperty("weather_code")[i]),
                }).ToArray(),
                days = Enumerable.Range(0, d.GetProperty("time").GetArrayLength()).Select(i => new
                {
                    date = d.GetProperty("time")[i].GetString(), code = (int)N(d.GetProperty("weather_code")[i]),
                    max = N(d.GetProperty("temperature_2m_max")[i]), min = N(d.GetProperty("temperature_2m_min")[i]), rain = N(d.GetProperty("precipitation_probability_max")[i]),
                }).ToArray(),
            };
            if (_store.Read(s => s.City) == city) _weather = result; // bu arada şehir değiştiyse eskisini gösterme
            return true;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException) { return false; }
    }

    public async Task<object[]> FindCity(string q)
    {
        using var doc = JsonDocument.Parse(await _http.GetStringAsync($"https://geocoding-api.open-meteo.com/v1/search?count=6&language=tr&name={Uri.EscapeDataString(q)}"));
        if (!doc.RootElement.TryGetProperty("results", out var r)) return [];
        string S(JsonElement e, string k) => e.TryGetProperty(k, out var v) ? v.GetString() ?? "" : "";
        return r.EnumerateArray().Select(e => (object)new { name = S(e, "name"), area = string.Join(", ", new[] { S(e, "admin1"), S(e, "country") }.Where(x => x != "")), lat = e.GetProperty("latitude").GetDouble(), lon = e.GetProperty("longitude").GetDouble() }).ToArray();
    }
}

public static class Log
{
    private static readonly HashSet<string> Seen = [];
    public static string? File;
    /// <summary>Aynı hatayı her saniye yazmamak için her kaynağın her hatasını bir kez yazar.</summary>
    public static void Once(string where, Exception e)
    {
        lock (Seen)
        {
            if (File is null || !Seen.Add(where + e.GetType() + e.Message)) return;
            try { System.IO.File.AppendAllText(File, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {where}: {e}\n"); } catch (IOException) { }
        }
    }
}
