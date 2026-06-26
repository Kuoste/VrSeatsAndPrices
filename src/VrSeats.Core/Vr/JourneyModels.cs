namespace VrSeats.Core.Vr;

/// <summary>Which kind of places to ask vr.fi about. Night-train cabins use ONLY_BED_CABINS.</summary>
public enum JourneyScope
{
    All,
    OnlyBedCabins,
}

/// <summary>One sub-train of a journey option (a journey can chain commuter + long-distance legs).</summary>
public sealed record JourneyLeg(
    string TrainNumber,
    string TrainType,
    string Type,
    string DepartureStation,
    string ArrivalStation,
    DateTimeOffset DepartureTime,
    DateTimeOffset ArrivalTime);

/// <summary>
/// One bookable departure returned by journey.searchJourney: its schedule, cheapest total
/// price, and legs. Price is normalised to euros (vr.fi quotes integer cents).
/// </summary>
public sealed record JourneyOption(
    string Id,
    string DepartureStation,
    string ArrivalStation,
    DateTimeOffset DepartureTime,
    DateTimeOffset ArrivalTime,
    decimal? TotalPrice,
    IReadOnlyList<JourneyLeg> Legs)
{
    public TimeSpan Duration => ArrivalTime - DepartureTime;
    public bool Available => TotalPrice is > 0;

    /// <summary>True if this is a direct long-distance train (single leg, not a commuter chain).</summary>
    public bool IsDirect => Legs.Count == 1;
}
