using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace YanPanel;

/// <summary>Windows performans sayaçları. İngilizce sayaç adları her dildeki Windows'ta çalışır.</summary>
public sealed class Pdh : IDisposable
{
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhOpenQueryW(string? src, IntPtr ud, out IntPtr q);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhAddEnglishCounterW(IntPtr q, string path, IntPtr ud, out IntPtr c);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr q);
    [DllImport("pdh.dll")] static extern uint PdhCloseQuery(IntPtr q);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhGetFormattedCounterArrayW(IntPtr c, uint fmt, ref uint size, ref uint count, IntPtr buf);
    const uint FmtDouble = 0x200, NoCap = 0x8000, MoreData = 0x800007D2;

    private readonly IntPtr _query;
    public Pdh() { if (PdhOpenQueryW(null, 0, out _query) != 0) throw new InvalidOperationException("Performans sayaçları açılamadı"); }
    public IntPtr Add(string path) => PdhAddEnglishCounterW(_query, path, 0, out var c) == 0 ? c : 0;
    public bool Collect() => PdhCollectQueryData(_query) == 0;

    public Dictionary<string, double> Values(IntPtr counter)
    {
        var map = new Dictionary<string, double>();
        if (counter == 0) return map;
        uint size = 0, count = 0;
        if (PdhGetFormattedCounterArrayW(counter, FmtDouble | NoCap, ref size, ref count, 0) != MoreData) return map;
        var buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, FmtDouble | NoCap, ref size, ref count, buf) != 0) return map;
            for (var i = 0; i < count; i++)
            {
                var item = buf + i * 24; // PDH_FMT_COUNTERVALUE_ITEM: ad (8), durum (4+4), double (8)
                var status = (uint)Marshal.ReadInt32(item, 8);
                if (status > 1) continue; // yalnızca geçerli ve yeni değerler
                map[Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? ""] = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, 16));
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return map;
    }
    public void Dispose() => PdhCloseQuery(_query);
}

public sealed record GpuInfo(string Name, int Load, int Temp, double MemUsed, double MemTotal, double? Watt, double? WattLimit, int? Clock, int? MemClock, int? Fan);

/// <summary>NVIDIA kartını sürücüyle gelen nvml.dll üzerinden okur; ayrı bir program çalıştırmaz.</summary>
public sealed class Nvml
{
    const string D = "nvml.dll";
    [StructLayout(LayoutKind.Sequential)] struct Util { public uint Gpu, Mem; }
    [StructLayout(LayoutKind.Sequential)] struct MemV2 { public uint Version; public ulong Total, Reserved, Free, Used; }
    [DllImport(D)] static extern int nvmlInit_v2();
    [DllImport(D)] static extern int nvmlDeviceGetCount_v2(out uint n);
    [DllImport(D)] static extern int nvmlDeviceGetHandleByIndex_v2(uint i, out IntPtr h);
    [DllImport(D)] static extern int nvmlDeviceGetName(IntPtr h, byte[] name, uint len);
    [DllImport(D)] static extern int nvmlDeviceGetUtilizationRates(IntPtr h, out Util u);
    [DllImport(D)] static extern int nvmlDeviceGetMemoryInfo_v2(IntPtr h, ref MemV2 m);
    [DllImport(D)] static extern int nvmlDeviceGetTemperature(IntPtr h, int sensor, out uint t);
    [DllImport(D)] static extern int nvmlDeviceGetPowerUsage(IntPtr h, out uint mw);
    [DllImport(D)] static extern int nvmlDeviceGetEnforcedPowerLimit(IntPtr h, out uint mw);
    [DllImport(D)] static extern int nvmlDeviceGetClockInfo(IntPtr h, int type, out uint mhz);
    [DllImport(D)] static extern int nvmlDeviceGetFanSpeed(IntPtr h, out uint pct);

    private IntPtr _h;
    private string _name = "";
    private DateTime _retry;

