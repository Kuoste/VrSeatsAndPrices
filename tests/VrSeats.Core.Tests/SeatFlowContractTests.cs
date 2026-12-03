using VrSeats.Core.Vr;

namespace VrSeats.Core.Tests;

public sealed class SeatFlowContractTests
{
    [Fact]
    public void Wrap_posts_result_with_marker_and_request_id()
    {
        var script = SeatFlow.Wrap("async () => ({ ok: 1 })", "abc123");

        Assert.Contains("await (async () => ({ ok: 1 }))()", script);
        Assert.Contains("out.__vrseats = true;", script);
        Assert.Contains("out.rid = \"abc123\";", script);
        Assert.Contains("window.chrome.webview.postMessage(JSON.stringify(out))", script);
    }

    [Fact]
    public void BuildSegmentScript_reads_wagon_map_over_trpc_with_leg_input()
    {
        var script = SeatFlow.BuildSegmentScript("HKI", "TPE", "2026-12-24", "35");

        Assert.Contains("/api/trpc/journey.searchJourney?batch=1&input=", script);
        Assert.Contains("/api/trpc/wagonMap.getWagonMapData?batch=1&input=", script);
        foreach (var field in new[] { "departureStation", "arrivalStation", "departureTime", "trainNumber", "trainType", "travelPartyIncludesWheelchair" })
            Assert.Contains(field + ":", script);
        Assert.Contains("x-aws-waf-token", script);
    }

    [Fact]
    public void BuildSegmentScript_never_creates_or_touches_a_sale()
    {
        var script = SeatFlow.BuildSegmentScript("HKI", "TPE", "2026-12-24", null);

        Assert.DoesNotContain("createNewSalesSession", script);
        Assert.DoesNotContain("releaseSale", script);
        Assert.DoesNotContain("createSeatChangeOffers", script);
        Assert.DoesNotContain("/api/v7", script);
        Assert.DoesNotContain("method: \"POST\"", script);
    }

    [Fact]
    public void Scripts_escape_inserted_values()
    {
        var segment = SeatFlow.BuildSegmentScript("HK\"I", "TPE", "2026-12-24", null);
        Assert.Contains("\"HK\\u0022I\"", segment);
        Assert.Contains("train: null", segment);

        var fetch = SeatFlow.BuildFetchScript("/api/trpc/x?input=%7B%22a%22%7D");
        Assert.Contains("fetch(\"/api/trpc/x?input=%7B%22a%22%7D\"", fetch);
    }
}
