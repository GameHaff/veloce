using System.IO;
using System.Collections.Concurrent;
using Veloce.App.ViewModels;
using Veloce.Core.Configuration;
using Veloce.Core.Logging;

namespace Veloce.Tests;

// xUnit creates/disposes one instance per case, even when its assertions fail.
// Static legacy facades are scoped here; the assembly already serializes WPF tests.
public abstract class IsolatedTest : IDisposable
{
    private readonly TestDirectory _directory = new();
    private readonly ConfigurationStore _previousConfig;
    private readonly Action<LogEntry> _previousSink;
    private readonly bool _previousSafeMode;
    protected string StorageRoot => _directory.Path;
    protected string SnapshotPath => System.IO.Path.Combine(StorageRoot, "Snapshots");
    protected ConcurrentQueue<LogEntry> CapturedLogs { get; } = new();

    protected IsolatedTest()
    {
        _previousSafeMode = Veloce.App.App.IsSafeMode;
        Veloce.App.App.IsSafeMode = false;
        _previousSink = Logger.ExchangeSink(CapturedLogs.Enqueue);
        _previousConfig = ConfigurationManager.ExchangeStore(
            new ConfigurationStore(System.IO.Path.Combine(StorageRoot, "config.json")));
    }

    protected static MainViewModel CreateViewModel() => new(_ => { }, dispatch: action => action());

    public void Dispose()
    {
        ConfigurationManager.ExchangeStore(_previousConfig);
        Logger.ExchangeSink(_previousSink);
        Veloce.App.App.IsSafeMode = _previousSafeMode;
        _directory.Dispose();
    }
}

public sealed class TestDirectory : IDisposable
{
    private static readonly string Parent = System.IO.Path.GetFullPath(
        System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Veloce.Tests"));
    public string Path { get; } = System.IO.Path.Combine(Parent, Guid.NewGuid().ToString("N"));
    public TestDirectory() => Directory.CreateDirectory(Path);
    public void Dispose()
    {
        // Delete only the exact uniquely owned child, never a user data directory.
        if (!string.Equals(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path)), Parent,
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Test cleanup escaped its owned parent.");
        try
        {
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Teardown must not replace an assertion failure. Keep a visible diagnostic.
            Console.Error.WriteLine($"Test directory cleanup failed: {Path}: {ex}");
        }
    }
}
