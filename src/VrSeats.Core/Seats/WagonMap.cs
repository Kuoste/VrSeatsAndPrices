using System.Text.Json;

namespace VrSeats.Core.Seats;

/// <summary>Stable identity of a physical place across legs of the same train: coach + floor + number.</summary>
public readonly record struct SeatKey(int Coach, int Floor, int Number)
{
    public override string ToString() => $"{Coach}/{Floor}/{Number}";
}

/// <summary>Static attributes of a seat (constant across legs); availability is tracked separately.</summary>
public sealed record SeatInfo(SeatKey Key, string ProductType, string Position, bool IsBlocked);

/// <summary>One seat's availability on one leg, parsed from getWagonMapData.placeList.</summary>
public sealed record SeatStatus(SeatInfo Info, bool Bookable);

/// <summary>Parses a getWagonMapData GraphQL response into per-seat availability.</summary>
public static class WagonMap
{
    private static bool TryGetInt32(JsonElement obj, string propertyName, out int value)
    {
        value = 0;
        if (!obj.TryGetProperty(propertyName, out var p)) return false;
        if (p.ValueKind == JsonValueKind.Number) return p.TryGetInt32(out value);
        if (p.ValueKind == JsonValueKind.String) return int.TryParse(p.GetString(), out value);
        return false;
    }

    private static IEnumerable<(string? Key, JsonElement Coach)> EnumerateCoaches(JsonElement coaches)
    {
        if (coaches.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in coaches.EnumerateObject())
                yield return (prop.Name, prop.Value);
        }
        else if (coaches.ValueKind == JsonValueKind.Array)
        {
            foreach (var coach in coaches.EnumerateArray())
                if (coach.ValueKind == JsonValueKind.Object)
                    yield return (null, coach);
        }
    }

    /// <summary>
    /// Reads coaches[*].placeList[*] → seat statuses. Accepts either the raw GraphQL response
    /// ({ "data": { "wagonMapData": … } }) or the wagonMapData object directly.
    /// </summary>
    public static IReadOnlyList<SeatStatus> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("data", out var d) && d.TryGetProperty("wagonMapData", out var w)) root = w;
        else if (root.TryGetProperty("wagonMapData", out var w2)) root = w2;

        if (root.ValueKind != JsonValueKind.Object)
            return new List<SeatStatus>();

        var result = new List<SeatStatus>();
        if (!root.TryGetProperty("coaches", out var coaches))
            return result;

        foreach (var coachNode in EnumerateCoaches(coaches))
        {
            var coach = coachNode.Coach;
            int coachNumber = TryGetInt32(coach, "number", out var c) ? c
                : coachNode.Key != null && int.TryParse(coachNode.Key, out var cp) ? cp : 0;

            JsonElement places;
            if (!(coach.TryGetProperty("placeList", out places) || coach.TryGetProperty("places", out places))
                || places.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var p in places.EnumerateArray())
            {
                if (p.ValueKind != JsonValueKind.Object) continue;
                if (!TryGetInt32(p, "number", out var number)) continue;
                int floor = TryGetInt32(p, "floor", out var f) ? f : 1;
                bool bookable = p.TryGetProperty("bookable", out var b) && b.ValueKind == JsonValueKind.True;
                bool blocked = p.TryGetProperty("isBlocked", out var ib) && ib.ValueKind == JsonValueKind.True;
                string product = p.TryGetProperty("productType", out var pt) && pt.ValueKind == JsonValueKind.String ? pt.GetString()! : "";
                string position = p.TryGetProperty("position", out var pos) && pos.ValueKind == JsonValueKind.String ? pos.GetString()! : "";

                var info = new SeatInfo(new SeatKey(coachNumber, floor, number), product, position, blocked);
                result.Add(new SeatStatus(info, bookable));
            }
        }
        return result;
    }

    /// <summary>
    /// Reads coaches[*] composition metadata (number, type, floorCount, order) — the keys that
    /// select which floorplan SVG to draw. Constant across legs, so parse once per train.
    /// </summary>
    public static IReadOnlyList<CoachInfo> ParseCoaches(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("data", out var d) && d.TryGetProperty("wagonMapData", out var w)) root = w;
        else if (root.TryGetProperty("wagonMapData", out var w2)) root = w2;

        if (root.ValueKind != JsonValueKind.Object)
            return new List<CoachInfo>();

        var result = new List<CoachInfo>();
        if (!root.TryGetProperty("coaches", out var coaches))
            return result;

        foreach (var coachNode in EnumerateCoaches(coaches))
        {
            var coach = coachNode.Coach;
            int number = TryGetInt32(coach, "number", out var c) ? c
                : coachNode.Key != null && int.TryParse(coachNode.Key, out var cp) ? cp : 0;
            string type = coach.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : "";
            int floors = TryGetInt32(coach, "floorCount", out var f) ? f : 1;
            int order = TryGetInt32(coach, "order", out var or) ? or : number;
            result.Add(new CoachInfo(number, type, floors, order));
        }
        return result;
    }
}
