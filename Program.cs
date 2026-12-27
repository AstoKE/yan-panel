namespace YanPanel;

static class Program
{
    /// <summary>--veri KLASÖR: ayar klasörü; --penceresiz: yalnızca web sunucusu; --port N; --ag-adresi IP.
    /// --yonetici-dosya YOL [--ad AD]: favorilere yönetici olarak açılan dosya ekler; --baslangic: Windows ile başlatmayı açar.</summary>
    [STAThread]
    static int Main(string[] args)
    {
        string? Arg(string n) { var i = Array.IndexOf(args, n); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        var dir = Path.GetFullPath(Arg("--veri") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YanPanel"));
        var id = "YanPanel-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(dir.ToLowerInvariant())))[..12];
        using var single = new Mutex(true, id, out var first);
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, id + "-goster");
        if (!first) { show.Set(); return 0; } // zaten açık: açık olanı öne getir

        var store = new Store(dir);
        Log.File = Path.Combine(dir, "hata.log");
        if (Arg("--yonetici-dosya") is { } file) Apps.AddAdminFile(store, file, Arg("--ad") ?? Path.GetFileNameWithoutExtension(file));
        if (args.Contains("--baslangic")) Autostart.Set(true);
        var stop = new CancellationTokenSource();
        var hub = new Hub(store);
        var web = new Web(hub, store) { LanBind = System.Net.IPAddress.TryParse(Arg("--ag-adresi"), out var ip) ? ip : System.Net.IPAddress.Any };
        try
        {
            Task.Run(async () => { await web.StartLocal(int.TryParse(Arg("--port"), out var p) ? p : store.Read(s => s.Port)); await web.ApplyLan(); }).GetAwaiter().GetResult();
        }
        catch (Exception e)
        {
            Log.Once("Başlangıç", e);
            MessageBox.Show("Yan Panel başlatılamadı: " + e.Message, "Yan Panel", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
        hub.Start(stop.Token);

        if (args.Contains("--penceresiz")) { Thread.Sleep(Timeout.Infinite); return 0; }

        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Once("Pencere", e.Exception);
        using var form = new PanelForm(store, web.Port, dir);
        hub.Countdown.Finished += (title, text) => { if (form.IsHandleCreated) form.BeginInvoke(() => form.Notify(title, text)); };
        ThreadPool.RegisterWaitForSingleObject(show, (_, _) => { if (form.IsHandleCreated) form.BeginInvoke(form.Reveal); }, null, -1, false);
        Application.Run(form);
        stop.Cancel();
        return 0;
    }
}
