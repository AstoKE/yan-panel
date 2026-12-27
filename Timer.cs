namespace YanPanel;

/// <summary>Geri sayım ve odak (25 dk çalışma, 5 dk mola) sayacı. Pencere, tarayıcı ve telefon aynı sayacı görür.</summary>
public sealed class Countdown
{
    private readonly object _gate = new();
    private bool _focus, _break, _done;
    private int _total = 25 * 60, _rounds;
    private long _ends; // çalışıyorsa bitiş anı
    private long _left = 25 * 60_000;

    /// <summary>Süre bitince (başlık, açıklama).</summary>
    public event Action<string, string>? Finished;

    public object Current { get { lock (_gate) return new { focus = _focus, rest = _break, done = _done, total = _total, left = (int)Math.Ceiling(Left / 1000.0), running = _ends > 0, rounds = _rounds }; } }
    private long Left => _ends > 0 ? Math.Max(0, _ends - Environment.TickCount64) : _left;

    public bool Do(string action, int minutes)
    {
        lock (_gate)
        {
            switch (action)
            {
                case "kur" when minutes is >= 1 and <= 1440: _focus = _break = false; _rounds = 0; Begin(minutes); return true;
                case "odak": _focus = true; _break = false; _rounds = 0; Begin(25); return true;
                case "duraklat" when _ends > 0: _left = Left; _ends = 0; return true;
                case "devam" when _ends == 0 && _left > 0: _ends = Environment.TickCount64 + _left; return true;
                case "sifirla": _ends = 0; _done = false; if (_focus) { _focus = _break = false; _rounds = 0; _total = 25 * 60; } _left = _total * 1000L; return true;
                default: return false;
            }
        }
    }
    private void Begin(int minutes) { _done = false; _total = minutes * 60; _left = _total * 1000L; _ends = Environment.TickCount64 + _left; }

    public void Tick()
    {
        string title, text;
        lock (_gate)
        {
            if (_ends == 0 || Left > 0) return;
            if (!_focus) { _ends = 0; _left = 0; _done = true; (title, text) = ("Süre doldu", $"{_total / 60} dakikalık sayaç bitti."); }
            else if (_break) { _break = false; Begin(25); (title, text) = ("Mola bitti", "25 dakikalık çalışma başladı."); }
            else { _rounds++; _break = true; var rest = _rounds % 4 == 0 ? 15 : 5; Begin(rest); (title, text) = ("Mola zamanı", $"{_rounds}. çalışma bitti, {rest} dakika mola."); }
        }
        Finished?.Invoke(title, text);
    }
}
