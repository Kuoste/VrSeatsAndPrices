using VrSeats.Core.Seats;
using Xunit;

namespace VrSeats.Core.Tests;

public class WagonMapTests
{
    private const string Sample = """
    { "data": { "wagonMapData": { "coaches": {
      "1": { "number": 1, "placeList": [
        { "floor": 2, "number": 66, "position": "AISLE",  "bookable": true,  "isBlocked": false, "productType": "ECO_CLASS_SEAT" },
        { "floor": 2, "number": 65, "position": "WINDOW", "bookable": false, "isBlocked": false, "productType": "ECO_CLASS_SEAT" }
      ] },
      "2": { "number": 2, "placeList": [
        { "floor": 1, "number": 10, "position": "WINDOW", "bookable": true,  "isBlocked": false, "productType": "EXTRA_CLASS_SEAT" }
      ] }
    } } } }
    """;

    [Fact]
    public void Parses_places_with_coach_floor_number_and_bookable()
    {
        var seats = WagonMap.Parse(Sample);
        Assert.Equal(3, seats.Count);

        var taken = seats.Single(s => s.Info.Key == new SeatKey(1, 2, 65));
        Assert.False(taken.Bookable);
        Assert.Equal("ECO_CLASS_SEAT", taken.Info.ProductType);
        Assert.Equal("WINDOW", taken.Info.Position);

        var free = seats.Single(s => s.Info.Key == new SeatKey(2, 1, 10));
        Assert.True(free.Bookable);
        Assert.Equal("EXTRA_CLASS_SEAT", free.Info.ProductType);
    }

        [Fact]
        public void Parses_places_when_coaches_is_array_and_numbers_are_strings()
        {
                const string arraySample = """
                { "data": { "wagonMapData": { "coaches": [
                    { "number": "3", "placeList": [
                        { "floor": "2", "number": "45", "position": "WINDOW", "bookable": false, "isBlocked": false, "productType": "ECO_CLASS_SEAT" }
                    ] }
                ] } } }
                """;

                var seats = WagonMap.Parse(arraySample);
                var s = Assert.Single(seats);
                Assert.Equal(new SeatKey(3, 2, 45), s.Info.Key);
                Assert.False(s.Bookable);
        }

    private const string CoachSample = """
    { "data": { "wagonMapData": { "coaches": {
      "1": { "number": 1, "type": "EDO", "floorCount": 2, "order": 5, "placeList": [] },
      "7": { "number": 7, "type": "MC2", "floorCount": 1, "order": 1, "placeList": [] }
    } } } }
    """;

    [Fact]
    public void ParseCoaches_reads_type_floorcount_and_order()
    {
        var coaches = WagonMap.ParseCoaches(CoachSample);
        Assert.Equal(2, coaches.Count);

        var edo = coaches.Single(c => c.Number == 1);
        Assert.Equal("EDO", edo.Type);
        Assert.Equal(2, edo.FloorCount);
        Assert.Equal(5, edo.Order);

        var mc2 = coaches.Single(c => c.Number == 7);
        Assert.Equal("MC2", mc2.Type);
        Assert.Equal(1, mc2.FloorCount);
    }

    [Fact]
    public void ParseCoaches_reads_array_shape_and_string_numbers()
    {
        const string arrayCoachSample = """
        { "data": { "wagonMapData": { "coaches": [
          { "number": "1", "type": "EDO", "floorCount": "2", "order": "5", "placeList": [] },
          { "number": 7, "type": "MC2", "floorCount": 1, "order": 1, "placeList": [] }
        ] } } }
        """;

        var coaches = WagonMap.ParseCoaches(arrayCoachSample);
        Assert.Equal(2, coaches.Count);
        Assert.Contains(coaches, c => c.Number == 1 && c.Type == "EDO" && c.FloorCount == 2 && c.Order == 5);
        Assert.Contains(coaches, c => c.Number == 7 && c.Type == "MC2" && c.FloorCount == 1 && c.Order == 1);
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
        var info = new SeatInfo(A, "ECO_CLASS_SEAT", "WINDOW", false);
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
