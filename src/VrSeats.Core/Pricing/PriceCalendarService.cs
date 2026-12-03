using VrSeats.Core.Vr;

namespace VrSeats.Core.Pricing;

/// <summary>
/// Builds a multi-month cheapest-price-per-day calendar by querying vr.fi one day at a time
/// (journey.searchJourney). This is what extends the website's ~one-week hintakalenteri to
/// arbitrary ranges. Strictly sequential, with a pause between days.
/// </summary>
public sealed class PriceCalendarService(VrClient client, TimeSpan? spacing = null)
{
    private readonly TimeSpan _spacing = spacing ?? TimeSpan.FromMilliseconds(150); // be a polite guest

    /// <summary>One day: its cheapest bookable price and the bookable options, so callers can drill in.</summary>
    public sealed record DayResult(DateOnly Date, DayPrice Price, IReadOnlyList<JourneyOption> Matching);

    /// <summary>Reads every day from <paramref name="start"/> to <paramref name="end"/>, reporting each as it lands.</summary>
    public async Task<IReadOnlyList<DayResult>> BuildAsync(
        string origin, string destination, DateOnly start, DateOnly end,
        JourneyScope scope = JourneyScope.All,
        IProgress<DayResult>? progress = null,
        CancellationToken ct = default)
    {
        if (end < start) (start, end) = (end, start);

        var results = new List<DayResult>();
        for (var date = start; date <= end; date = date.AddDays(1))
        {
            if (results.Count > 0) await Task.Delay(_spacing, ct).ConfigureAwait(false);
            var options = await client.SearchJourneyAsync(origin, destination, date, scope, ct: ct).ConfigureAwait(false);
            var bookable = options.Where(o => o.Available).ToList();
            var lowest = bookable.Count == 0 ? (decimal?)null : bookable.Min(o => o.TotalPrice);
            var day = new DayResult(date, new DayPrice(date, lowest), bookable);
            results.Add(day);
            progress?.Report(day);
        }
        return results;
    }
}
