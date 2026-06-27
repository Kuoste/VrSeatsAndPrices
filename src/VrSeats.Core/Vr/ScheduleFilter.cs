namespace VrSeats.Core.Vr;

/// <summary>
/// Time-of-day and shape constraints on journey options, so "cheapest" only considers trains
/// you'd actually take — e.g. nothing departing at 3 AM, nothing arriving too late, direct only.
///
/// Departure/arrival bounds are compared as local time-of-day (wall clock at the station's
/// offset). For overnight trains the arrival falls on the next day; <see cref="AllowOvernight"/>
/// controls whether those are kept at all, and <see cref="ArriveBy"/> still applies to the
/// morning arrival time.
/// </summary>
public sealed record ScheduleFilter
{
    /// <summary>Earliest acceptable departure time of day (inclusive). e.g. 06:00 kills the 3 AM train.</summary>
    public TimeOnly? DepartAfter { get; init; }

    /// <summary>Latest acceptable departure time of day (inclusive).</summary>
    public TimeOnly? DepartBefore { get; init; }

    /// <summary>Earliest acceptable arrival time of day (inclusive).</summary>
    public TimeOnly? ArriveAfter { get; init; }

    /// <summary>Latest acceptable arrival time of day (inclusive). e.g. 23:00 = don't arrive after 11 PM.
    /// Compared as wall-clock time; whether a next-day (overnight) arrival counts is governed by
    /// <see cref="AllowOvernight"/>.</summary>
    public TimeOnly? ArriveBy { get; init; }

    /// <summary>Maximum total travel time.</summary>
    public TimeSpan? MaxDuration { get; init; }

    /// <summary>Only single-train journeys (no commuter-leg chaining / changes).</summary>
    public bool DirectOnly { get; init; }

    /// <summary>Keep journeys whose arrival is on a later calendar day than departure.</summary>
    public bool AllowOvernight { get; init; } = true;

    public bool Matches(JourneyOption o)
    {
        var dep = TimeOnly.FromDateTime(o.DepartureTime.DateTime);
        var arr = TimeOnly.FromDateTime(o.ArrivalTime.DateTime);
        bool overnight = o.ArrivalTime.Date > o.DepartureTime.Date;

        if (DepartAfter is { } da && dep < da) return false;
        if (DepartBefore is { } db && dep > db) return false;
        if (ArriveAfter is { } aa && arr < aa) return false;
        if (ArriveBy is { } ab && arr > ab) return false;
        if (MaxDuration is { } md && o.Duration > md) return false;
        if (DirectOnly && !o.IsDirect) return false;
        // Overnight (next-day) arrivals are dropped unless explicitly allowed — this is what makes
        // "arrive by 23:00" exclude a night train that gets in at 07:35 the next morning.
        if (overnight && !AllowOvernight) return false;

        return true;
    }

    /// <summary>Convenience: usable directly as the PriceCalendarService filter delegate.</summary>
    public Func<JourneyOption, bool> AsPredicate() => Matches;
}
