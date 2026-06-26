using System.Numerics;
using System.Text;

namespace VrSeats.Core.Seats;

/// <summary>
/// Per-seat occupancy across a train's consecutive segments, stored as a bitmask per seat
/// (bit i set = seat is taken on segment i). Built by querying the wagon map for each adjacent
/// leg S0→S1, S1→S2, … : a reservation spanning Si→Sj shows as "taken" on every sub-segment
/// in between, so the adjacent-leg queries reconstruct each seat's full timeline.
///
/// Supports up to 64 segments (a VR route never approaches this).
/// </summary>
public sealed class OccupancyMatrix
{
    private readonly Dictionary<SeatKey, SeatInfo> _seats = new();
    private readonly Dictionary<SeatKey, ulong> _masks = new();
    private readonly Dictionary<int, CoachInfo> _coaches = new();

    /// <summary>Ordered stop codes S0..Sn. There are Stops.Count-1 segments.</summary>
    public IReadOnlyList<string> Stops { get; }
    public int SegmentCount => Math.Max(0, Stops.Count - 1);

    public OccupancyMatrix(IReadOnlyList<string> stops)
    {
        if (stops.Count > 65) throw new ArgumentException("Too many stops for a 64-bit segment mask.");
        Stops = stops;
    }

    public IReadOnlyDictionary<SeatKey, SeatInfo> Seats => _seats;

    /// <summary>Coach composition (number → type/floorCount/order); selects the floorplan to draw.</summary>
    public IReadOnlyDictionary<int, CoachInfo> Coaches => _coaches;

    /// <summary>Record the train's coach composition (constant across legs; call once).</summary>
    public void SetCoaches(IEnumerable<CoachInfo> coaches)
    {
        foreach (var c in coaches) _coaches[c.Number] = c;
    }

    /// <summary>This seat's per-segment occupancy as a bool array (index i = segment i is taken).</summary>
    public bool[] SegmentsFor(SeatKey key)
    {
        ulong mask = MaskFor(key);
        var bits = new bool[SegmentCount];
        for (int i = 0; i < SegmentCount; i++) bits[i] = (mask & (1UL << i)) != 0;
        return bits;
    }

    /// <summary>Fold one leg's wagon-map readout into the matrix. taken = !bookable.</summary>
    public void ApplySegment(int segmentIndex, IEnumerable<SeatStatus> statuses)
    {
        if (segmentIndex < 0 || segmentIndex >= SegmentCount)
            throw new ArgumentOutOfRangeException(nameof(segmentIndex));
        ulong bit = 1UL << segmentIndex;
        foreach (var s in statuses)
        {
            _seats[s.Info.Key] = s.Info; // last write wins; static attrs are stable
            ref ulong mask = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(_masks, s.Info.Key, out _);
            if (!s.Bookable) mask |= bit; else mask &= ~bit;
        }
    }

    public ulong MaskFor(SeatKey key) => _masks.TryGetValue(key, out var m) ? m : 0;

    /// <summary>Bitmask covering segments [fromStopIndex, toStopIndex) of a desired sub-trip.</summary>
    public ulong TripMask(int fromStopIndex, int toStopIndex)
    {
        if (fromStopIndex < 0 || toStopIndex > SegmentCount || fromStopIndex >= toStopIndex)
            throw new ArgumentException("Invalid stop range.");
        ulong all = toStopIndex == 64 ? ulong.MaxValue : (1UL << toStopIndex) - 1;
        ulong below = (1UL << fromStopIndex) - 1;
        return all & ~below;
    }

    /// <summary>True if the seat is free across every segment of the sub-trip [from, to).</summary>
    public bool IsFreeForTrip(SeatKey key, int fromStopIndex, int toStopIndex) =>
        (MaskFor(key) & TripMask(fromStopIndex, toStopIndex)) == 0;

    /// <summary>Seats free for the whole sub-trip, optionally filtered by product type.</summary>
    public IEnumerable<SeatInfo> FreeSeats(int fromStopIndex, int toStopIndex, string? productType = null)
    {
        var trip = TripMask(fromStopIndex, toStopIndex);
        foreach (var (key, info) in _seats)
        {
            if (productType != null && info.ProductType != productType) continue;
            if ((MaskFor(key) & trip) == 0) yield return info;
        }
    }

    /// <summary>How many of the sub-trip's segments this seat is taken on (for ranking near-misses).</summary>
    public int Conflicts(SeatKey key, int fromStopIndex, int toStopIndex) =>
        BitOperations.PopCount(MaskFor(key) & TripMask(fromStopIndex, toStopIndex));

    /// <summary>ASCII occupancy chart: one row per seat, one column per segment ('#'=taken, '·'=free).</summary>
    public string ToAsciiChart(int maxRows = 0)
    {
        var sb = new StringBuilder();
        sb.Append("seat".PadRight(12));
        for (int i = 0; i < SegmentCount; i++) sb.Append((i % 10).ToString());
        sb.AppendLine("  product");
        int rows = 0;
        foreach (var (key, info) in _seats.OrderBy(k => k.Key.Coach).ThenBy(k => k.Key.Number))
        {
            if (maxRows > 0 && rows++ >= maxRows) { sb.AppendLine($"… (+{_seats.Count - maxRows} more)"); break; }
            var mask = MaskFor(key);
            sb.Append(key.ToString().PadRight(12));
            for (int i = 0; i < SegmentCount; i++) sb.Append((mask & (1UL << i)) != 0 ? '#' : '·');
            sb.Append("  ").AppendLine(info.ProductType);
        }
        return sb.ToString();
    }
}
