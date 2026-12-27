using Ical.Net.CalendarComponents;

namespace YanPanel;

public sealed record AgendaItem(string Title, string? Place, long Start, long End, bool AllDay);

/// <summary>
/// Takvimin gizli iCal adresinden yaklaşan etkinlikler. Adres yalnızca ayar dosyasında durur; arayüze ve telefona gönderilmez.
/// </summary>
public sealed class Agenda(Store store)
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 20 << 20 };
    private DateTime _due;
    private volatile Dictionary<string, string> _texts = new();
    private volatile AgendaItem[]? _items;
    private volatile string? _error;
    public object? Current => store.Read(s => s.Calendars.Count) == 0 ? null : new { items = _items, error = _error };

    public async Task Refresh()
    {
        var urls = store.Read(s => s.Calendars.ToArray());
        if (urls.Length == 0) { _items = null; _texts = new(); return; }
        if (DateTime.UtcNow < _due) return;
        _due = DateTime.UtcNow.AddMinutes(10);
        var texts = new Dictionary<string, string>(); string? error = null;
        foreach (var u in urls)
            try { texts[u] = await _http.GetStringAsync(u); }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
            {
                error = "Takvim güncellenemedi."; _due = DateTime.UtcNow.AddMinutes(2);
                if (_texts.TryGetValue(u, out var old)) texts[u] = old;
            }
        _texts = texts;
        _items = [.. texts.Values.SelectMany(t => Upcoming(t, DateTime.Now)).DistinctBy(i => (i.Title, i.Start, i.End)).OrderBy(i => i.Start).ThenByDescending(i => i.AllDay).Take(12)];
        _error = error;
    }

    /// <summary>Adresleri kaydetmeden önce gerçekten takvim olduklarını denetler. Sorun yoksa null döner.</summary>
    public async Task<string?> Set(string[] urls)
    {
        if (urls.Length > 5) return "En çok 5 takvim eklenebilir.";
        foreach (var u in urls)
        {
            if (!Uri.TryCreate(u, UriKind.Absolute, out var a) || a.Scheme != "https") return "Adres https:// ile başlamalı.";
            try { if (!(await _http.GetStringAsync(a)).TrimStart().StartsWith("BEGIN:VCALENDAR", StringComparison.Ordinal)) return "Bu adres bir takvim değil. iCal biçimindeki gizli adresi kopyaladığından emin ol."; }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { return "Takvime ulaşılamadı. Adresi kontrol et."; }
        }
        store.Change(s => s.Calendars = [.. urls]);
        _due = default; await Refresh();
        return null;
    }

    public static AgendaItem[] Upcoming(string ics, DateTime now)
    {
        var from = now.Date; var to = from.AddDays(8);
        var cal = Ical.Net.Calendar.Load(ics);
        return [.. cal.GetOccurrences<CalendarEvent>(from.AddDays(-1), to).Select(o => (o, e: (CalendarEvent)o.Source)).Where(x => x.e.Status != "CANCELLED").Select(x =>
        {
            var all = x.e.IsAllDay;
            // Tüm gün süren etkinlik saat dilimine göre kaymaz
            DateTime Local(Ical.Net.DataTypes.IDateTime d) => all ? DateTime.SpecifyKind(d.Value.Date, DateTimeKind.Local) : d.AsUtc.ToLocalTime();
            var start = Local(x.o.Period.StartTime); var end = x.o.Period.EndTime is { } f ? Local(f) : start;
            return (start, end, item: new AgendaItem(string.IsNullOrWhiteSpace(x.e.Summary) ? "(Başlıksız)" : x.e.Summary, string.IsNullOrWhiteSpace(x.e.Location) ? null : x.e.Location, new DateTimeOffset(start).ToUnixTimeMilliseconds(), new DateTimeOffset(end).ToUnixTimeMilliseconds(), all));
        }).Where(x => x.end > now && x.start < to).Select(x => x.item)];
    }
}
