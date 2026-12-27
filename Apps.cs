using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace YanPanel;

/// <summary>Başlat menüsündeki bir uygulama. Id, Windows'un uygulama klasöründeki adıdır; Target varsa açtığı exe.</summary>
public sealed class App { public string Id { get; set; } = ""; public string Name { get; set; } = ""; public string? Target { get; set; }
    /// <summary>Başlat menüsünden değil, --yonetici-dosya ile eklenen dosya: her açılışta Windows yönetici onayı ister.</summary>
    public bool Admin { get; set; } }

/// <summary>Favori uygulamalar: hangisi açık, aç, kapat, simgesi. Yalnızca Başlat menüsünde bulunan uygulamalar eklenebilir.</summary>
public sealed class Apps(Store store)
{
    private readonly ConcurrentDictionary<string, byte[]> _icons = new();
    private Dictionary<(int, string), string?> _paths = new();
    private App[]? _catalog;
    private long _catalogAt;
    private volatile object? _current;
    public object? Current => _current;

    // ---- açık mı
    public Task Refresh()
    {
        var favs = store.Read(s => s.Favorites.ToArray());
        if (favs.Length == 0 || store.Read(s => s.Hidden.Contains("apps"))) { _current = Array.Empty<object>(); return Task.CompletedTask; }
        var running = Running();
        _current = favs.Select(f =>
        {
            var match = Matcher(f);
            return new { id = f.Id, name = f.Name, open = match is not null && running.Any(p => match(p.Path)), known = match is not null, admin = f.Admin };
        }).ToArray();
        return Task.CompletedTask;
    }

    private List<(int Pid, string Path)> Running()
    {
        lock (_icons)
        {
            var old = _paths;
            _paths = Sys.Processes().Where(p => p.Pid > 4).ToDictionary(p => (p.Pid, p.Name), p => old.TryGetValue((p.Pid, p.Name), out var x) ? x : PathOf(p.Pid));
            return _paths.Where(p => p.Value is not null).Select(p => (p.Key.Item1, p.Value!)).ToList();
        }
    }

    /// <summary>Bir exe yolunun bu uygulamaya ait olup olmadığını söyleyen işlev; güvenle bilinemiyorsa null.</summary>
    private static Func<string, bool>? Matcher(App a)
    {
        const StringComparison I = StringComparison.OrdinalIgnoreCase;
        if (a.Admin)
        {
            // Komut dosyası hemen kapanır; açık sayılan, onun klasöründen başlattığı programdır
            var own = Path.GetDirectoryName(a.Target)! + @"\";
            return p => p.StartsWith(own, I);
        }
        if (a.Id.IndexOf('!') is > 0 and var bang && a.Id[..bang].LastIndexOf('_') is > 0 and var cut)
        {
            // Mağaza uygulaması: klasör adındaki sürüm güncellemeyle değiştiği için ad ve yayımcıya bakılır
            string start = @"\WindowsApps\" + a.Id[..cut] + "_", end = "__" + a.Id[(cut + 1)..bang] + @"\";
            return p => p.IndexOf(start, I) is >= 0 and var at && p.IndexOf(end, at, I) > 0;
        }
        if (Regex.Match(a.Id, @"^steam://rungameid/(\d+)$") is { Success: true } m) return SteamFolder(m.Groups[1].Value) is { } dir ? p => p.StartsWith(dir, I) : null;
        if (a.Target is not { } t || !t.EndsWith(".exe", I) || !Path.IsPathRooted(t)) return null;
        var name = Path.GetFileName(t);
        if (Hub.IsProtected(Path.GetFileNameWithoutExtension(t))) return null;
        // Discord gibi programlar asıl exe'yi sürüm adlı bir alt klasörden çalıştırır
        var folder = Path.GetDirectoryName(t)! + @"\";
        return p => p.StartsWith(folder, I) && Path.GetFileName(p).Equals(name, I);
    }

