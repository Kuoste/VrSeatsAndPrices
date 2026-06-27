using System.Globalization;
using System.Text;
using System.Text.Json;

namespace VrSeats.Core.Pricing;

/// <summary>
/// Renders a <see cref="PriceCalendar"/> as Monday-first month grids, each day colored by how its
/// cheapest price compares to the range (green = cheap → red = dear). Days are clickable: the page
/// posts the chosen ISO date back via window.chrome.webview.postMessage so the host can adopt it.
/// </summary>
public static class PriceCalendarHtml
{
    /// <summary>One train option on a given day, for the per-day hover list.</summary>
    public sealed record DayTrain(string Label, decimal Price);

    public static string Compose(PriceCalendar cal, string title,
        IReadOnlyDictionary<DateOnly, IReadOnlyList<DayTrain>>? dayTrains = null)
    {
        var days = cal.Days.Where(d => d.Available).ToList();
        decimal min = days.Count > 0 ? days.Min(d => d.LowestPrice!.Value) : 0;
        decimal max = days.Count > 0 ? days.Max(d => d.LowestPrice!.Value) : 0;
        var cheapest = cal.Cheapest;

        var body = new StringBuilder();
        if (cal.First is null)
        {
            body.Append("<p class='warn'>No priced days in this range.</p>");
        }
        else
        {
            var first = new DateOnly(cal.First.Value.Year, cal.First.Value.Month, 1);
            var last = cal.Last!.Value;
            for (var month = first; month <= last; month = month.AddMonths(1))
                body.Append(RenderMonth(cal, month, min, max, cheapest?.Date));
        }

        var trainsJson = JsonSerializer.Serialize(
            (dayTrains ?? new Dictionary<DateOnly, IReadOnlyList<DayTrain>>())
                .ToDictionary(kv => kv.Key.ToString("yyyy-MM-dd"),
                              kv => kv.Value.Select(t => new { l = t.Label, p = t.Price })));

        return Page(title, body.ToString(),
            cheapest is null ? "" : $"Cheapest: €{cheapest.LowestPrice:0.00} on {cheapest.Date:ddd d.M.yyyy}",
            trainsJson);
    }

    private static string RenderMonth(PriceCalendar cal, DateOnly month, decimal min, decimal max, DateOnly? cheapest)
    {
        var sb = new StringBuilder();
        var fi = CultureInfo.GetCultureInfo("fi-FI");
        sb.Append($"<section class='month'><h2>{month.ToString("MMMM yyyy", fi)}</h2><table><thead><tr>");
        foreach (var wd in new[] { "Ma", "Ti", "Ke", "To", "Pe", "La", "Su" }) sb.Append($"<th>{wd}</th>");
        sb.Append("</tr></thead><tbody><tr>");

        int daysInMonth = DateTime.DaysInMonth(month.Year, month.Month);
        var firstDay = new DateOnly(month.Year, month.Month, 1);
        int lead = ((int)firstDay.DayOfWeek + 6) % 7; // Monday-first
        for (int i = 0; i < lead; i++) sb.Append("<td class='empty'></td>");

        int col = lead;
        for (int day = 1; day <= daysInMonth; day++)
        {
            var date = new DateOnly(month.Year, month.Month, day);
            var dp = cal[date];
            if (dp is { Available: true })
            {
                decimal p = dp.LowestPrice!.Value;
                double t = max > min ? (double)((p - min) / (max - min)) : 0;
                int hue = (int)Math.Round(120 * (1 - t)); // 120=green … 0=red
                string cls = date == cheapest ? "day best" : "day";
                // No title= attribute: the native tooltip would cover the HTML train popover.
                sb.Append($"<td class='{cls}' style='background:hsl({hue},65%,86%)' data-date='{date:yyyy-MM-dd}'>" +
                          $"<div class='dn'>{day}</div><div class='pr'>€{p:0.##}</div></td>");
            }
            else
            {
                sb.Append($"<td class='day none'><div class='dn'>{day}</div><div class='pr'>–</div></td>");
            }

            if (++col % 7 == 0) sb.Append("</tr><tr>");
        }
        while (col % 7 != 0) { sb.Append("<td class='empty'></td>"); col++; }
        sb.Append("</tr></tbody></table></section>");
        return sb.ToString();
    }

