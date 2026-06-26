namespace VrSeats.Core.Capture;

/// <summary>
/// Heuristics for spotting the responses we actually care about among the noise of a
/// full SPA load. Pure + testable so we can lock the rules down without a browser.
/// </summary>
public static class CaptureClassifier
{
    // Substrings (case-insensitive) in the URL or body that hint at the data we're hunting.
    private static readonly (string needle, string tag)[] Signals =
    {
        ("graphql", "graphql"),
        ("/api/", "api"),
        ("trpc", "trpc"),
        ("price", "price"),
        ("hinta", "price"),
        ("calendar", "calendar"),
        ("kalenteri", "calendar"),
        ("offer", "offer"),
        ("journey", "journey"),
        ("departure", "journey"),
        ("wagon", "seatmap"),
        ("placemap", "seatmap"),
        ("coach", "seatmap"),
        ("cabin", "cabin"),
        ("hytti", "cabin"),
        ("berth", "cabin"),
    };

    public static bool LooksLikeJson(string contentType) =>
        contentType.Contains("json", StringComparison.OrdinalIgnoreCase) ||
        contentType.Contains("graphql", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Returns the distinct tags matched in the URL (always checked) and, when provided,
    /// the body. Empty result = uninteresting (static asset, telemetry, etc.).
    /// </summary>
    public static IReadOnlyList<string> Classify(string url, string? body = null)
    {
        var hay = url + "\n" + (body ?? "");
        var tags = new List<string>();
        foreach (var (needle, tag) in Signals)
        {
            if (hay.Contains(needle, StringComparison.OrdinalIgnoreCase) && !tags.Contains(tag))
                tags.Add(tag);
        }
        return tags;
    }

    /// <summary>True if this response is worth recording in full (JSON + matched a signal).</summary>
    public static bool IsInteresting(string url, string contentType, string? body) =>
        LooksLikeJson(contentType) && Classify(url, body).Count > 0;
}
