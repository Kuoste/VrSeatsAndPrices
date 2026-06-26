using System.Text.Json.Serialization;

namespace VrSeats.Core.Capture;

/// <summary>
/// One network response observed inside the WebView2 host while browsing vr.fi.
/// This is the raw material for reverse-engineering the price / seat APIs: we let the
/// real (WAF-cleared) browser fetch whatever it fetches and record the JSON it receives.
/// </summary>
public sealed record CapturedResponse
{
    [JsonPropertyName("seq")] public int Seq { get; init; }
    [JsonPropertyName("timestamp")] public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
    [JsonPropertyName("method")] public string Method { get; init; } = "GET";
    [JsonPropertyName("url")] public string Url { get; init; } = "";
    [JsonPropertyName("status")] public int Status { get; init; }
    [JsonPropertyName("contentType")] public string ContentType { get; init; } = "";

    /// <summary>Decoded response body when it was JSON (or other text) and small enough to keep.</summary>
    [JsonPropertyName("body")] public string? Body { get; init; }

    /// <summary>For POSTs: the request body (e.g. the GraphQL query + variables we need to replicate).</summary>
    [JsonPropertyName("requestBody")] public string? RequestBody { get; init; }

    /// <summary>Why the capture layer flagged this as worth a closer look (price/offer/graphql/...).</summary>
    [JsonPropertyName("tags")] public IReadOnlyList<string> Tags { get; init; } = Array.Empty<string>();
}