    private static readonly ConcurrentDictionary<string, (string? Dir, long At)> Steam = new();
    private static string? SteamFolder(string id)
    {
        if (Steam.TryGetValue(id, out var hit) && Environment.TickCount64 - hit.At < 60_000) return hit.Dir;
        string? dir = null;
        try
        {
            if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) is string root)
                foreach (Match m in Regex.Matches(File.ReadAllText(Path.Combine(root, @"steamapps\libraryfolders.vdf")), "\"path\"\\s+\"([^\"]+)\""))
                {
                    var apps = Path.Combine(m.Groups[1].Value.Replace(@"\\", @"\"), "steamapps");
                    var file = Path.Combine(apps, $"appmanifest_{id}.acf");
                    if (File.Exists(file) && Regex.Match(File.ReadAllText(file), "\"installdir\"\\s+\"([^\"]+)\"") is { Success: true } d) dir = Path.GetFullPath(Path.Combine(apps, "common", d.Groups[1].Value)) + @"\";
                }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Steam[id] = (dir, Environment.TickCount64);
        return dir;
    }

    // ---- aç, kapat
    private App? Favorite(string id) => store.Read(s => s.Favorites.FirstOrDefault(f => f.Id == id));

    /// <summary>Hata yoksa null, varsa kullanıcıya gösterilecek açıklama.</summary>
    public string? Open(string id)
    {
        if (Favorite(id) is not { } f) return "Bu uygulama favorilerde yok.";
        if (f.Admin)
        {
            if (Matcher(f) is { } match && Running().Any(p => match(p.Path))) return $"{f.Name} zaten çalışıyor.";
            if (!File.Exists(f.Target)) return $"Dosya bulunamadı: {f.Target}";
            return Elevated(new ProcessStartInfo(f.Target) { WorkingDirectory = Path.GetDirectoryName(f.Target) });
        }
        // Explorer üzerinden açılır: uygulama Yan Panel'e bağlı kalmaz
        var info = f.Id.Contains("://") ? new ProcessStartInfo(f.Id) { UseShellExecute = true } : new ProcessStartInfo("explorer.exe", $"\"shell:AppsFolder\\{f.Id}\"");
        using var p = Process.Start(info);
        return null;
    }

    private static string? Elevated(ProcessStartInfo info)
    {
        info.UseShellExecute = true; info.Verb = "runas";
        try { using var p = Process.Start(info); return null; }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223) { return "Yönetici onayı verilmedi."; }
        catch (System.ComponentModel.Win32Exception e) { return "Açılamadı: " + e.Message; }
    }

    /// <summary>Dosyayı listeye ve favorilere ekler. Web arayüzünden çağrılamaz, yalnızca komut satırından.</summary>
    public static void AddAdminFile(Store store, string path, string name)
    {
        path = Path.GetFullPath(path);
        if (!File.Exists(path) || Path.GetExtension(path).ToLowerInvariant() is not (".cmd" or ".bat" or ".exe")) return;
        var a = new App { Id = "dosya:" + path, Name = name, Target = path, Admin = true };
        store.Change(s => { s.Files.RemoveAll(f => f.Id == a.Id); s.Files.Add(a); s.Favorites.RemoveAll(f => f.Id == a.Id); s.Favorites.Add(a); });
    }

