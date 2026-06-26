using VrSeats.Core.Digitraffic;
using Xunit;

namespace VrSeats.Core.Tests;

public class StationsTests
{
    [Fact]
    public void CoarsenToMajor_keeps_endpoints_and_major_stops()
    {
        // AAA/BBB are minor endpoints (kept anyway); ZZZ is a minor middle stop (dropped).
        var stops = new[] { "AAA", "HKI", "ZZZ", "TPE", "BBB" };
        var kept = Stations.CoarsenToMajor(stops);
        Assert.Equal(new[] { "AAA", "HKI", "TPE", "BBB" }, kept);
    }

    [Fact]
    public void CoarsenToMajor_leaves_short_lists_untouched()
    {
        var stops = new[] { "AAA", "ZZZ" };
        Assert.Equal(stops, Stations.CoarsenToMajor(stops));
    }
}
