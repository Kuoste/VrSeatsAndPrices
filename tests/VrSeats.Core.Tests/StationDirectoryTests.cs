using VrSeats.Core.Digitraffic;
using Xunit;

namespace VrSeats.Core.Tests;

public class StationDirectoryTests
{
    private const string Json = """
    [
      { "stationName": "Kajaani",        "stationShortCode": "KAJ", "passengerTraffic": true,  "countryCode": "FI" },
      { "stationName": "Helsinki asema", "stationShortCode": "HKI", "passengerTraffic": true,  "countryCode": "FI" },
      { "stationName": "Freight Yard",   "stationShortCode": "FRY", "passengerTraffic": false, "countryCode": "FI" },
      { "stationName": "Stockholm",      "stationShortCode": "STO", "passengerTraffic": true,  "countryCode": "SE" }
    ]
    """;

    [Fact]
    public void FromJson_keeps_only_finnish_passenger_stations()
    {
        var dir = StationDirectory.FromJson(Json);
        Assert.Equal(2, dir.Stations.Count); // FRY (freight) and STO (Sweden) excluded
        Assert.Contains(dir.Stations, s => s.ShortCode == "KAJ");
        Assert.Contains(dir.Stations, s => s.ShortCode == "HKI");
    }

    [Fact]
    public void Strips_asema_suffix_from_names()
    {
        var dir = StationDirectory.FromJson(Json);
        Assert.Equal("Helsinki", dir.NameFor("HKI"));
        Assert.Equal("Kajaani", dir.NameFor("KAJ"));
    }

    [Theory]
    [InlineData("kajaani", "KAJ")]      // by name, case-insensitive
    [InlineData("Helsinki", "HKI")]     // asema-stripped name
    [InlineData("Kajaani (KAJ)", "KAJ")] // display form
    [InlineData("KAJ", "KAJ")]          // raw code
    [InlineData("Kaj", "KAJ")]          // prefix fallback
    public void ResolveCode_maps_text_to_short_code(string input, string expected)
    {
        var dir = StationDirectory.FromJson(Json);
        Assert.Equal(expected, dir.ResolveCode(input));
    }

    [Fact]
    public void ResolveCode_returns_null_for_unknown()
    {
        var dir = StationDirectory.FromJson(Json);
        Assert.Null(dir.ResolveCode("Nowhere"));
        Assert.Null(dir.ResolveCode(""));
    }
}