    public GpuInfo? Read()
    {
        try
        {
            if (_h == 0)
            {
                if (DateTime.UtcNow < _retry) return null;
                _retry = DateTime.UtcNow.AddMinutes(1);
                if (nvmlInit_v2() != 0 || nvmlDeviceGetCount_v2(out var n) != 0 || n == 0 || nvmlDeviceGetHandleByIndex_v2(0, out _h) != 0) { _h = 0; return null; }
                var b = new byte[96];
                if (nvmlDeviceGetName(_h, b, 96) == 0) _name = System.Text.Encoding.UTF8.GetString(b).TrimEnd('\0');
            }
            var m = new MemV2 { Version = (uint)Marshal.SizeOf<MemV2>() | 2u << 24 };
            if (nvmlDeviceGetUtilizationRates(_h, out var u) != 0 || nvmlDeviceGetTemperature(_h, 0, out var t) != 0 || nvmlDeviceGetMemoryInfo_v2(_h, ref m) != 0)
            { _h = 0; return null; } // sürücü güncellendi ya da kart sıfırlandı: bir dakika sonra yeniden dene
            return new GpuInfo(_name, (int)u.Gpu, (int)t, m.Used, m.Total,
                nvmlDeviceGetPowerUsage(_h, out var w) == 0 ? w / 1000.0 : null,
                nvmlDeviceGetEnforcedPowerLimit(_h, out var wl) == 0 ? wl / 1000.0 : null,
                nvmlDeviceGetClockInfo(_h, 0, out var c) == 0 ? (int)c : null,
                nvmlDeviceGetClockInfo(_h, 2, out var mc) == 0 ? (int)mc : null,
                nvmlDeviceGetFanSpeed(_h, out var f) == 0 ? (int)f : null);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { _retry = DateTime.MaxValue; _h = 0; return null; }
    }
}

public readonly record struct Proc(int Pid, string Name, long Cpu, long Mem);

public static unsafe class Sys
{
    [StructLayout(LayoutKind.Sequential)]
    public struct MemStatus { public uint Length, Load; public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirt, AvailVirt, AvailExt; }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemStatus m);
    [DllImport("ntdll.dll")] static extern uint NtQuerySystemInformation(int cls, IntPtr buf, uint len, out uint need);
    [DllImport("iphlpapi.dll")] static extern uint GetBestInterface(uint dest, out uint index);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuf, int inLen, byte[] outBuf, int outLen, out int ret, IntPtr ov);

    public static MemStatus Memory() { var m = new MemStatus { Length = (uint)sizeof(MemStatus) }; GlobalMemoryStatusEx(ref m); return m; }

    /// <summary>İnternete çıkan ağ bağdaştırıcısının numarası (Hamachi, WSL gibi sanal ağlar seçilmez).</summary>
    public static int? InternetInterface() => GetBestInterface(0x01010101, out var i) == 0 ? (int)i : null;

    /// <summary>Bütün işlemler tek çağrıda: işlemleri tek tek açmaz, bu yüzden izin gerektirmez.</summary>
    public static List<Proc> Processes()
    {
        var list = new List<Proc>(400);
        uint len = 1 << 20;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var buf = Marshal.AllocHGlobal((int)len);
            try
            {
                var st = NtQuerySystemInformation(5, buf, len, out var need);
                if (st == 0xC0000004) { len = need + (256 << 10); continue; }
                if (st != 0) return list;
                var p = (byte*)buf;
                while (true)
                {
                    var pid = (int)*(long*)(p + 80);
                    var chars = *(ushort*)(p + 56) / 2;
                    var namePtr = *(char**)(p + 64);
                    if (pid != 0 && namePtr != null)
                        list.Add(new Proc(pid, new string(namePtr, 0, chars), *(long*)(p + 40) + *(long*)(p + 48), *(long*)(p + 8)));
                    var next = *(uint*)p;
                    if (next == 0) break;
                    p += next;
                }
                return list;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        return list;
    }

    /// <summary>Diskin bildirdiği sıcaklık; bildirmiyorsa null. Okuma izni istemeden sorulur.</summary>
    public static int? DiskTemp(char letter)
    {
        using var h = CreateFileW($@"\\.\{letter}:", 0, 3, 0, 3, 0, 0);
        if (h.IsInvalid) return null;
        var o = new byte[560];
        var q = new byte[12]; q[0] = 52; // StorageDeviceTemperatureProperty
        if (DeviceIoControl(h, 0x2D1400, q, q.Length, o, o.Length, out var ret, 0) && ret >= 28 && BitConverter.ToUInt16(o, 12) > 0) return Sane(BitConverter.ToInt16(o, 26));

        // Bazı NVMe diskler yukarıdakini desteklemez; sağlık kaydındaki (SMART, 0x02) sıcaklık Kelvin'dir
        q = new byte[560];
        foreach (var (at, v) in new[] { (0, 50), (8, 3), (12, 2), (16, 2), (24, 40), (28, 512) }) BitConverter.TryWriteBytes(q.AsSpan(at), v);
        Array.Clear(o);
        return DeviceIoControl(h, 0x2D1400, q, q.Length, o, o.Length, out ret, 0) && ret >= 52 ? Sane(BitConverter.ToUInt16(o, 49) - 273) : null;

        static int? Sane(int t) => t is > 0 and < 120 ? t : null;
    }
}
