using System.Security.Cryptography;
using System.Text.Json;

namespace YanPanel;

public sealed class City { public string Name { get; set; } = ""; public double Lat { get; set; } public double Lon { get; set; } }
public sealed class Todo { public string Text { get; set; } = ""; public bool Done { get; set; } }

public sealed class Settings
{
    public int Port { get; set; } = 4870;
    public bool Lan { get; set; }
    public int LanPort { get; set; } = 4871;
    public string LanKey { get; set; } = "";
    public string Theme { get; set; } = "koyu";
    public List<string> Hidden { get; set; } = [];
    public City? City { get; set; } = new() { Name = "Ankara", Lat = 39.92, Lon = 32.85 };
    public List<App> Favorites { get; set; } = [];
    public List<App> Files { get; set; } = [];
    public List<string> Calendars { get; set; } = [];
    /// <summary>Sütun sayısına göre kullanıcının dizdiği kartlar; olmayan sütun sayısında varsayılan dizilim geçerlidir.</summary>
    public Dictionary<string, List<List<string>>> Layouts { get; set; } = [];
    /// <summary>Kart boyu: 0 küçük, 2 büyük; yazılmayan normal.</summary>
    public Dictionary<string, int> Sizes { get; set; } = [];
    public bool Mini { get; set; }
    public int[]? MiniAt { get; set; }
    public List<Todo> Todos { get; set; } = [];
    public bool Maximized { get; set; }
    public int[]? Bounds { get; set; }
    public bool TopMost { get; set; }
}

/// <summary>Ayarları diske yazar. Bütün okuma ve yazmalar kilit altındadır.</summary>
public sealed class Store
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly object _gate = new();
    private readonly string _file;
    private readonly Settings _s;
    public string Dir { get; }

    public Store(string dir)
    {
        Dir = dir;
        Directory.CreateDirectory(dir);
        _file = Path.Combine(dir, "ayarlar.json");
        Settings? loaded = null;
        if (File.Exists(_file))
        {
            try { loaded = JsonSerializer.Deserialize<Settings>(File.ReadAllText(_file), Json); }
            catch (Exception e) when (e is JsonException or IOException)
            {
                // Bozuk dosyanın üstüne yazmadan önce bir kopyasını sakla
                try { File.Copy(_file, _file + ".bozuk", true); } catch (IOException) { }
            }
        }
        _s = loaded ?? new Settings();
        _s.Hidden ??= []; _s.Todos ??= []; _s.Favorites ??= []; _s.Files ??= []; _s.Calendars ??= []; _s.Layouts ??= []; _s.Sizes ??= [];
        if (string.IsNullOrEmpty(_s.LanKey)) _s.LanKey = NewKey();
    }

    public static string NewKey() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    public T Read<T>(Func<Settings, T> f) { lock (_gate) return f(_s); }

    public void Change(Action<Settings> f)
    {
        lock (_gate)
        {
            f(_s);
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_s, Json));
            File.Move(tmp, _file, true);
        }
    }
}
