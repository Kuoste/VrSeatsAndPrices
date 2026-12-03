using System.Globalization;
using VrSeats.Core.Pricing;
using VrSeats.Core.Vr;

// Usage: VrSeats.Probe [FROM] [TO] [DAYS] [yyyy-MM-dd] [direct] [dep=H-H] [arr=H-H] [maxdur=H] [cabins]
//   e.g. VrSeats.Probe HKI OL 30 2026-07-01 direct dep=6-21 arr=6-23
string from = "HKI", to = "OL";
int days = 30;
DateOnly start = DateOnly.FromDateTime(DateTime.Today).AddDays(1);
var scope = JourneyScope.All;
var filter = new ScheduleFilter();
int posSeen = 0;

foreach (var raw in args)
{
    var a = raw.Trim();
    if (a.Equals("direct", StringComparison.OrdinalIgnoreCase)) { filter = filter with { DirectOnly = true }; }
    else if (a.Equals("cabins", StringComparison.OrdinalIgnoreCase)) { scope = JourneyScope.OnlyBedCabins; }
    else if (a.StartsWith("dep=", StringComparison.OrdinalIgnoreCase)) { filter = WithWindow(filter, a[4..], dep: true); }
    else if (a.StartsWith("arr=", StringComparison.OrdinalIgnoreCase)) { filter = WithWindow(filter, a[4..], dep: false); }
    else if (a.StartsWith("maxdur=", StringComparison.OrdinalIgnoreCase) && double.TryParse(a[7..], CultureInfo.InvariantCulture, out var h))
        { filter = filter with { MaxDuration = TimeSpan.FromHours(h) }; }
    else if (DateOnly.TryParse(a, out var dd)) { start = dd; }
    else if (int.TryParse(a, out var n)) { days = n; }
    else { if (posSeen++ == 0) from = a.ToUpperInvariant(); else to = a.ToUpperInvariant(); }
}
DateOnly end = start.AddDays(days - 1);

Console.WriteLine($"VR price calendar  {from} -> {to}   {start:yyyy-MM-dd} .. {end:yyyy-MM-dd}  ({days} days)");
Console.WriteLine("Filter: " + DescribeFilter(filter, scope));
Console.WriteLine(new string('-', 64));

using var client = new VrClient();
var svc = new PriceCalendarService(client, maxConcurrency: 4);

int done = 0;
var byDate = new Dictionary<DateOnly, IReadOnlyList<JourneyOption>>();
var progress = new Progress<PriceCalendarService.DayResult>(r =>
{
    lock (byDate) byDate[r.Date] = r.Matching;
    Console.Write($"\rQuerying… {Interlocked.Increment(ref done)}/{days}");
});

var sw = System.Diagnostics.Stopwatch.StartNew();
PriceCalendar calendar;
try
{
    calendar = await svc.BuildAsync(from, to, start, end, scope, filter.AsPredicate(), progress);
}
catch (VrHttpException ex)
{
    // Since late 2026 vr.fi's firewall blocks searchJourney from plain HTTP clients.
    Console.WriteLine($"\n{ex.Message}");
    if (ex.BlockedByFirewall)
        Console.WriteLine("Use the price calendar in VrSeats.Host instead: it fetches through its vr.fi browser page.");
    return 2;
}
sw.Stop();
Console.WriteLine($"\rDone in {sw.Elapsed.TotalSeconds:F1}s.{new string(' ', 24)}\n");

// Month grid (Mon-aligned), cheapest day starred.
var cheapest = calendar.Cheapest;
string[] wd = { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };
Console.WriteLine("      " + string.Join("  ", wd.Select(w => w.PadLeft(6))));
int lead = ((int)start.DayOfWeek + 6) % 7;
for (var rowDate = start.AddDays(-lead); rowDate <= end; rowDate = rowDate.AddDays(7))
{
    var cells = new List<string>();
    for (int i = 0; i < 7; i++)
    {
        var cell = rowDate.AddDays(i);
        if (cell < start || cell > end) { cells.Add("      "); continue; }
        var dp = calendar[cell];
        string txt = dp?.LowestPrice is decimal p ? p.ToString("0") : "  -";
        cells.Add((cheapest != null && cell == cheapest.Date ? "*" + txt : txt).PadLeft(6));
    }
    string wk = $"wk{ISOWeek.GetWeekOfYear(rowDate.ToDateTime(TimeOnly.MinValue)):D2}";
    Console.WriteLine(wk.PadRight(6) + string.Join("  ", cells));
}

Console.WriteLine();
var avail = calendar.Days.Count(x => x.Available);
Console.WriteLine($"Days with matching offers: {avail}/{days}");
if (cheapest != null)
{
    Console.WriteLine($"Cheapest: {cheapest.Date:yyyy-MM-dd} ({cheapest.Date.DayOfWeek})  {cheapest.LowestPrice:0.00} EUR");
    if (byDate.TryGetValue(cheapest.Date, out var opts))
    {
        Console.WriteLine("  matching trains that day:");
        foreach (var o in opts.OrderBy(o => o.TotalPrice).Take(6))
            Console.WriteLine($"    {o.DepartureTime:HH:mm}->{o.ArrivalTime:HH:mm} {(o.IsDirect ? "direct " : $"{o.Legs.Count} legs")}  {o.Duration:hh\\:mm}h  {o.TotalPrice:0.00} EUR");
    }
}
return 0;

static ScheduleFilter WithWindow(ScheduleFilter f, string spec, bool dep)
{
    var parts = spec.Split('-', 2);
    TimeOnly? lo = TryHour(parts.ElementAtOrDefault(0));
    TimeOnly? hi = TryHour(parts.ElementAtOrDefault(1));
    return dep
        ? f with { DepartAfter = lo ?? f.DepartAfter, DepartBefore = hi ?? f.DepartBefore }
        : f with { ArriveAfter = lo ?? f.ArriveAfter, ArriveBy = hi ?? f.ArriveBy };

    static TimeOnly? TryHour(string? s) =>
        int.TryParse(s, out var h) && h is >= 0 and <= 24 ? new TimeOnly(h % 24, 0) : null;
}

static string DescribeFilter(ScheduleFilter f, JourneyScope scope)
{
    var parts = new List<string>();
    if (f.DepartAfter != null || f.DepartBefore != null) parts.Add($"depart {f.DepartAfter?.ToString("HH:mm") ?? "*"}–{f.DepartBefore?.ToString("HH:mm") ?? "*"}");
    if (f.ArriveAfter != null || f.ArriveBy != null) parts.Add($"arrive {f.ArriveAfter?.ToString("HH:mm") ?? "*"}–{f.ArriveBy?.ToString("HH:mm") ?? "*"}");
    if (f.MaxDuration != null) parts.Add($"≤{f.MaxDuration.Value.TotalHours:0.#}h");
    if (f.DirectOnly) parts.Add("direct only");
    if (scope == JourneyScope.OnlyBedCabins) parts.Add("bed cabins only");
    return parts.Count == 0 ? "(none)" : string.Join(", ", parts);
}
