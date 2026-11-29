using System.Text.Json;

namespace Veloce.Performance;

public sealed record SessionPerformanceSummary(FrameStatistics Statistics, FrameEvidence? Evidence);

public sealed class FrameCaptureStore(string directory)
{
    public async Task SaveAsync(FrameCapture capture)
    {
        if (capture.SessionId is not { } id || capture.Statistics == null) return;
        Directory.CreateDirectory(directory);
        await WriteAsync(PathFor(id, "frames"), capture);
        await WriteAsync(PathFor(id, "summary"), new SessionPerformanceSummary(capture.Statistics, capture.Evidence));
    }

    public SessionPerformanceSummary? ReadSummary(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) return null;
        string path = PathFor(id, "summary");
        return File.Exists(path) ? JsonSerializer.Deserialize<SessionPerformanceSummary>(File.ReadAllText(path)) : null;
    }

    private string PathFor(string id, string suffix)
    {
        if (!Guid.TryParseExact(id, "N", out var session))
            throw new ArgumentException("Invalid game session identifier.", nameof(id));
        return Path.Combine(directory, $"{session:N}.{suffix}.json");
    }

    private static async Task WriteAsync<T>(string path, T value)
    {
        string temporary = path + ".tmp";
        try
        {
            await using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await JsonSerializer.SerializeAsync(output, value);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
