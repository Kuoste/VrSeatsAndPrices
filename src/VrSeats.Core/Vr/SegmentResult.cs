using System.Text.Json;

namespace VrSeats.Core.Vr;

/// <summary>
/// What one run of <see cref="SeatFlow.BuildSegmentScript"/> reported: whether the train is sold
/// for the pair, the HTTP statuses of its two calls, and the wagon map JSON when it came back.
/// </summary>
public sealed record SegmentResult(
    bool Matched,
    string? Train,
    int SearchStatus,
    int WagonStatus,
    string? MapJson,
    string? SearchError = null,
    string? WagonError = null,
    string? ScriptError = null)
{
    /// <summary>Parses the JSON object the script returns.</summary>
    public static SegmentResult Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        return new SegmentResult(
            Matched: r.TryGetProperty("matched", out var m) && m.ValueKind == JsonValueKind.True,
            Train: Str(r, "train"),
            SearchStatus: Int(r, "sjStatus"),
            WagonStatus: Int(r, "wagonStatus"),
            MapJson: r.TryGetProperty("map", out var map) && map.ValueKind == JsonValueKind.Object ? map.GetRawText() : null,
            SearchError: Str(r, "sjError"),
            WagonError: Str(r, "wagonError"),
            ScriptError: Str(r, "error"));
    }

    /// <summary>A 401/403 means a stale session or WAF token: worth one page refresh and a retry.</summary>
    public bool NeedsFreshSession => SearchStatus is 401 or 403 || WagonStatus is 401 or 403;

    /// <summary>
    /// Why the segment failed, as a message for the user; null if it worked, or if the train
    /// simply isn't sold for this pair (not matched, search OK).
    /// </summary>
    public string? Failure(string from, string to)
    {
        if (ScriptError != null)
            return $"Seat map {from}→{to}: the page script failed ({ScriptError}).";
        if (SearchStatus != 200)
            return $"Seat map {from}→{to}: journey search answered HTTP {SearchStatus}. {SearchError}".TrimEnd();
        if (Matched && MapJson == null)
            return $"Seat map {from}→{to}: vr.fi returned no wagon map for train {Train} (HTTP {WagonStatus}). {WagonError}".TrimEnd();
        return null;
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null
            ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString())
            : null;

    private static int Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;
}
