using System.Text;
using VrSeats.Core.Capture;

namespace VrSeats.Core.Tests;

public sealed class CaptureLogTests
{
    [Fact]
    public void Add_pretty_prints_valid_json_bodies()
    {
        var root = Path.Combine(Path.GetTempPath(), "vrseats-capture-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            using var log = new CaptureLog(root);
            var rec = log.Add(
                method: "POST",
                url: "https://www.vr.fi/api/v7",
                status: 200,
                contentType: "application/json",
                body: "{\"a\":1}",
                requestBody: "{\"b\":2}");

            Assert.NotNull(rec.Body);
            Assert.NotNull(rec.RequestBody);

            var bodyText = File.ReadAllText(Path.Combine(log.SessionDir, rec.Body!), Encoding.UTF8);
            var reqText = File.ReadAllText(Path.Combine(log.SessionDir, rec.RequestBody!), Encoding.UTF8);

            Assert.Contains("\"a\": 1", bodyText);
            Assert.Contains("\"b\": 2", reqText);
            Assert.DoesNotContain("{\"a\":1}", bodyText);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Add_keeps_non_json_payload_raw_without_throwing()
    {
        var root = Path.Combine(Path.GetTempPath(), "vrseats-capture-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            using var log = new CaptureLog(root);
            var raw = "<!doctype html><html><body>blocked</body></html>";

            var rec = log.Add(
                method: "GET",
                url: "https://www.vr.fi/junaliput",
                status: 200,
                contentType: "text/html",
                body: raw);

            Assert.NotNull(rec.Body);
            var bodyText = File.ReadAllText(Path.Combine(log.SessionDir, rec.Body!), Encoding.UTF8);
            Assert.Equal(raw, bodyText);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
