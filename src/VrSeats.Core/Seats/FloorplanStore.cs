using System.Collections.Concurrent;

namespace VrSeats.Core.Seats;

/// <summary>
/// Fetches and caches vr.fi's static coach floorplan SVGs. These live at
/// <c>https://www.vr.fi/static/floorplans/{TYPE}_{deck}.svg</c> (e.g. EDO_down, EDO_up) and are
/// plain static assets — not WAF-gated, no session needed — so a bare HttpClient works.
///
/// Geometry is keyed by coach <b>type</b> + deck, not by train, so each SVG is downloaded at most
/// once and then served from an in-memory + on-disk cache for every later train.
/// </summary>
public sealed class FloorplanStore : IDisposable
{
    private const string Base = "https://www.vr.fi/static/floorplans/";
    private readonly HttpClient _http;
    private readonly string _cacheDir;
    private readonly ConcurrentDictionary<string, string?> _mem = new(StringComparer.OrdinalIgnoreCase);

    public FloorplanStore(string? cacheDir = null)
    {
        _http = new HttpClient { BaseAddress = new Uri(Base) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("VrSeatsAndPrices/1.0 (personal use)");
        _cacheDir = cacheDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VrSeats", "floorplans");
        Directory.CreateDirectory(_cacheDir);
    }

    /// <summary>
    /// Returns the SVG text for a coach type + deck ("down"/"up"), or null if vr.fi has no such
    /// floorplan (404). Cached in memory and on disk after the first successful fetch.
    /// </summary>
    public async Task<string?> GetAsync(string type, string deck, CancellationToken ct = default)
    {
        // Double-deck coaches use "{TYPE}_down/up"; single-deck coaches are just "{TYPE}.svg".
        string name = string.IsNullOrEmpty(deck) ? type : $"{type}_{deck}";
        if (_mem.TryGetValue(name, out var cached)) return cached;

        string path = Path.Combine(_cacheDir, name + ".svg");
        if (File.Exists(path))
        {
            var disk = await File.ReadAllTextAsync(path, ct);
            _mem[name] = disk;
            return disk;
        }

        try
        {
            using var resp = await _http.GetAsync(name + ".svg", ct);
            if (!resp.IsSuccessStatusCode) { _mem[name] = null; return null; }
            var svg = await resp.Content.ReadAsStringAsync(ct);
            await File.WriteAllTextAsync(path, svg, ct);
            _mem[name] = svg;
            return svg;
        }
        catch
        {
            _mem[name] = null;
            return null;
        }
    }

    /// <summary>
    /// Resolves the SVGs for a coach: the lower deck plus the upper deck when the coach is
    /// double-decked. Tries the conventional names and a no-deck fallback for single-deck coaches.
    /// Returns (deckLabel, svg) pairs in draw order (lower deck first).
    /// </summary>
    public async Task<IReadOnlyList<(int floor, string svg)>> GetCoachDecksAsync(CoachInfo coach, CancellationToken ct = default)
    {
        var result = new List<(int, string)>();

        var lower = await GetAsync(coach.Type, "down", ct) ?? await GetAsync(coach.Type, "", ct);
        if (lower != null) result.Add((1, lower));

        if (coach.FloorCount >= 2)
        {
            var upper = await GetAsync(coach.Type, "up", ct);
            if (upper != null) result.Add((2, upper));
        }
        return result;
    }

    public void Dispose() => _http.Dispose();
}
