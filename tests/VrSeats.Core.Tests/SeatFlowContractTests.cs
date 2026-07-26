using VrSeats.Core.Vr;

namespace VrSeats.Core.Tests;

public sealed class SeatFlowContractTests
{
    [Fact]
    public void BuildScript_includes_marker_and_v7_flow_contract()
    {
        var script = SeatFlow.BuildScript("HKI", "TPE", "2026-07-27");

        Assert.Contains("__vrseats: true", script);
        Assert.Contains("getSalesSession", script);
        Assert.Contains(SeatFlow.GetSalesSessionHash, script);
        Assert.Contains("groupJourneys", script);
        Assert.Contains("passengerJourneys", script);
        Assert.Contains("getWagonMapData", script);
        Assert.Contains(SeatFlow.GetWagonMapDataHash, script);
        Assert.Contains("releaseSale", script);
        Assert.Contains(SeatFlow.ReleaseSaleHash, script);
    }

    [Fact]
    public void BuildSegmentScript_guards_against_null_wagon_map()
    {
        var script = SeatFlow.BuildSegmentScript("HKI", "TPE", "2026-07-27", "35");

        Assert.Contains("const map = wm && wm.json && wm.json.data && wm.json.data.wagonMapData;", script);
        Assert.Contains("if (map && typeof map === \"object\") out.map = map;", script);
    }
}
