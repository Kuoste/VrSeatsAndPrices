using System.Net;
using System.Text.Json;

namespace VrSeats.Core.Digitraffic;

/// <summary>
/// Client for Fintraffic's open rail API (rata.digitraffic.fi). Used only for read-only,
/// CORS-friendly schedule data — here, a train's ordered commercial stops, which define the
/// segments for the seat-occupancy matrix.
/// </summary>
public sealed class DigitrafficClient : IDisposable
{
    public const string BaseUrl = "https://rata.digitraffic.fi/api/v1/";
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public DigitrafficClient(HttpClient? http = null)
    {
        _ownsHttp = http is null;
        // Digitraffic frequently serves gzip; HttpClient must opt into decompression explicitly.
        _http = http ?? new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All });
        if (!_http.DefaultRequestHeaders.Contains("Digitraffic-User"))
            _http.DefaultRequestHeaders.TryAddWithoutValidation("Digitraffic-User", "VrSeatsAndPrices/personal");
        if (_http.DefaultRequestHeaders.UserAgent.Count == 0)
            _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "VrSeatsAndPrices/personal");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
    }

    /// <summary>Ordered, de-duplicated commercial stop short codes for a train on a date.</summary>
    public async Task<IReadOnlyList<string>> GetCommercialStopsAsync(DateOnly date, string trainNumber, CancellationToken ct = default)
    {
        var url = $"{BaseUrl}trains/{date:yyyy-MM-dd}/{trainNumber}";
        using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"Digitraffic {url} -> {(int)resp.StatusCode} {resp.ReasonPhrase}");
        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0) return Array.Empty<string>();
        if (!root[0].TryGetProperty("timeTableRows", out var rows) || rows.ValueKind != JsonValueKind.Array)
            return Array.Empty<string>();

        var stops = new List<string>();
        foreach (var r in rows.EnumerateArray())
        {
            bool commercial = r.TryGetProperty("commercialStop", out var cs) && cs.ValueKind == JsonValueKind.True;
            if (!commercial) continue;
            var code = r.TryGetProperty("stationShortCode", out var sc) && sc.ValueKind == JsonValueKind.String ? sc.GetString()! : null;
            if (code is null) continue;
            if (stops.Count == 0 || stops[^1] != code) stops.Add(code); // collapse arrival+departure pairs
        }
        return stops;
    }

    /// <summary>
    /// Ordered commercial stops with their scheduled times (departure time where available, else
    /// arrival). Used to drop stops a train has already passed and to list a train's route.
    /// </summary>
    public async Task<IReadOnlyList<(string Code, DateTimeOffset? Time)>> GetCommercialStopTimesAsync(
        DateOnly date, string trainNumber, CancellationToken ct = default)
    {
        var url = $"{BaseUrl}trains/{date:yyyy-MM-dd}/{trainNumber}";
        using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"Digitraffic {url} -> {(int)resp.StatusCode} {resp.ReasonPhrase}");
        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        var root = doc.RootElement;
        var stops = new List<(string, DateTimeOffset?)>();
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0) return stops;
        if (!root[0].TryGetProperty("timeTableRows", out var rows) || rows.ValueKind != JsonValueKind.Array)
            return stops;

        foreach (var r in rows.EnumerateArray())
        {
            bool commercial = r.TryGetProperty("commercialStop", out var cs) && cs.ValueKind == JsonValueKind.True;
            if (!commercial) continue;
            var code = r.TryGetProperty("stationShortCode", out var sc) && sc.ValueKind == JsonValueKind.String ? sc.GetString()! : null;
            if (code is null) continue;
            DateTimeOffset? time = r.TryGetProperty("scheduledTime", out var st) && st.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(st.GetString(), out var t) ? t : null;
            // arrival row then departure row share a code; keep the later (departure) time.
            if (stops.Count > 0 && stops[^1].Item1 == code) stops[^1] = (code, time ?? stops[^1].Item2);
            else stops.Add((code, time));
        }
        return stops;
    }

    /// <summary>The sub-list of stops from <paramref name="from"/> to <paramref name="to"/> inclusive (empty if not found in order).</summary>
    public static IReadOnlyList<string> Slice(IReadOnlyList<string> stops, string from, string to)
    {
        int i = stops.ToList().IndexOf(from);
        int j = stops.ToList().IndexOf(to);
        if (i < 0 || j < 0 || j <= i) return Array.Empty<string>();
        return stops.Skip(i).Take(j - i + 1).ToList();
    }

    public void Dispose() { if (_ownsHttp) _http.Dispose(); }
}
