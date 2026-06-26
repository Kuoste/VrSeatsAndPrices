namespace VrSeats.Core.Pricing;

/// <summary>Cheapest available price for a single departure date on a given origin/destination.</summary>
public sealed record DayPrice(DateOnly Date, decimal? LowestPrice, string Currency = "EUR")
{
    public bool Available => LowestPrice is > 0;
}

/// <summary>
/// A multi-month cheapest-price-per-day view for one origin/destination pair — the thing
/// vr.fi's built-in hintakalenteri only shows ~one week of. Assembled by merging the
/// per-week windows the booking site returns.
/// </summary>
public sealed class PriceCalendar
{
    private readonly SortedDictionary<DateOnly, DayPrice> _days = new();

    public string Origin { get; }
    public string Destination { get; }

    public PriceCalendar(string origin, string destination)
    {
        Origin = origin;
        Destination = destination;
    }

    public IReadOnlyCollection<DayPrice> Days => _days.Values;
    public DateOnly? First => _days.Count == 0 ? null : _days.Keys.First();
    public DateOnly? Last => _days.Count == 0 ? null : _days.Keys.Last();

    /// <summary>Merge in a window of day-prices. Later writes for the same date win (fresher data).</summary>
    public void Merge(IEnumerable<DayPrice> window)
    {
        foreach (var d in window) _days[d.Date] = d;
    }

    public DayPrice? Cheapest =>
        _days.Values.Where(d => d.Available).OrderBy(d => d.LowestPrice).FirstOrDefault();

    public DayPrice? this[DateOnly date] => _days.TryGetValue(date, out var d) ? d : null;
}
