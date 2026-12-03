namespace VrSeats.Core.Digitraffic;

/// <summary>
/// Curated set of major long-distance stations. Used to coarsen the seat-occupancy segmentation
/// so we don't read a wagon map for every tiny halt — only where meaningful numbers board/alight —
/// while always keeping the traveller's own origin/destination. Easily edited to taste.
/// </summary>
public static class Stations
{
    public static readonly IReadOnlySet<string> Major = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "HKI", // Helsinki
        "PSL", // Pasila
        "LH",  // Lahti
        "KV",  // Kouvola
        "RI",  // Riihimäki
        "HL",  // Hämeenlinna
        "TPE", // Tampere
        "TKU", // Turku
        "JY",  // Jyväskylä
        "SK",  // Seinäjoki
        "VS",  // Vaasa
        "KOK", // Kokkola
        "YV",  // Ylivieska
        "OL",  // Oulu
        "KAJ", // Kajaani
        "KEM", // Kemi
        "ROI", // Rovaniemi
        "KUO", // Kuopio
        "JNS", // Joensuu
        "PM",  // Pieksämäki
        "MI",  // Mikkeli
        "OU",  // Oulainen (kept: long-distance stop)
    };

    /// <summary>
    /// Reduce an ordered stop list to major stations only, but always keep the first and last
    /// (the traveller's own from/to, which may themselves be minor).
    /// </summary>
    public static IReadOnlyList<string> CoarsenToMajor(IReadOnlyList<string> stops)
    {
        if (stops.Count <= 2) return stops;
        var kept = new List<string> { stops[0] };
        for (int i = 1; i < stops.Count - 1; i++)
            if (Major.Contains(stops[i])) kept.Add(stops[i]);
        kept.Add(stops[^1]);
        return kept;
    }
}
