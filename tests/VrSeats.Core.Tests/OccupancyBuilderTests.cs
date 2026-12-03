using System.Text.Json;
using VrSeats.Core.Seats;
using VrSeats.Core.Vr;

namespace VrSeats.Core.Tests;

public sealed class OccupancyBuilderTests
{
    private static readonly DateOnly Future = new(2026, 12, 15);
    private static readonly FixedTime Dec3 = new(new DateTimeOffset(2026, 12, 3, 10, 30, 0, TimeSpan.Zero));

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private static DateTimeOffset At(int day, int hour, int minute = 0) => new(2026, 12, day, hour, minute, 0, TimeSpan.Zero);

    private static OccupancyBuilder.StopTimesSource Stops(params (string Code, DateTimeOffset? Time)[] stops) =>
        (_, _, _) => Task.FromResult<IReadOnlyList<(string, DateTimeOffset?)>>(stops);

    /// <summary>A one-coach wagon map in the tRPC shape; each seat is (number, free).</summary>
    private static string Map(params (int Number, bool Free)[] seats) => JsonSerializer.Serialize(new
    {
        coaches = new[]
        {
            new
            {
                number = 1, type = "EDO", floorCount = 1, order = 0,
                placeList = seats.Select(s => new { floor = 1, number = s.Number, bookable = s.Free, position = "WINDOW", productType = "ECO_CLASS_SEAT" }),
            },
        },
    });

    private static SegmentResult Sold(string map) => new(true, "29", 200, 200, map);
    private static readonly SegmentResult NotSold = new(false, "29", 200, 0, null);

    /// <summary>A reader answering from a table keyed "FROM-TO", recording the pairs asked for.</summary>
    private static OccupancyBuilder.SegmentReader Reader(List<string> asked, Dictionary<string, SegmentResult> answers) =>
        (from, to, _, _, _) =>
        {
            asked.Add($"{from}-{to}");
            return Task.FromResult(answers[$"{from}-{to}"]);
        };

    private static VrClient NoSearch() => new((_, _) => throw new InvalidOperationException("no search expected"));

    private static OccupancyBuilder Builder(OccupancyBuilder.StopTimesSource stops, OccupancyBuilder.SegmentReader reader, VrClient? vr = null) =>
        new(vr ?? NoSearch(), stops, reader, Dec3) { HopPause = TimeSpan.Zero, SegmentPause = TimeSpan.Zero };

    [Fact]
    public async Task Reads_one_segment_per_major_stop_pair_and_folds_the_seats()
    {
        var asked = new List<string>();
        var builder = Builder(
            Stops(("HKI", At(15, 8)), ("TKL", At(15, 8, 15)), ("TPE", At(15, 9, 40)), ("SK", At(15, 11))),
            Reader(asked, new()
            {
                ["HKI-TPE"] = Sold(Map((1, false), (2, true))),
                ["TPE-SK"] = Sold(Map((1, true), (2, false))),
            }));

        var (train, m) = await builder.BuildAsync("HKI", "SK", Future, "29");

        Assert.Equal("29", train);
        Assert.Equal(["HKI-TPE", "TPE-SK"], asked);            // TKL is not a major stop
        Assert.Equal(["HKI", "TPE", "SK"], m.Stops);
        Assert.Equal([true, false], m.SegmentsFor(new SeatKey(1, 1, 1)));
        Assert.Equal([false, true], m.SegmentsFor(new SeatKey(1, 1, 2)));
        Assert.Equal("EDO", m.Coaches[1].Type);
    }

    [Fact]
    public async Task Merges_a_pair_the_train_isnt_sold_for_into_the_next_segment()
    {
        var asked = new List<string>();
        var builder = Builder(
            Stops(("HKI", At(15, 8)), ("PSL", At(15, 8, 5)), ("TPE", At(15, 9, 40))),
            Reader(asked, new()
            {
                ["HKI-PSL"] = NotSold,
                ["HKI-TPE"] = Sold(Map((1, true))),
            }));

        var (_, m) = await builder.BuildAsync("HKI", "TPE", Future, "29", majorStopsOnly: false);

        Assert.Equal(["HKI-PSL", "HKI-TPE"], asked);
        Assert.Equal(["HKI", "TPE"], m.Stops);
    }

    [Fact]
    public async Task Stops_at_the_first_failed_segment()
    {
        var asked = new List<string>();
        var builder = Builder(
            Stops(("HKI", At(15, 8)), ("TPE", At(15, 9, 40)), ("SK", At(15, 11))),
            Reader(asked, new()
            {
                ["HKI-TPE"] = new SegmentResult(false, "29", 403, 0, null, SearchError: "Request blocked"),
            }));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => builder.BuildAsync("HKI", "SK", Future, "29"));

