using VrSeats.Core.Capture;
using VrSeats.Core.Pricing;
using Xunit;

namespace VrSeats.Core.Tests;

public class PriceCalendarTests
{
    [Fact]
    public void Merge_overwrites_same_date_with_fresher_value()
    {
        var cal = new PriceCalendar("HKI", "OL");
        var d = new DateOnly(2026, 7, 1);
        cal.Merge(new[] { new DayPrice(d, 42.50m) });
        cal.Merge(new[] { new DayPrice(d, 39.00m) }); // refresh wins

        Assert.Equal(39.00m, cal[d]!.LowestPrice);
        Assert.Single(cal.Days);
    }

    [Fact]
    public void Cheapest_ignores_unavailable_days()
    {
        var cal = new PriceCalendar("HKI", "OL");
        cal.Merge(new[]
        {
            new DayPrice(new DateOnly(2026, 7, 1), 50m),
            new DayPrice(new DateOnly(2026, 7, 2), null),   // no offer
            new DayPrice(new DateOnly(2026, 7, 3), 30m),
            new DayPrice(new DateOnly(2026, 7, 4), 0m),     // not a real price
        });

        var cheapest = cal.Cheapest;
        Assert.Equal(new DateOnly(2026, 7, 3), cheapest!.Date);
        Assert.Equal(30m, cheapest.LowestPrice);
    }

    [Fact]
    public void DayPrice_availability()
    {
        Assert.True(new DayPrice(new DateOnly(2026, 7, 1), 10m).Available);
        Assert.False(new DayPrice(new DateOnly(2026, 7, 1), null).Available);
        Assert.False(new DayPrice(new DateOnly(2026, 7, 1), 0m).Available);
    }
}

public class CaptureClassifierTests
{
    [Fact]
    public void Flags_price_endpoints_and_ignores_static()
    {
        Assert.Contains("price", CaptureClassifier.Classify("https://www.vr.fi/api/v7", "{\"priceCalendarV2\":{}}"));
        Assert.Contains("seatmap", CaptureClassifier.Classify("https://x/wagonmap"));
        Assert.Empty(CaptureClassifier.Classify("https://cdn/static/logo.svg"));
    }

    [Fact]
    public void IsInteresting_requires_json_and_a_signal()
    {
        Assert.True(CaptureClassifier.IsInteresting("https://www.vr.fi/api/trpc/journey.searchJourney",
            "application/json", "{}"));
        Assert.False(CaptureClassifier.IsInteresting("https://www.vr.fi/static/x.png",
            "image/png", null)); // not json
        Assert.False(CaptureClassifier.IsInteresting("https://telemetry/x",
            "application/json", "{}")); // json but no signal
    }
}
