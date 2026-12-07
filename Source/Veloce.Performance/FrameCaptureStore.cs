using System.Text.Json;

namespace Veloce.Performance;

public sealed record SessionPerformanceSummary(FrameStatistics Statistics, FrameEvidence? Evidence, FrameMetric Metric = FrameMetric.Displayed);

public sealed class FrameCaptureStore(string directory)
{
    public async Task SaveAsync(FrameCapture capture)
    {
        if (capture.SessionId is not { } id || capture.Statistics == null) return;
        Directory.CreateDirectory(directory);
        if (capture.CaptureId != Guid.Empty)
            await WriteAsync(PathFor(id, $"{capture.CaptureId:N}.frames"), capture, overwrite: false);
        else
            await WriteAsync(PathFor(id, "frames"), capture); // Compatibility for callers with legacy captures.
        await WriteAsync(PathFor(id, "summary"), new SessionPerformanceSummary(capture.Statistics, capture.Evidence, capture.Metric));
    }

    public async Task<FrameCapture?> ReadCaptureAsync(string sessionId, Guid captureId)
    {
        if (captureId == Guid.Empty) return null;
        var path = PathFor(sessionId, $"{captureId:N}.frames");
        if (!File.Exists(path)) return null;
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var capture = await JsonSerializer.DeserializeAsync<FrameCapture>(input);
        return capture?.CaptureId == captureId && capture.SessionId == sessionId ? capture : null;
    }

    public SessionPerformanceSummary? ReadSummary(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) return null;
        string path = PathFor(id, "summary");
        if (!File.Exists(path)) return null;
        // History may read while a new capture atomically replaces this summary.
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return JsonSerializer.Deserialize<SessionPerformanceSummary>(input);
    }

    public Task SaveBaselineAsync(FrameCapture capture)
    {
        if (capture.Conditions is not { } conditions || capture.Statistics == null) return Task.CompletedTask;
        Directory.CreateDirectory(directory);
        return WriteAsync(PathFor(conditions.ProfileId, "baseline"), capture);
    }

    public async Task<FrameCapture?> ReadBaselineAsync(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) return null;
        var path = PathFor(id, "baseline");
        if (!File.Exists(path)) return null;
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return await JsonSerializer.DeserializeAsync<FrameCapture>(input);
    }

    private string PathFor(string id, string suffix)
    {
        if (!Guid.TryParseExact(id, "N", out var session))
            throw new ArgumentException("Invalid game session identifier.", nameof(id));
        return Path.Combine(directory, $"{session:N}.{suffix}.json");
    }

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
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch { }
        }
    }
}
