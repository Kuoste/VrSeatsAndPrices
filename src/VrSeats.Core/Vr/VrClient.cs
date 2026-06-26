using System.Text.Json;

namespace VrSeats.Core.Vr;

/// <summary>
/// Thin client over vr.fi's public-facing tRPC endpoint (the same one the website calls).
/// journey.searchJourney is reachable directly over HTTPS without a WAF token, and returns
/// schedule + cheapest price + legs for a single date. Personal-use tool: keep volume low.
/// </summary>
public sealed class VrClient : IDisposable
{
    public const string BaseUrl = "https://www.vr.fi/api/trpc/";

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    // A stable passenger key is fine; vr.fi only uses it to correlate within a request.
    private static readonly string PassengerKey = Guid.NewGuid().ToString();

    public VrClient(HttpClient? http = null)
    {
        _ownsHttp = http is null;
        _http = http ?? new HttpClient();
        if (_http.DefaultRequestHeaders.UserAgent.Count == 0)
        {
            _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/149.0.0.0 Safari/537.36");
            _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
            _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "fi-FI");
            _http.DefaultRequestHeaders.TryAddWithoutValidation("Referer", "https://www.vr.fi/");
        }
    }

    /// <summary>Search bookable options for one date. Returns empty if vr.fi reports no offers.</summary>
    public async Task<IReadOnlyList<JourneyOption>> SearchJourneyAsync(
        string departureStation, string arrivalStation, DateOnly date,
        JourneyScope scope = JourneyScope.All, string locale = "fi", CancellationToken ct = default)
    {
        var url = BaseUrl + "journey.searchJourney?batch=1&input=" + Uri.EscapeDataString(BuildInput(
            departureStation, arrivalStation, date, scope, locale));

        using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        // Shape: [ { "result": { "data": { "status": "...", "options": [ ... ] } } } ]
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0) return Array.Empty<JourneyOption>();
        if (!root[0].TryGetProperty("result", out var result) ||
            !result.TryGetProperty("data", out var data) ||
            !data.TryGetProperty("options", out var options) ||
            options.ValueKind != JsonValueKind.Array)
            return Array.Empty<JourneyOption>();

        var list = new List<JourneyOption>(options.GetArrayLength());
        foreach (var o in options.EnumerateArray())
            list.Add(ParseOption(o));
        return list;
    }

    private static JourneyOption ParseOption(JsonElement o)
    {
        var legs = new List<JourneyLeg>();
        if (o.TryGetProperty("legs", out var legArr) && legArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var l in legArr.EnumerateArray())
                legs.Add(new JourneyLeg(
                    Str(l, "trainNumber"),
                    Str(l, "trainType"),
                    Str(l, "type"),
                    Str(l, "departureStation"),
                    Str(l, "arrivalStation"),
                    Time(l, "departureTime"),
                    Time(l, "arrivalTime")));
        }

        return new JourneyOption(
            Str(o, "id"),
            Str(o, "departureStation"),
            Str(o, "arrivalStation"),
            Time(o, "departureTime"),
            Time(o, "arrivalTime"),
            Cents(o, "totalPrice"),
            legs);
    }

    private static string BuildInput(string dep, string arr, DateOnly date, JourneyScope scope, string locale)
    {
        // Mirrors the input the website sends. tRPC batches under key "0".
        var inner = new Dictionary<string, object?>
        {
            ["locale"] = locale,
            ["arrivalStation"] = arr,
            ["departureStation"] = dep,
            ["departureTime"] = date.ToString("yyyy-MM-dd"),
            ["passengers"] = new[]
            {
                new Dictionary<string, object?>
                {
                    ["key"] = PassengerKey, ["type"] = "ADULT", ["wheelchair"] = false, ["vehicles"] = Array.Empty<object>()
                }
            },
            ["placeTypes"] = new[] { "SEAT", "CABIN_SEAT", "CABIN_BED" },
            ["filters"] = Array.Empty<object>(),
        };
        if (scope == JourneyScope.OnlyBedCabins) inner["scope"] = "ONLY_BED_CABINS";

        return JsonSerializer.Serialize(new Dictionary<string, object?> { ["0"] = inner }, JsonOpts);
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    private static DateTimeOffset Time(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String &&
        DateTimeOffset.TryParse(v.GetString(), out var dt) ? dt : default;

    /// <summary>vr.fi prices are integer cents; convert to euros, or null if absent.</summary>
    private static decimal? Cents(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() / 100m : null;

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}
