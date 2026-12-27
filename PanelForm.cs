using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

namespace YanPanel;

/// <summary>Panelin normal penceresi: taşınır, boyutlandırılır, büyütülür. X düğmesi saatin yanına gizler.</summary>
public sealed class PanelForm : Form
{
    private readonly Store _store;
    private readonly string _url;
    private readonly string _dir;
    private readonly WebView2 _view = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.Black };
    private readonly NotifyIcon _tray;
    private bool _exit, _placing, _hintShown, _mini;

    public PanelForm(Store store, int port, string dir)
    {
        _store = store; _dir = dir; _url = $"http://127.0.0.1:{port}/";
        Text = "Yan Panel";
        Icon = new Icon(new MemoryStream(Web.Embedded("yanpanel.ico")));
        FormBorderStyle = FormBorderStyle.Sizable;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = _view.DefaultBackgroundColor;
        MinimumSize = new Size(320, 260);
        TopMost = store.Read(s => s.TopMost);
        Controls.Add(_view);

        var menu = new ContextMenuStrip();
        menu.Opening += (_, _) => BuildMenu(menu);
        BuildMenu(menu);
        _tray = new NotifyIcon { Icon = Icon, Text = "Yan Panel", ContextMenuStrip = menu, Visible = true };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Reveal(); };
        SystemEvents.DisplaySettingsChanged += ScreensChanged;
        PlaceSaved();
        if (store.Read(s => s.Mini)) SetMini(true);
    }

    /// <summary>Açılırken öndeki oyunun ya da programın odağını almaz.</summary>
    protected override bool ShowWithoutActivation => true;

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(_dir, "webview"));
            await _view.EnsureCoreWebView2Async(env);
        }
        catch (Exception ex)
        {
            Log.Once("WebView2", ex);
            MessageBox.Show("Pencere açılamadı. Panel tarayıcıda açılacak.\n\n" + ex.Message, "Yan Panel");
            OpenBrowser(); Hide(); return;
        }
        var core = _view.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = true;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsNonClientRegionSupportEnabled = true; // mini şeridi tutup sürüklemek için
        core.NewWindowRequested += (_, a) => a.Handled = true;
        core.NavigationStarting += (_, a) => a.Cancel = !a.Uri.StartsWith(_url, StringComparison.Ordinal);
        core.ProcessFailed += (_, a) => { if (a.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited) core.Reload(); };
        core.WebMessageReceived += OnMessage;
        core.Navigate(_url);
    }

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith(_url, StringComparison.Ordinal)) return;
        using var doc = JsonDocument.Parse(e.WebMessageAsJson);
        var root = doc.RootElement;
        var value = root.TryGetProperty("value", out var v) ? v : default;
        switch (root.GetProperty("do").GetString())
        {
            case "mini": SetMini(value.GetBoolean()); break;
            case "miniboyut": FitMini(value[0].GetInt32(), value[1].GetInt32()); return;
            case "tema": PaintTitle(value.GetString() != "acik"); return;
            case "ustte": SetTopMost(value.GetBoolean()); break;
            case "baslangic": Autostart.Set(value.GetBoolean()); break;
            case "monitor": Fill(Screen.AllScreens.FirstOrDefault(s => s.DeviceName == value.GetString()) ?? Default()); break;
            case "tarayici": OpenBrowser(); break;
        }
        SendState();
    }

    private void SendState()
    {
        if (_view.CoreWebView2 is null) return;
        var screen = WindowState == FormWindowState.Maximized ? Screen.FromControl(this).DeviceName : null;
        _view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new
        {
            mini = _mini, topMost = _store.Read(s => s.TopMost), autostart = Autostart.On,
            screens = Screen.AllScreens.OrderBy(s => s.Bounds.X).Select((s, i) => new { id = s.DeviceName, name = ScreenName(s, i), current = s.DeviceName == screen }),
        }, Hub.Json));
    }
    private static string ScreenName(Screen s, int i) => $"{i + 1}. ekran · {s.Bounds.Width}×{s.Bounds.Height}{(s.Primary ? " (ana)" : "")}";

    // ---- yerleşim
    private static Screen Default() => Screen.AllScreens.FirstOrDefault(s => !s.Primary) ?? Screen.PrimaryScreen!;
    private static bool OnScreen(Rectangle r) => Screen.AllScreens.Any(s => { var x = Rectangle.Intersect(s.WorkingArea, r); return x.Width > 120 && x.Height > 80; });

    private void PlaceSaved()
    {
        _placing = true;
        var (max, b) = _store.Read(s => (s.Maximized, s.Bounds));
        WindowState = FormWindowState.Normal;
        if (b is { Length: 4 } && OnScreen(new Rectangle(b[0], b[1], b[2], b[3]))) Bounds = new Rectangle(b[0], b[1], b[2], b[3]);
        else Center(Default());
        if (max) WindowState = FormWindowState.Maximized;
        _placing = false;
    }
    private void Center(Screen s)
    {
        var a = s.WorkingArea; int w = Math.Min(980, a.Width * 9 / 10), h = Math.Min(1300, a.Height * 8 / 10);
        var r = new Rectangle(a.X + (a.Width - w) / 2, a.Y + (a.Height - h) / 2, w, h);
        Bounds = r; Bounds = r; // farklı ölçekli ekrana geçerken ilk atamayı Windows yeniden boyutlandırır
    }
    /// <summary>Pencereyi seçilen ekrana taşıyıp büyütür. Önceki boyutuna başlıktaki düğmeyle döner.</summary>
    private void Fill(Screen s) { SetMini(false); _placing = true; WindowState = FormWindowState.Normal; Center(s); WindowState = FormWindowState.Maximized; _placing = false; Save(); }

    /// <summary>Yalnızca saat, yük ve sıcaklıkları gösteren, hep üstte duran ince şerit.</summary>
    private void SetMini(bool on)
    {
        if (on == _mini) return;
        if (on)
        {
            var screen = Screen.FromRectangle(Bounds);
            Save();
            _mini = _placing = true;
            WindowState = FormWindowState.Normal;
            MinimumSize = Size.Empty; FormBorderStyle = FormBorderStyle.None; TopMost = true;
            int round = 2; DwmSetWindowAttribute(Handle, 33, ref round, 4);
            var size = new Size(640, 48);
            var at = _store.Read(s => s.MiniAt) is { Length: 2 } m ? new Point(m[0], m[1]) : new Point(screen.WorkingArea.Right - size.Width - 12, screen.WorkingArea.Top + 12);
            Bounds = Inside(new Rectangle(at, size));
            _placing = false;
        }
        else
        {
            Save();
            _mini = false; _placing = true;
            FormBorderStyle = FormBorderStyle.Sizable; MinimumSize = new Size(320, 260); TopMost = _store.Read(s => s.TopMost);
            PlaceSaved();
        }
        _store.Change(s => s.Mini = on);
    }
    /// <summary>Şerit, içindeki yazıların kapladığı kadar olur. Sağ yarıdaysa sola doğru büyür.</summary>
    private void FitMini(int w, int h)
    {
        if (!_mini || w is < 100 or > 4000 || h is < 20 or > 400) return;
        var a = Screen.FromControl(this).WorkingArea;
        var x = Left + Width / 2 > a.Left + a.Width / 2 ? Right - w : Left;
        Bounds = Inside(new Rectangle(x, Top, w, h));
    }
    private static Rectangle Inside(Rectangle r)
    {
        var a = Screen.FromRectangle(r).WorkingArea;
        return new Rectangle(Math.Max(a.Left, Math.Min(r.X, a.Right - r.Width)), Math.Max(a.Top, Math.Min(r.Y, a.Bottom - r.Height)), r.Width, r.Height);
    }

    private void Save()
    {
        if (_mini) { if (!_placing) _store.Change(s => s.MiniAt = [Left, Top]); return; }
        if (_placing || !IsHandleCreated || WindowState == FormWindowState.Minimized) return;
        var max = WindowState == FormWindowState.Maximized;
        var b = max ? RestoreBounds : Bounds;
        int[] now = [b.X, b.Y, b.Width, b.Height];
        if (_store.Read(s => s.Maximized == max && s.Bounds is { } o && o.SequenceEqual(now))) return;
        _store.Change(x => { x.Maximized = max; x.Bounds = now; });
        SendState();
    }
    protected override void OnResizeEnd(EventArgs e) { base.OnResizeEnd(e); Save(); }
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (WindowState != _last) { _last = WindowState; if (!_placing) BeginInvoke(Save); }
    }
    private FormWindowState _last;

    // Monitör çıkarılınca pencere görünmez bir yerde kalmasın
    private void ScreensChanged(object? s, EventArgs e) { if (IsHandleCreated) BeginInvoke(() => { if (_mini) Bounds = Inside(Bounds); else if (WindowState == FormWindowState.Normal && !OnScreen(Bounds)) { _placing = true; Center(Default()); _placing = false; } SendState(); }); }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); PaintTitle(_store.Read(s => s.Theme) != "acik"); }
    /// <summary>Başlık çubuğunu panelin rengine boyar.</summary>
    private void PaintTitle(bool dark)
    {
        int on = dark ? 1 : 0, color = ColorTranslator.ToWin32(dark ? Color.Black : Color.FromArgb(230, 234, 234));
        DwmSetWindowAttribute(Handle, 20, ref on, 4); DwmSetWindowAttribute(Handle, 35, ref color, 4);
    }
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint h, int what, ref int value, int size);

    // ---- görünürlük
    public void Reveal() { Show(); if (WindowState == FormWindowState.Minimized) WindowState = _store.Read(s => s.Maximized) ? FormWindowState.Maximized : FormWindowState.Normal; Activate(); }
    private void HideToTray()
    {
        Save();
        Hide();
        if (_hintShown) return;
        _hintShown = true;
        _tray.ShowBalloonTip(4000, "Yan Panel açık kaldı", "Geri getirmek için saatin yanındaki simgeye tıkla. Kapatmak için sağ tıkla, Çıkış'ı seç.", ToolTipIcon.Info);
    }
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_exit && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; HideToTray(); return; }
        Save();
        SystemEvents.DisplaySettingsChanged -= ScreensChanged;
        _tray.Visible = false; _tray.Dispose();
        base.OnFormClosing(e);
    }
    public void Notify(string title, string text)
    {
        System.Media.SystemSounds.Exclamation.Play();
        _tray.ShowBalloonTip(8000, title, text, ToolTipIcon.Info);
    }
    private void SetTopMost(bool on) { TopMost = on || _mini; _store.Change(s => s.TopMost = on); }
    private void OpenBrowser() => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_url) { UseShellExecute = true })?.Dispose();

    private void BuildMenu(ContextMenuStrip m)
    {
        m.Items.Clear();
        m.Items.Add("Göster", null, (_, _) => Reveal());
        m.Items.Add(new ToolStripMenuItem("Mini mod", null, (_, _) => { SetMini(!_mini); Reveal(); SendState(); }) { Checked = _mini });
        m.Items.Add("Tarayıcıda aç", null, (_, _) => OpenBrowser());
        m.Items.Add(new ToolStripSeparator());
        var i = 0;
        foreach (var s in Screen.AllScreens.OrderBy(s => s.Bounds.X)) m.Items.Add("Büyüt: " + ScreenName(s, i++), null, (_, _) => { Fill(s); Reveal(); SendState(); });
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add(new ToolStripMenuItem("Her zaman üstte", null, (_, _) => { SetTopMost(!_store.Read(s => s.TopMost)); SendState(); }) { Checked = _store.Read(s => s.TopMost) });
        m.Items.Add(new ToolStripMenuItem("Windows ile başlat", null, (_, _) => { Autostart.Set(!Autostart.On); SendState(); }) { Checked = Autostart.On });
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Çıkış", null, (_, _) => { _exit = true; Close(); });
    }
}

/// <summary>Başlangıç klasöründeki kısayol: Görev Yöneticisi'nden de görülür ve kapatılabilir.</summary>
public static class Autostart
{
    private static string Link => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Yan Panel.lnk");
    public static bool On => File.Exists(Link);
    public static void Set(bool on)
    {
        if (!on) { File.Delete(Link); return; }
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        var l = shell.CreateShortcut(Link);
        l.TargetPath = Environment.ProcessPath; l.WorkingDirectory = Path.GetDirectoryName(Environment.ProcessPath); l.Save();
    }
}
