using VrSeats.Core.Seats;
using Xunit;

namespace VrSeats.Core.Tests;

public class WagonMapTests
{
    // result.data of wagonMap.getWagonMapData: { coaches: [...], commercialTrains: [...] }
    private const string Sample = """
{"coaches":[{"number":3,"placeType":"SEAT","order":1,"bookable":true,"type":"EDO","floorCount":2,
  "services":[],"servicesUp":[],"servicesDown":[],
  "placeList":[
    {"floor":1,"logicalSection":1,"number":11,"position":"WINDOW","type":"SEAT","bookable":true,"services":[],"productType":"ECO_CLASS_SEAT"},
    {"floor":2,"logicalSection":2,"number":75,"position":"AISLE","type":"SEAT","bookable":false,"services":[]}]},
  {"number":7,"order":0,"type":"MC2","floorCount":1,"placeList":[]}],
 "commercialTrains":[{"trainNumber":"21","start":1,"end":3}]}
""";

    [Fact]
    public void Parses_places_with_coach_floor_number_and_bookable()
    {
        var seats = WagonMap.Parse(Sample).Seats;

        Assert.Equal(2, seats.Count);
        var free = seats.Single(s => s.Info.Key == new SeatKey(3, 1, 11));
        Assert.True(free.Bookable);
        Assert.Equal("WINDOW", free.Info.Position);
        Assert.Equal("ECO_CLASS_SEAT", free.Info.ProductType);
        Assert.False(seats.Single(s => s.Info.Key == new SeatKey(3, 2, 75)).Bookable);
    }

    [Fact]
    public void Parses_coach_type_floor_count_and_order()
    {
        var coaches = WagonMap.Parse(Sample).Coaches;

        Assert.Equal([new CoachInfo(3, "EDO", 2, 1), new CoachInfo(7, "MC2", 1, 0)], coaches);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"coaches":{}}""")]
    public void Returns_nothing_for_other_shapes(string json)
    {
        var map = WagonMap.Parse(json);
        Assert.Empty(map.Coaches);
        Assert.Empty(map.Seats);
    }
}

public class OccupancyMatrixTests
{
    // 4 stops -> 3 segments: HKI(0) TPE(1) JY(2) OUL(3)
    private static readonly string[] Stops = { "HKI", "TPE", "JY", "OL" };
    private static readonly SeatKey A = new(1, 1, 1);

    private static OccupancyMatrix Build()
    {
        var m = new OccupancyMatrix(Stops);
        var info = new SeatInfo(A, "ECO_CLASS_SEAT", "WINDOW");
        // Seat A: taken on segment HKI->TPE only (someone rides the first leg).
        m.ApplySegment(0, new[] { new SeatStatus(info, Bookable: false) });
        m.ApplySegment(1, new[] { new SeatStatus(info, Bookable: true) });
        m.ApplySegment(2, new[] { new SeatStatus(info, Bookable: true) });
        return m;
    }

    [Fact]
    public void Reconstructs_segment_timeline_as_bitmask()
    {
        var m = Build();
        Assert.Equal(0b001UL, m.MaskFor(A)); // only segment 0 set
        Assert.Equal(3, m.SegmentCount);
    }

    [Fact]
    public void IsFreeForTrip_respects_subtrip_range()
    {
        var m = Build();
        Assert.False(m.IsFreeForTrip(A, 0, 1)); // HKI->TPE: taken
        Assert.True(m.IsFreeForTrip(A, 1, 3));  // TPE->OL: free
        Assert.False(m.IsFreeForTrip(A, 0, 3)); // whole trip: blocked by first leg
    }

    [Fact]
    public void TripMask_covers_half_open_segment_range()
    {
        var m = Build();
        Assert.Equal(0b011UL, m.TripMask(0, 2)); // segments 0,1
        Assert.Equal(0b110UL, m.TripMask(1, 3)); // segments 1,2
    }

    [Fact]
    public void Conflicts_counts_taken_segments_in_range()
    {
        var m = Build();
        Assert.Equal(1, m.Conflicts(A, 0, 3));
        Assert.Equal(0, m.Conflicts(A, 1, 3));
    }

    [Fact]
    public void FreeSeats_filters_by_product_and_range()
    {
        var m = Build();
        Assert.Empty(m.FreeSeats(0, 1));                       // A taken on seg 0
        Assert.Contains(m.FreeSeats(1, 3), s => s.Key == A);   // free later
        Assert.Empty(m.FreeSeats(1, 3, "EXTRA_CLASS_SEAT"));   // wrong product
    }

    [Fact]
    public void SegmentsFor_expands_mask_to_bool_array()
    {
        var m = Build();
        Assert.Equal(new[] { true, false, false }, m.SegmentsFor(A)); // taken only on seg 0
    }

    [Fact]
    public void SetCoaches_records_composition_by_number()
    {
        var m = Build();
        m.SetCoaches(new[] { new CoachInfo(1, "EDO", 2, 5), new CoachInfo(7, "MC2", 1, 1) });
        Assert.Equal(2, m.Coaches.Count);
        Assert.Equal("EDO", m.Coaches[1].Type);
        Assert.Equal(1, m.Coaches[7].FloorCount);
    }
}
