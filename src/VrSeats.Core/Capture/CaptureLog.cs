using System.Text;
using System.Text.Json;

namespace VrSeats.Core.Capture;

/// <summary>
/// Persists captured responses to a session folder: an index (NDJSON of metadata) plus one
/// pretty-printed body file per interesting response, so the price/seat API shapes are easy
/// to read back and turn into parsers.
/// </summary>
public sealed class CaptureLog : IDisposable
{
    private static readonly JsonSerializerOptions IndexOpts = new() { WriteIndented = false };
    private static readonly JsonSerializerOptions PrettyOpts = new() { WriteIndented = true };
    private readonly object _gate = new();
    private readonly StreamWriter _index;
    private int _seq;

    public string SessionDir { get; }
    public string IndexPath { get; }

    public CaptureLog(string rootDir)
    {
        SessionDir = Path.Combine(rootDir, "capture-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(SessionDir);
        IndexPath = Path.Combine(SessionDir, "index.ndjson");
        _index = new StreamWriter(IndexPath, append: true, Encoding.UTF8) { AutoFlush = true };
    }

    /// <summary>Records a response, writing body files when present. Returns the stored record.</summary>
    public CapturedResponse Add(string method, string url, int status, string contentType, string? body, string? requestBody = null)
    {
        var tags = CaptureClassifier.Classify(url, body ?? requestBody);
        lock (_gate)
        {
            var seq = ++_seq;
            string? bodyFile = null;
            if (!string.IsNullOrEmpty(body))
            {
                bodyFile = $"{seq:D4}-{Slug(url)}.json";
                File.WriteAllText(Path.Combine(SessionDir, bodyFile), TryPretty(body), Encoding.UTF8);
            }
            string? reqFile = null;
            if (!string.IsNullOrEmpty(requestBody))
            {
                reqFile = $"{seq:D4}-{Slug(url)}.req.json";
                File.WriteAllText(Path.Combine(SessionDir, reqFile), TryPretty(requestBody), Encoding.UTF8);
            }

            var rec = new CapturedResponse
            {
                Seq = seq,
                Method = method,
                Url = url,
                Status = status,
                ContentType = contentType,
                Body = bodyFile, // index stores the filename, not the (possibly huge) body
                RequestBody = reqFile,
                Tags = tags,
            };
            _index.WriteLine(JsonSerializer.Serialize(rec, IndexOpts));
            return rec;
        }
    }

    private static string TryPretty(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return json;

        // Avoid expensive parse attempts (and noisy parse exceptions) for obvious non-JSON payloads.
        var trimmed = json.AsSpan().TrimStart();
        if (trimmed.IsEmpty)
            return json;
        var first = trimmed[0];
        if (first != '{' && first != '[')
            return json;

        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
            return JsonSerializer.Serialize(doc.RootElement, PrettyOpts);
        }
        catch { return json; } // not valid JSON after all — keep raw
    }

    private static string Slug(string url)
    {
        var s = url;
        var q = s.IndexOf('?');
        if (q >= 0) s = s[..q];
        var name = s.TrimEnd('/');
        var slash = name.LastIndexOf('/');
        if (slash >= 0) name = name[(slash + 1)..];
        if (string.IsNullOrEmpty(name)) name = "root";
        var sb = new StringBuilder(name.Length);
        foreach (var c in name) sb.Append(char.IsLetterOrDigit(c) ? c : '_');
        var slug = sb.ToString();
        return slug.Length > 40 ? slug[..40] : slug;
    }

    public void Dispose() => _index.Dispose();
}
