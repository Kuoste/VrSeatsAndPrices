using System.Net;
using System.Text.Json;

namespace VrSeats.Core.Digitraffic;

/// <summary>A passenger station: human name (e.g. "Kajaani") and the short code vr.fi uses ("KAJ").</summary>
public sealed record Station(string Name, string ShortCode)
{
    public string Display => $"{Name} ({ShortCode})";
}

/// <summary>
/// Loads the list of Finnish passenger stations from Digitraffic's open metadata so the UI can let
/// you type a name ("Kajaani") instead of a code ("KAJ"). Cached to disk; the set changes rarely.
/// </summary>
public sealed class StationDirectory
{
    private const string Url = "https://rata.digitraffic.fi/api/v1/metadata/stations";
    private readonly Dictionary<string, string> _nameToCode = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _codeToName = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<Station> Stations { get; private set; } = Array.Empty<Station>();

    private StationDirectory() { }

    public static async Task<StationDirectory> LoadAsync(CancellationToken ct = default)
    {
        string json = await FetchOrCacheAsync(ct);
        return FromJson(json);
    }

    /// <summary>Builds a directory directly from the metadata JSON (no network) — used by tests.</summary>
    public static StationDirectory FromJson(string json)
    {
        var dir = new StationDirectory();
        dir.Index(json);
        return dir;
    }

    private static async Task<string> FetchOrCacheAsync(CancellationToken ct)
    {
        string cache = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VrSeats", "stations.json");
        Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
        // Reuse a recent cache (30 days); these rarely change.
        if (File.Exists(cache) && DateTime.Now - File.GetLastWriteTime(cache) < TimeSpan.FromDays(30))
            return await File.ReadAllTextAsync(cache, ct);

        using var http = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All });
        http.DefaultRequestHeaders.TryAddWithoutValidation("Digitraffic-User", "VrSeatsAndPrices/personal");
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "VrSeatsAndPrices/personal");
        var json = await http.GetStringAsync(Url, ct);
        try { await File.WriteAllTextAsync(cache, json, ct); } catch { }
        return json;
    }

    private void Index(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return;
        var list = new List<Station>();
        foreach (var s in doc.RootElement.EnumerateArray())
        {
            bool passenger = s.TryGetProperty("passengerTraffic", out var pt) && pt.ValueKind == JsonValueKind.True;
            if (!passenger) continue;
            string country = s.TryGetProperty("countryCode", out var cc) && cc.ValueKind == JsonValueKind.String ? cc.GetString()! : "FI";
            if (!country.Equals("FI", StringComparison.OrdinalIgnoreCase)) continue;
            string code = s.TryGetProperty("stationShortCode", out var sc) && sc.ValueKind == JsonValueKind.String ? sc.GetString()! : "";
            string name = s.TryGetProperty("stationName", out var sn) && sn.ValueKind == JsonValueKind.String ? sn.GetString()! : "";
            if (code.Length == 0 || name.Length == 0) continue;
            // Digitraffic names often end " asema" ("station"); drop it for readability.
            if (name.EndsWith(" asema", StringComparison.OrdinalIgnoreCase)) name = name[..^6];
            list.Add(new Station(name, code));
        }
        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        Stations = list;
        foreach (var st in list)
        {
            _nameToCode[st.Name] = st.ShortCode;
            _nameToCode[st.Display] = st.ShortCode;
            _codeToName[st.ShortCode] = st.Name;
        }
    }

    /// <summary>Friendly name for a code, or the code itself if unknown.</summary>
    public string NameFor(string code) => _codeToName.TryGetValue(code, out var n) ? n : code;

    /// <summary>
    /// Resolves free text — a name ("Kajaani"), a display ("Kajaani (KAJ)"), or a raw code ("KAJ")
    /// — to a station short code, or null if it can't be matched.
    /// </summary>
    public string? ResolveCode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim();

        // "Name (CODE)" → take the code in parentheses.
        int open = text.LastIndexOf('(');
        if (open >= 0 && text.EndsWith(")"))
        {
            var inside = text[(open + 1)..^1].Trim();
            if (_codeToName.ContainsKey(inside)) return inside.ToUpperInvariant();
        }
        if (_nameToCode.TryGetValue(text, out var byName)) return byName;
        if (_codeToName.ContainsKey(text)) return text.ToUpperInvariant();

        // Loose prefix match on name as a last resort.
        var hit = Stations.FirstOrDefault(s => s.Name.StartsWith(text, StringComparison.OrdinalIgnoreCase));
        return hit?.ShortCode;
    }
}