    /// <summary>Önce pencerelerine "kapan" der ve bekler. force ise kalan işlemleri sonlandırır. Hâlâ açık kalan işlem sayısını döndürür.</summary>
    public async Task<int?> Close(string id, bool force)
    {
        if (Favorite(id) is not { } f || Matcher(f) is not { } match) return null;
        List<int> Alive() => Running().Where(p => match(p.Path)).Select(p => p.Pid).ToList();
        var pids = Alive();
        if (f.Admin)
        {
            // Yönetici olarak çalışan programı ancak yönetici kapatabilir
            if (pids.Count == 0) return 0;
            var kill = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "taskkill.exe"), "/F " + string.Join(' ', pids.Select(p => "/PID " + p))) { WindowStyle = ProcessWindowStyle.Hidden };
            if (Elevated(kill) is not null) return pids.Count;
        }
        else if (force)
            foreach (var pid in pids)
                try { using var p = Process.GetProcessById(pid); if (PathOf(pid) is { } now && match(now)) p.Kill(); }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        else
        {
            var set = pids.ToHashSet(); var asked = false;
            EnumWindows((h, _) =>
            {
                if (!IsWindowVisible(h)) return true;
                GetWindowThreadProcessId(h, out var pid);
                var mine = set.Contains(pid);
                // Mağaza uygulamalarının çerçevesi başka bir işlemindir; asıl pencere onun içindedir
                if (!mine) { var sb = new StringBuilder(64); GetClassNameW(h, sb, 64); if (sb.ToString() == "ApplicationFrameWindow") EnumChildWindows(h, (c, _) => { GetWindowThreadProcessId(c, out var inner); mine |= set.Contains(inner); return !mine; }, 0); }
                if (mine) { PostMessageW(h, 0x10, 0, 0); asked = true; }
                return true;
            }, 0);
            if (!asked) return pids.Count;
        }
        for (var i = 0; i < 16 && pids.Count > 0; i++) { await Task.Delay(250); pids = Alive(); }
        await Refresh();
        return pids.Count;
    }

    // ---- liste ve simgeler
    public App[] Catalog()
    {
        lock (this)
        {
            if (_catalog is null || Environment.TickCount64 - _catalogAt > 30_000) { _catalog = Sta(ReadCatalog); _catalogAt = Environment.TickCount64; }
            return _catalog;
        }
    }

    public async Task SetFavorites(List<string> ids)
    {
        var all = Catalog().Concat(store.Read(s => s.Files.ToArray())).Concat(store.Read(s => s.Favorites.ToArray())).DistinctBy(a => a.Id).ToDictionary(a => a.Id);
        store.Change(s => s.Favorites = ids.Distinct().Where(all.ContainsKey).Take(24).Select(i => all[i]).ToList());
        await Refresh();
    }

    public byte[]? Icon(string id, bool onlyFavorites)
    {
        if (Favorite(id) is null && (onlyFavorites || Catalog().All(a => a.Id != id))) return null;
        if (_icons.TryGetValue(id, out var b)) return b;
        b = Sta(() => ReadIcon(id));
        if (b is not null) _icons[id] = b;
        return b;
    }

    private static T Sta<T>(Func<T> f)
    {
        T result = default!; Exception? error = null;
        var t = new Thread(() => { try { result = f(); } catch (Exception e) { error = e; } }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
        if (error is not null) Log.Once("Uygulama listesi", error);
        return error is null ? result : typeof(T).IsArray && typeof(T) != typeof(byte[]) ? (T)(object)Array.CreateInstance(typeof(T).GetElementType()!, 0) : default!;
    }

    private static IEnumerable<IShellItem> Items()
    {
        var iid = typeof(IShellItem).GUID; var folder = new Guid("1e87508d-89c2-42f0-8a7e-645a0f50ca58");
        SHGetKnownFolderItem(ref folder, 0, 0, ref iid, out var root);
        var handler = new Guid("94f60519-2850-4924-aa5a-d15e84868039"); var list = typeof(IEnumShellItems).GUID;
        root.BindToHandler(0, ref handler, ref list, out var o);
        var e = (IEnumShellItems)o;
        while (e.Next(1, out var item, out var got) == 0 && got == 1) yield return (IShellItem)item;
    }

    private static string? NameOf(IShellItem i, uint kind)
    {
        if (i.GetDisplayName(kind, out var p) != 0) return null;
        try { return Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); }
    }
    private const uint Parsing = 0x80018001;

    private static App[] ReadCatalog()
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
        var found = new List<App>();
        foreach (dynamic i in shell.NameSpace("shell:AppsFolder").Items())
        {
            if ((string?)i.Path is not { Length: > 0 } id || (string?)i.Name is not { Length: > 0 } name) continue;
            var target = id.Contains('!') || id.Contains("://") ? null : i.ExtendedProperty("System.Link.TargetParsingPath") as string;
            if (id.StartsWith("http", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrEmpty(target) && !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
            if (Regex.IsMatch(name, "uninstall|kaldır", RegexOptions.IgnoreCase) || id.Contains('"')) continue;
            if (id.StartsWith("OpenAI.Codex_", StringComparison.Ordinal)) name = "Codex"; // Windows bu paketi "ChatGPT" adıyla listeliyor
            found.Add(new App { Id = id, Name = name, Target = string.IsNullOrEmpty(target) ? null : target });
        }
        return [.. found.DistinctBy(a => a.Id).OrderBy(a => a.Name, StringComparer.Create(new System.Globalization.CultureInfo("tr-TR"), true))];
    }

    private static byte[]? ReadIcon(string id)
    {
        if (Items().FirstOrDefault(i => NameOf(i, Parsing) == id) is not IShellItemImageFactory f || f.GetImage(new Size(64, 64), 4, out var hbm) != 0) return null;
        try
        {
            var head = new BitmapInfo { Size = 40, Width = 64, Height = -64, Planes = 1, Bits = 32 };
            var px = new byte[64 * 64 * 4];
            var dc = CreateCompatibleDC(0);
            var rows = GetDIBits(dc, hbm, 0, 64, px, ref head, 0);
            DeleteDC(dc);
            if (rows == 0) return null;
            if (!Enumerable.Range(0, 64 * 64).Any(i => px[i * 4 + 3] != 0)) for (var i = 3; i < px.Length; i += 4) px[i] = 255; // saydamlığı olmayan eski simge
            using var bmp = new Bitmap(64, 64, PixelFormat.Format32bppPArgb);
            var d = bmp.LockBits(new Rectangle(0, 0, 64, 64), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            Marshal.Copy(px, 0, d.Scan0, px.Length); bmp.UnlockBits(d);
            using var ms = new MemoryStream(); bmp.Save(ms, ImageFormat.Png); return ms.ToArray();
        }
        finally { DeleteObject(hbm); }
    }

    // ---- Windows
    public static string? PathOf(int pid)
    {
        var h = OpenProcess(0x1000, false, pid);
        if (h == 0) return null;
        try { var sb = new StringBuilder(1024); var n = sb.Capacity; return QueryFullProcessImageNameW(h, 0, sb, ref n) ? sb.ToString() : null; }
        finally { CloseHandle(h); }
    }
    private delegate bool EnumProc(nint h, nint l);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc f, nint l);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint h, EnumProc f, nint l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint h, StringBuilder s, int n);
    [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(nint h, out int pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint h, uint m, nint w, nint l);
    [DllImport("kernel32.dll")] private static extern nint OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(nint h, uint flags, StringBuilder path, ref int size);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint o);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(nint dc, nint bmp, uint start, uint lines, byte[] bits, ref BitmapInfo info, uint usage);
    [DllImport("shell32.dll", PreserveSig = false)] private static extern void SHGetKnownFolderItem(ref Guid id, uint flags, nint token, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo { public int Size, Width, Height; public short Planes, Bits; public int Compression, ImageSize, Xppm, Yppm, Used, Important, Color; }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(nint ctx, ref Guid handler, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        void GetParent(out nint p);
        [PreserveSig] int GetDisplayName(uint kind, out nint name);
        void GetAttributes(uint mask, out uint a);
        void Compare(nint other, uint hint, out int order);
    }
    [ComImport, Guid("70629033-e363-4a28-a567-0db78006e6d7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumShellItems { [PreserveSig] int Next(uint n, [MarshalAs(UnmanagedType.IUnknown)] out object item, out uint got); }
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory { [PreserveSig] int GetImage(Size size, int flags, out nint hbm); }
}
