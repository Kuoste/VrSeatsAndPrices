using System.Text.Json;

namespace VrSeats.Core.Seats;

/// <summary>Stable identity of a physical place across legs of the same train: coach + floor + number.</summary>
public readonly record struct SeatKey(int Coach, int Floor, int Number)
{
    public override string ToString() => $"{Coach}/{Floor}/{Number}";
}

/// <summary>Static attributes of a seat (constant across legs); availability is tracked separately.</summary>
public sealed record SeatInfo(SeatKey Key, string ProductType, string Position);

/// <summary>One seat's availability on one leg, parsed from getWagonMapData's placeList.</summary>
public sealed record SeatStatus(SeatInfo Info, bool Bookable);

/// <summary>One leg's wagon map: the train's coaches and every place's availability on that leg.</summary>
public sealed record WagonMapData(IReadOnlyList<CoachInfo> Coaches, IReadOnlyList<SeatStatus> Seats);

/// <summary>
/// Parses the result of the tRPC query wagonMap.getWagonMapData:
/// <c>{ coaches: [ { number, type, floorCount, order, placeList: [ { floor, number, position, bookable, productType } ] } ] }</c>.
/// </summary>
public static class WagonMap
{
    public static WagonMapData Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var coaches = new List<CoachInfo>();
        var seats = new List<SeatStatus>();
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("coaches", out var list) ||
            list.ValueKind != JsonValueKind.Array)
            return new(coaches, seats);

        foreach (var c in list.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.Object))
        {
            int coach = Int(c, "number") ?? 0;
            coaches.Add(new CoachInfo(coach, Str(c, "type"), Int(c, "floorCount") ?? 1, Int(c, "order") ?? coach));

            if (!c.TryGetProperty("placeList", out var places) || places.ValueKind != JsonValueKind.Array) continue;
            foreach (var p in places.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.Object))
            {
                if (Int(p, "number") is not { } number) continue;
                var key = new SeatKey(coach, Int(p, "floor") ?? 1, number);
                bool bookable = p.TryGetProperty("bookable", out var b) && b.ValueKind == JsonValueKind.True;
                seats.Add(new SeatStatus(new SeatInfo(key, Str(p, "productType"), Str(p, "position")), bookable));
            }
        }
        return new(coaches, seats);
    }

    private static int? Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
}