        Assert.Contains("HTTP 403", ex.Message);
        Assert.Equal(["HKI-TPE"], asked); // no fan-out over the remaining pairs
    }

    [Fact]
    public async Task Riding_today_starts_at_the_next_stop_ahead()
    {
        var asked = new List<string>();
        var builder = Builder(
            Stops(("HKI", At(3, 10)), ("TPE", At(3, 11, 40)), ("SK", At(3, 13))), // now is 10:30
            Reader(asked, new() { ["TPE-SK"] = Sold(Map((1, true))) }));

        var (_, m) = await builder.BuildAsync("HKI", "SK", new DateOnly(2026, 12, 3), "29");

        Assert.Equal(["TPE-SK"], asked);
        Assert.Equal(["TPE", "SK"], m.Stops);
    }

    [Fact]
    public async Task Refuses_a_trip_the_train_doesnt_run()
    {
        var builder = Builder(Stops(("HKI", At(15, 8)), ("TPE", At(15, 9, 40))), Reader([], new()));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => builder.BuildAsync("HKI", "OL", Future, "29"));

        Assert.Contains("doesn't run", ex.Message);
    }

    private static object Option(string time, int price, params string[] trains) => new
    {
        id = time, departureStation = "HKI", arrivalStation = "TPE",
        departureTime = $"2026-12-15T{time}:00.000+02:00", arrivalTime = $"2026-12-15T{time}:00.000+02:00",
        totalPrice = price,
        legs = trains.Select(t => new { trainNumber = t, trainType = "IC", departureStation = "HKI", arrivalStation = "TPE" }),
    };

    private static VrClient Search(params object[] options) => new((_, _) => Task.FromResult(JsonSerializer.Serialize(
        new[] { new { result = new { data = new { status = "success", options } } } })));

    [Fact]
    public async Task Without_a_train_picks_the_first_direct_departure_that_isnt_sold_out()
    {
        string? stopsFor = null;
        var builder = Builder(
            (_, train, _) => { stopsFor = train; return Task.FromResult<IReadOnlyList<(string, DateTimeOffset?)>>([("HKI", null), ("TPE", null)]); },
            Reader([], new() { ["HKI-TPE"] = Sold(Map((1, true))) }),
            Search(
                Option("07:00", 1900, "21"),
                Option("05:00", 1500, "9705", "35"), // a change: not direct
                Option("05:30", 0, "33"),            // sold out
                Option("06:00", 2100, "35")));

        var (train, _) = await builder.BuildAsync("HKI", "TPE", Future);

        Assert.Equal("35", train);
        Assert.Equal("35", stopsFor);
    }

    [Fact]
    public async Task Says_so_when_every_direct_train_is_sold_out()
    {
        var builder = Builder(Stops(), Reader([], new()), Search(Option("06:00", 0, "35"), Option("07:00", 0, "21")));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => builder.BuildAsync("HKI", "TPE", Future));

        Assert.Contains("sold out", ex.Message);
    }
}

public sealed class SegmentResultTests
{
    [Fact]
    public void Parse_reads_what_the_segment_script_returns()
    {
        var r = SegmentResult.Parse("""{"from":"HKI","to":"TPE","train":"35","matched":true,"sjStatus":200,"wagonStatus":200,"map":{"coaches":[]}}""");

        Assert.True(r.Matched);
        Assert.Equal("35", r.Train);
        Assert.Equal(200, r.SearchStatus);
        Assert.Equal("""{"coaches":[]}""", r.MapJson);
        Assert.Null(r.Failure("HKI", "TPE"));
        Assert.False(r.NeedsFreshSession);
    }

    [Fact]
    public void A_pair_the_train_isnt_sold_for_is_not_a_failure()
    {
        var r = SegmentResult.Parse("""{"train":"35","matched":false,"sjStatus":200}""");
        Assert.Null(r.Failure("HKI", "PSL"));
    }

    [Theory]
    [InlineData("""{"error":"timeout"}""", "page script failed (timeout)")]
    [InlineData("""{"matched":false,"sjStatus":500,"sjError":"boom"}""", "journey search answered HTTP 500. boom")]
    [InlineData("""{"train":"35","matched":true,"sjStatus":200,"wagonStatus":400,"wagonError":"bad"}""", "no wagon map for train 35 (HTTP 400). bad")]
    public void Failure_explains_what_went_wrong(string json, string expected)
    {
        Assert.Contains(expected, SegmentResult.Parse(json).Failure("HKI", "TPE"));
    }

    [Theory]
    [InlineData("""{"sjStatus":401}""", true)]
    [InlineData("""{"sjStatus":200,"wagonStatus":403}""", true)]
    [InlineData("""{"sjStatus":500}""", false)]
    public void Asks_for_a_fresh_session_on_401_or_403(string json, bool expected)
    {
        Assert.Equal(expected, SegmentResult.Parse(json).NeedsFreshSession);
    }
}
