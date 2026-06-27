using VrSeats.Core.Vr;
using Xunit;

namespace VrSeats.Core.Tests;

public class ScheduleFilterTests
{
    private static JourneyOption Opt(string dep, string arr, int legs = 1, decimal price = 40m)
    {
        var d = DateTimeOffset.Parse(dep);
        var a = DateTimeOffset.Parse(arr);
        var legList = Enumerable.Range(0, legs)
            .Select(_ => new JourneyLeg("1", "IC", "LONG_DISTANCE", "HKI", "OL", d, a))
            .ToList();
        return new JourneyOption("id", "HKI", "OL", d, a, price, legList);
    }

    [Fact]
    public void DepartAfter_kills_the_3am_train()
    {
        var f = new ScheduleFilter { DepartAfter = new TimeOnly(6, 0) };
        Assert.False(f.Matches(Opt("2026-07-01T03:10:00+03:00", "2026-07-01T10:00:00+03:00")));
        Assert.True(f.Matches(Opt("2026-07-01T07:00:00+03:00", "2026-07-01T14:00:00+03:00")));
    }

    [Fact]
    public void ArriveBy_rejects_too_late_arrivals()
    {
        var f = new ScheduleFilter { ArriveBy = new TimeOnly(23, 0) };
        Assert.False(f.Matches(Opt("2026-07-01T17:00:00+03:00", "2026-07-01T23:45:00+03:00")));
        Assert.True(f.Matches(Opt("2026-07-01T08:00:00+03:00", "2026-07-01T15:00:00+03:00")));
    }

    [Fact]
    public void Overnight_arrival_excluded_unless_plus_one_day_allowed()
    {
        // A night train departing 21:02 and arriving 07:35 the NEXT morning.
        var night = Opt("2026-07-01T21:02:00+03:00", "2026-07-02T07:35:00+03:00");
        // "Arrive by 23:00", same-day only (default): the overnight train is excluded…
        Assert.False(new ScheduleFilter { ArriveBy = new TimeOnly(23, 0), AllowOvernight = false }.Matches(night));
        // …but allowed back in when next-day arrival is permitted (07:35 ≤ 23:00).
        Assert.True(new ScheduleFilter { ArriveBy = new TimeOnly(23, 0), AllowOvernight = true }.Matches(night));
    }

    [Fact]
    public void DirectOnly_rejects_multi_leg()
    {
        var f = new ScheduleFilter { DirectOnly = true };
        Assert.False(f.Matches(Opt("2026-07-01T08:00:00+03:00", "2026-07-01T16:00:00+03:00", legs: 2)));
        Assert.True(f.Matches(Opt("2026-07-01T08:00:00+03:00", "2026-07-01T15:00:00+03:00", legs: 1)));
    }

    [Fact]
    public void MaxDuration_enforced()
    {
        var f = new ScheduleFilter { MaxDuration = TimeSpan.FromHours(7) };
        Assert.False(f.Matches(Opt("2026-07-01T08:00:00+03:00", "2026-07-01T16:30:00+03:00"))); // 8.5h
        Assert.True(f.Matches(Opt("2026-07-01T08:00:00+03:00", "2026-07-01T14:30:00+03:00")));  // 6.5h
    }

    [Fact]
    public void Overnight_can_be_excluded_but_kept_by_default()
    {
        var overnight = Opt("2026-07-01T22:00:00+03:00", "2026-07-02T07:00:00+03:00");
        Assert.True(new ScheduleFilter().Matches(overnight));               // default allows
        Assert.False(new ScheduleFilter { AllowOvernight = false }.Matches(overnight));
    }
}
