using VrSeats.Core.Vr;

namespace VrSeats.Core.Pricing;

/// <summary>
/// Builds a multi-month cheapest-price-per-day calendar by querying vr.fi one day at a time
/// (journey.searchJourney). This is what extends the website's ~one-week hintakalenteri to
/// arbitrary ranges. An optional filter lets "cheapest" respect schedule constraints, e.g.
/// ignore 3 AM departures.
/// </summary>
public sealed class PriceCalendarService
{
    private readonly VrClient _client;
    private readonly int _maxConcurrency;
    private readonly TimeSpan _minSpacing;

    public PriceCalendarService(VrClient client, int maxConcurrency = 3, TimeSpan? minSpacing = null)
    {
        _client = client;
        _maxConcurrency = Math.Max(1, maxConcurrency);
        _minSpacing = minSpacing ?? TimeSpan.FromMilliseconds(120); // be a polite guest
    }

    /// <summary>Per-day result including the matching options, so callers can drill in.</summary>
    public sealed record DayResult(DateOnly Date, DayPrice Price, IReadOnlyList<JourneyOption> Matching);

    public async Task<PriceCalendar> BuildAsync(
        string origin, string destination, DateOnly start, DateOnly end,
        JourneyScope scope = JourneyScope.All,
        Func<JourneyOption, bool>? filter = null,
        IProgress<DayResult>? progress = null,
        CancellationToken ct = default)
    {
        var results = await BuildResultsAsync(origin, destination, start, end, scope, filter, progress, ct)
            .ConfigureAwait(false);
        var calendar = new PriceCalendar(origin, destination);
        calendar.Merge(results.Select(r => r.Price));
        return calendar;
    }

    /// <summary>
    /// Like <see cref="BuildAsync"/> but returns the full per-day results (price + the matching
    /// journey options), so callers can show each day's trains, not just the cheapest price.
    /// </summary>
    public async Task<IReadOnlyList<DayResult>> BuildResultsAsync(
        string origin, string destination, DateOnly start, DateOnly end,
        JourneyScope scope = JourneyScope.All,
        Func<JourneyOption, bool>? filter = null,
        IProgress<DayResult>? progress = null,
        CancellationToken ct = default)
    {
        if (end < start) (start, end) = (end, start);

        var dates = new List<DateOnly>();
        for (var d = start; d <= end; d = d.AddDays(1)) dates.Add(d);

        using var gate = new SemaphoreSlim(_maxConcurrency);
        var results = new DayResult[dates.Count];

        var tasks = dates.Select(async (date, i) =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await Task.Delay(_minSpacing, ct).ConfigureAwait(false);
                var options = await _client.SearchJourneyAsync(origin, destination, date, scope, ct: ct).ConfigureAwait(false);
                var matching = (filter is null ? options : options.Where(filter))
                    .Where(o => o.Available).ToList();
                var lowest = matching.Count == 0 ? (decimal?)null : matching.Min(o => o.TotalPrice);
                var dr = new DayResult(date, new DayPrice(date, lowest), matching);
                results[i] = dr;
                progress?.Report(dr);
            }
            finally { gate.Release(); }
        }).ToArray();

        await Task.WhenAll(tasks).ConfigureAwait(false);
        return results.Where(r => r is not null).ToList();
    }
}
