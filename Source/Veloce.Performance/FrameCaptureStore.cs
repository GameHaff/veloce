using System.Text.Json;

namespace Veloce.Performance;

public sealed record SessionPerformanceSummary(FrameStatistics Statistics, FrameEvidence? Evidence, FrameMetric Metric = FrameMetric.Displayed);

public sealed class FrameCaptureStore(string directory)
{
    public async Task SaveAsync(FrameCapture capture)
    {
        if (capture.SessionId is not { } id || capture.Statistics == null) return;
        Directory.CreateDirectory(directory);
        if (capture.CaptureId != Guid.Empty) await WriteAsync(PathFor(id, $"{capture.CaptureId:N}.frames"), capture, overwrite: false);
        else await WriteAsync(PathFor(id, "frames"), capture);
        await WriteAsync(PathFor(id, "summary"), new SessionPerformanceSummary(capture.Statistics, capture.Evidence, capture.Metric));
    }

    public async Task<FrameCapture?> ReadCaptureAsync(string sessionId, Guid captureId)
    {
        if (captureId == Guid.Empty || !Guid.TryParseExact(sessionId, "N", out _)) return null;
        var capture = await ReadJsonAsync<FrameCapture>(PathFor(sessionId, $"{captureId:N}.frames"));
        return capture?.CaptureId == captureId && string.Equals(capture.SessionId, sessionId, StringComparison.OrdinalIgnoreCase) ? capture : null;
    }

    public SessionPerformanceSummary? ReadSummary(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) return null;
        string path = PathFor(id, "summary");
        if (!File.Exists(path)) return null;
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return JsonSerializer.Deserialize<SessionPerformanceSummary>(input);
    }

    public Task SaveBaselineAsync(FrameCapture capture)
    {
        if (capture.Conditions is not { } conditions || capture.Statistics == null) return Task.CompletedTask;
        Directory.CreateDirectory(directory);
        return WriteAsync(PathFor(conditions.ProfileId, "baseline"), capture);
    }

    public Task<FrameCapture?> ReadBaselineAsync(string id) =>
        Guid.TryParseExact(id, "N", out _) ? ReadJsonAsync<FrameCapture>(PathFor(id, "baseline")) : Task.FromResult<FrameCapture?>(null);

    private static async Task<T?> ReadJsonAsync<T>(string path)
    {
        if (!File.Exists(path)) return default;
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return await JsonSerializer.DeserializeAsync<T>(input);
    }

    private string PathFor(string id, string suffix) => Guid.TryParseExact(id, "N", out var session)
        ? Path.Combine(directory, $"{session:N}.{suffix}.json")
        : throw new ArgumentException("Invalid game session identifier.", nameof(id));

    private static async Task WriteAsync<T>(string path, T value, bool overwrite = true)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await JsonSerializer.SerializeAsync(output, value);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite);
        }
        finally { try { if (File.Exists(temporary)) File.Delete(temporary); } catch { } }
    }
}