    private static string Esc(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static string Page(string title, string body, string cheapest, string trainsJson) => $$"""
<!doctype html><html><head><meta charset="utf-8"><title>{{Esc(title)}}</title>
<style>
  body { font-family:'Segoe UI',system-ui,sans-serif; margin:0; background:#f4f5f7; color:#1b2330; }
  header { position:sticky; top:0; background:#fff; border-bottom:1px solid #e2e5ea; padding:10px 16px; z-index:5; box-shadow:0 1px 4px rgba(0,0,0,.05); }
  header h1 { font-size:15px; margin:0 0 4px; }
  .sub { font-size:12px; color:#5a6473; }
  main { padding:14px 16px 60px; display:flex; flex-wrap:wrap; gap:16px; align-items:flex-start; }
  section.month { background:#fff; border:1px solid #e2e5ea; border-radius:8px; padding:10px 12px; }
  section.month h2 { font-size:13px; margin:0 0 8px; text-transform:capitalize; }
  table { border-collapse:separate; border-spacing:3px; }
  th { font-size:11px; color:#8a93a3; font-weight:600; width:46px; padding:2px 0; }
  td { width:46px; height:40px; vertical-align:top; border-radius:5px; text-align:center; }
  td.empty { background:transparent; }
  td.day { cursor:pointer; border:1px solid rgba(0,0,0,.06); }
  td.day:hover { outline:2px solid #2b6cb0; }
  td.none { background:#f0f1f3; color:#b3b9c2; cursor:default; }
  td.best { outline:2px solid #1a7f37; }
  .dn { font-size:10px; color:#5a6473; text-align:left; padding:2px 0 0 4px; }
  .pr { font-size:12px; font-weight:600; margin-top:1px; }
  .warn { color:#b06a00; font-size:13px; padding:16px; }
  #pop { position:absolute; display:none; z-index:50; min-width:210px; max-height:320px; overflow:auto;
         background:#fff; border:1px solid #cbd2da; border-radius:8px; box-shadow:0 6px 20px rgba(0,0,0,.18);
         padding:6px 0; font-size:12px; }
  #pop .ph { font-weight:600; padding:2px 12px 6px; border-bottom:1px solid #eef0f3; margin-bottom:4px; color:#1b2330; }
  #pop .tr { display:flex; justify-content:space-between; gap:14px; padding:3px 12px; }
  #pop .tr:hover { background:#f3f6fa; }
  #pop .tr .p { font-weight:600; color:#5a6473; }
  #pop .tr.best { background:#e7f6ec; }
  #pop .tr.best .p { color:#1a7f37; }
  #pop .none { padding:4px 12px; color:#8a93a3; }
</style></head>
<body>
<header><h1>{{Esc(title)}}</h1><div class="sub">{{Esc(cheapest)}} · hover a day for trains · click to set the date</div></header>
<main>{{body}}</main>
<div id="pop"></div>
<script id="trains" type="application/json">{{trainsJson}}</script>
<script>
  const TRAINS = JSON.parse(document.getElementById('trains').textContent);
  const pop = document.getElementById('pop');
  function showPop(td) {
    const list = TRAINS[td.dataset.date];
    let html = '<div class="ph">' + td.dataset.date + '</div>';
    if (!list || !list.length) html += '<div class="none">no trains</div>';
    else {
      const min = Math.min(...list.map(x => x.p));
      html += list.map(x => '<div class="tr' + (x.p === min ? ' best' : '') + '">' +
        '<span>' + x.l + '</span><span class="p">€' + x.p.toFixed(2) + '</span></div>').join('');
    }
    pop.innerHTML = html;
    pop.style.display = 'block';
    const r = td.getBoundingClientRect(), pw = pop.offsetWidth;
    let left = window.scrollX + r.right + 6;
    if (left + pw > window.scrollX + document.documentElement.clientWidth - 4) left = window.scrollX + r.left - pw - 6;
    pop.style.left = left + 'px';
    pop.style.top = (window.scrollY + r.top) + 'px';
  }
  for (const td of document.querySelectorAll('td.day[data-date]')) {
    td.addEventListener('mouseenter', () => showPop(td));
    td.addEventListener('mouseleave', () => { pop.style.display = 'none'; });
    td.addEventListener('click', () => window.chrome.webview.postMessage(td.dataset.date));
  }
</script>
</body></html>
""";
}
