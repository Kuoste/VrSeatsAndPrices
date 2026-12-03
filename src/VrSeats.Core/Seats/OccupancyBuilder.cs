using VrSeats.Core.Digitraffic;
using VrSeats.Core.Vr;

namespace VrSeats.Core.Seats;

/// <summary>
/// Builds a train's per-seat occupancy over a trip: slices the train's commercial stops to the
/// trip, then reads the wagon map of each consecutive sellable segment and folds it into an
/// <see cref="OccupancyMatrix"/>. Pairs the train isn't sold for (micro-hops such as HKI→PSL on an
/// IC) are merged into the next sellable segment. Strictly sequential and paced; the first failed
/// segment stops the walk with vr.fi's answer.
///
/// I/O comes in from outside so the walk itself is testable: the journey search (to pick a train),
/// the train's stop times (Digitraffic) and the segment reader (in the host, a script in its vr.fi page).
/// </summary>
public sealed class OccupancyBuilder
{
    /// <summary>A train's ordered commercial stops with scheduled times (see <see cref="DigitrafficClient.GetCommercialStopTimesAsync"/>).</summary>
    public delegate Task<IReadOnlyList<(string Code, DateTimeOffset? Time)>> StopTimesSource(
        DateOnly date, string trainNumber, CancellationToken ct);

    /// <summary>Reads one segment's wagon map; <paramref name="date"/> is yyyy-MM-dd.</summary>
    public delegate Task<SegmentResult> SegmentReader(
        string from, string to, string date, string trainNumber, CancellationToken ct);

    private readonly VrClient _vr;
    private readonly StopTimesSource _stopTimes;
    private readonly SegmentReader _readSegment;
    private readonly TimeProvider _time;

    /// <summary>Pause before trying a longer pair after one the train isn't sold for.</summary>
    public TimeSpan HopPause { get; init; } = TimeSpan.FromMilliseconds(800);

    /// <summary>Pause between sellable segments.</summary>
    public TimeSpan SegmentPause { get; init; } = TimeSpan.FromSeconds(1);

    public OccupancyBuilder(VrClient vr, StopTimesSource stopTimes, SegmentReader readSegment, TimeProvider? time = null)
    {
        _vr = vr;
        _stopTimes = stopTimes;
        _readSegment = readSegment;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>
    /// Builds the occupancy of <paramref name="train"/> (or, if null, the day's first direct train
    /// that isn't sold out) from <paramref name="from"/> to <paramref name="to"/>. Returns the train used and the matrix.
    /// </summary>
    public async Task<(string Train, OccupancyMatrix Matrix)> BuildAsync(
        string from, string to, DateOnly date, string? train = null, bool majorStopsOnly = true,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(train))
        {
            progress?.Report("Finding direct trains…");
            train = await PickTrainAsync(from, to, date, ct).ConfigureAwait(false);
            progress?.Report($"Train {train}.");
        }

        var stopTimes = await _stopTimes(date, train, ct).ConfigureAwait(false);
        var route = DigitrafficClient.Slice(stopTimes.Select(s => s.Code).ToList(), from, to);
        if (route.Count < 2) throw new InvalidOperationException($"Train {train} doesn't run {from}→{to} on {date:yyyy-MM-dd}.");

        IReadOnlyList<string> span = route;
        if (majorStopsOnly)
        {
            span = Stations.CoarsenToMajor(route);
            progress?.Report($"Major stops only: {span.Count} of {route.Count} stops.");
        }
        span = DropPassedStops(span, stopTimes, date, progress);
        if (span.Count < 2) throw new InvalidOperationException($"Train {train} has already passed {from}.");

        var segments = await ReadSegmentsAsync(span, date.ToString("yyyy-MM-dd"), train, progress, ct).ConfigureAwait(false);
        if (segments.Count == 0)
            throw new InvalidOperationException($"vr.fi doesn't sell train {train} between any of the stops {from}→{to}.");

        var matrix = new OccupancyMatrix([segments[0].From, .. segments.Select(s => s.To)]);
        for (int s = 0; s < segments.Count; s++)
        {
            var map = WagonMap.Parse(segments[s].MapJson);
            if (s == 0) matrix.SetCoaches(map.Coaches); // composition is constant across legs
            matrix.ApplySegment(s, map.Seats);
        }
        return (train, matrix);
    }

    private async Task<string> PickTrainAsync(string from, string to, DateOnly date, CancellationToken ct)
    {
        var options = await _vr.SearchJourneyAsync(from, to, date, ct: ct).ConfigureAwait(false);
        var directs = options.Where(o => o.IsDirect).OrderBy(o => o.DepartureTime).ToList();
        if (directs.Count == 0) throw new InvalidOperationException($"No direct train {from}→{to} on {date:yyyy-MM-dd}.");
        // A sold-out train (vr.fi quotes price 0) has nothing to show but taken seats: skip it.
        return directs.FirstOrDefault(o => o.Available)?.Legs[0].TrainNumber
               ?? throw new InvalidOperationException($"Every direct train {from}→{to} on {date:yyyy-MM-dd} is sold out.");
    }

    /// <summary>When riding today, drops the stops the train has already left, so the map starts at the next one.</summary>
    private IReadOnlyList<string> DropPassedStops(IReadOnlyList<string> span,
        IReadOnlyList<(string Code, DateTimeOffset? Time)> stopTimes, DateOnly date, IProgress<string>? progress)
    {
        if (date != DateOnly.FromDateTime(_time.GetLocalNow().DateTime)) return span;

        var timeOf = stopTimes.Where(s => s.Time != null)
            .GroupBy(s => s.Code).ToDictionary(g => g.Key, g => g.Last().Time!.Value);
        var now = _time.GetUtcNow();
        int passed = 0;
        while (passed < span.Count - 1 && timeOf.TryGetValue(span[passed], out var t) && t < now) passed++;
        if (passed == 0) return span;

        progress?.Report($"Skipping {passed} passed stop(s); starting at {span[passed]}.");
        return span.Skip(passed).ToList();
    }

    /// <summary>
    /// Walks the stops, one wagon-map read per sellable segment. From stop i it tries i→i+1, then
    /// i→i+2, … until the train is sold for the pair; if it isn't sold from i at all, i is skipped.
    /// </summary>
    private async Task<List<(string From, string To, string MapJson)>> ReadSegmentsAsync(
        IReadOnlyList<string> span, string date, string train, IProgress<string>? progress, CancellationToken ct)
    {
        var segments = new List<(string From, string To, string MapJson)>();
        int i = 0;
        while (i < span.Count - 1)
        {
            int j = i + 1;
            string? map = null;
            for (; j < span.Count; j++)
            {
                progress?.Report($"Reading {span[i]}→{span[j]} (segment {segments.Count + 1})…");
                var result = await _readSegment(span[i], span[j], date, train, ct).ConfigureAwait(false);
                if (result.Failure(span[i], span[j]) is { } failure) throw new InvalidOperationException(failure);
                if ((map = result.MapJson) != null) break;
                await Task.Delay(HopPause, ct).ConfigureAwait(false); // not sold for this pair: extend, politely
            }
            if (map == null) { i++; continue; }

            segments.Add((span[i], span[j], map));
            i = j;
            if (i < span.Count - 1) await Task.Delay(SegmentPause, ct).ConfigureAwait(false);
        }
        return segments;
    }
}
