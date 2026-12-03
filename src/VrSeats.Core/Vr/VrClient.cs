using System.Net;
using System.Text.Json;

namespace VrSeats.Core.Vr;

/// <summary>
/// Thin client over vr.fi's tRPC endpoint (the same one the website calls). journey.searchJourney
/// returns schedule + cheapest price + legs for a single date. Personal-use tool: keep volume low.
///
/// Since late 2026 vr.fi's firewall (AWS WAF) rejects searchJourney unless the request carries the
/// WAF token a real browser page earns, so a bare HttpClient gets HTTP 403. The host app therefore
/// passes a <see cref="Fetcher"/> that runs the request inside its vr.fi WebView page; the
/// HttpClient transport remains for tools without a browser, and fails with a clear message.
/// </summary>
public sealed class VrClient : IDisposable
{
    public const string Origin = "https://www.vr.fi";
    public const string TrpcPath = "/api/trpc/";

    /// <summary>
    /// Fetches a vr.fi path (e.g. "/api/trpc/…?batch=1&amp;input=…") and returns the response body.
    /// Throws <see cref="VrHttpException"/> when vr.fi answers with a non-success status.
    /// </summary>
    public delegate Task<string> Fetcher(string pathAndQuery, CancellationToken ct);

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private readonly Fetcher _fetch;
    private readonly HttpClient? _http;
    private readonly bool _ownsHttp;

    // A stable passenger key is fine; vr.fi only uses it to correlate within a request.
    private static readonly string PassengerKey = Guid.NewGuid().ToString();

    /// <summary>Direct HTTPS transport. vr.fi's firewall now blocks searchJourney from it (HTTP 403).</summary>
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
        _fetch = HttpFetchAsync;
    }

    /// <summary>Custom transport, e.g. a fetch() run inside a vr.fi browser page.</summary>
    public VrClient(Fetcher fetch) => _fetch = fetch ?? throw new ArgumentNullException(nameof(fetch));

    /// <summary>Search bookable options for one date. Returns empty if vr.fi reports no offers.</summary>
    public async Task<IReadOnlyList<JourneyOption>> SearchJourneyAsync(
        string departureStation, string arrivalStation, DateOnly date,
        JourneyScope scope = JourneyScope.All, string locale = "fi", CancellationToken ct = default)
    {
        var json = await _fetch(SearchJourneyPath(departureStation, arrivalStation, date, scope, locale), ct)
            .ConfigureAwait(false);
        return ParseSearchJourney(json);
    }

    /// <summary>The path + query of a searchJourney call, as the website sends it.</summary>
    public static string SearchJourneyPath(
        string departureStation, string arrivalStation, DateOnly date,
        JourneyScope scope = JourneyScope.All, string locale = "fi") =>
        TrpcPath + "journey.searchJourney?batch=1&input=" + Uri.EscapeDataString(BuildInput(
            departureStation, arrivalStation, date, scope, locale));

    /// <summary>Parses a batched searchJourney response into journey options.</summary>
    public static IReadOnlyList<JourneyOption> ParseSearchJourney(string json)
    {
        using var doc = JsonDocument.Parse(json);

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

    private async Task<string> HttpFetchAsync(string pathAndQuery, CancellationToken ct)
    {
        using var resp = await _http!.GetAsync(Origin + pathAndQuery, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) throw VrHttpException.From((int)resp.StatusCode, body);
        return body;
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
        if (_ownsHttp) _http?.Dispose();
    }
}

/// <summary>vr.fi answered with a non-success status. <see cref="BlockedByFirewall"/> marks an AWS WAF block.</summary>
public sealed class VrHttpException : HttpRequestException
{
    public int Status { get; }
    public bool BlockedByFirewall { get; }

    public VrHttpException(int status, string message, bool blockedByFirewall = false)
        : base(message, null, status > 0 ? (HttpStatusCode)status : null)
    {
        Status = status;
        BlockedByFirewall = blockedByFirewall;
    }

    /// <summary>Builds the exception from a status and response body, recognising CloudFront/WAF blocks.</summary>
    public static VrHttpException From(int status, string? body)
    {
        body ??= "";
        bool waf = status == 403 &&
                   (body.Contains("Request blocked", StringComparison.OrdinalIgnoreCase) ||
                    body.Contains("cloudfront", StringComparison.OrdinalIgnoreCase));
        if (waf)
            return new VrHttpException(status,
                "vr.fi's firewall (AWS WAF) blocked the request (HTTP 403). The request has to run inside " +
                "the app's vr.fi browser page, which holds the WAF token.", blockedByFirewall: true);

        var snippet = body.Length > 200 ? body[..200] + "…" : body;
        return new VrHttpException(status, $"vr.fi answered HTTP {status}" + (snippet.Length > 0 ? ": " + snippet : "."));
    }
}
