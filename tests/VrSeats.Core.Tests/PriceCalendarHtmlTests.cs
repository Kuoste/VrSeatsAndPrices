using VrSeats.Core.Pricing;
using Xunit;

namespace VrSeats.Core.Tests;

public class PriceCalendarHtmlTests
{
    private static PriceCalendar Sample()
    {
        var cal = new PriceCalendar("HKI", "OL");
        cal.Merge(new[]
        {
            new DayPrice(new DateOnly(2026, 7, 1), 50m),
            new DayPrice(new DateOnly(2026, 7, 2), 30m),   // cheapest
            new DayPrice(new DateOnly(2026, 7, 3), null),  // no offer
        });
        return cal;
    }

    [Fact]
    public void Compose_renders_clickable_days_with_prices()
    {
        var html = PriceCalendarHtml.Compose(Sample(), "Test");
        Assert.Contains("data-date='2026-07-01'", html);
        Assert.Contains("data-date='2026-07-02'", html);
        Assert.Contains("€50", html);
        Assert.Contains("€30", html);
    }

    [Fact]
    public void Compose_marks_cheapest_and_unpriced_days()
    {
        var html = PriceCalendarHtml.Compose(Sample(), "Test");
        // Cheapest day carries the 'best' marker; an unpriced day is a non-clickable 'none' cell.
        Assert.Matches("class='day best'[^>]*data-date='2026-07-02'", html);
        Assert.Contains("day none", html);
        // The unpriced day must not be clickable.
        Assert.DoesNotContain("data-date='2026-07-03'", html);
    }

    [Fact]
    public void Compose_handles_empty_calendar()
    {
        var html = PriceCalendarHtml.Compose(new PriceCalendar("HKI", "OL"), "Empty");
        Assert.Contains("No priced days", html);
    }
}
