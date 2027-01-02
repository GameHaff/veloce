using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using Veloce.Core.Models;
using Veloce.Core.Storage;

namespace Veloce.Core.Logging;

public class LogEntry
{
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public LogLevel Level { get; set; } = LogLevel.Info;
    public string Message { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public override string ToString() => $"[{Timestamp:yyyy-MM-dd HH:mm:ss}] [{Level.ToString().ToUpper()}] [{Source}] {Message}";
}

public static class Logger
{
    private static string LogDirectory => VeloceDataPaths.LogsDirectory;
    private static readonly object FileLock = new(), EntriesLock = new(), QueueStateLock = new();
    private static readonly ConcurrentQueue<LogEntry> PendingLogs = new();
    private static readonly AutoResetEvent LogSignal = new(false);
    private static readonly ManualResetEventSlim IdleSignal = new(true);
    private static DateTime _lastRetentionDay;

    public static ObservableCollection<LogEntry> RecentLogs { get; } = new();
    public static event Action<LogEntry>? LogAdded;

    static Logger() { try { if (!Directory.Exists(LogDirectory)) Directory.CreateDirectory(LogDirectory); } catch { } new Thread(ProcessQueue) { IsBackground = true, Name = "VeloceLoggerWriter" }.Start(); }
    public static void Info(string message, string source = "Veloce") => Log(LogLevel.Info, message, source);
    public static void Warning(string message, string source = "Veloce") => Log(LogLevel.Warning, message, source);
    public static void Error(string message, string source = "Veloce") => Log(LogLevel.Error, message, source);
    public static void Debug(string message, string source = "Veloce") => Log(LogLevel.Debug, message, source);
    public static string GetLogDirectory() => LogDirectory;
    public static bool Flush(TimeSpan? timeout = null) => IdleSignal.Wait(timeout ?? TimeSpan.FromSeconds(2));

    public static void Log(LogLevel level, string message, string source = "Veloce")
    {
        var entry = new LogEntry { Timestamp = DateTime.Now, Level = level, Message = message, Source = source };
        lock (EntriesLock) { RecentLogs.Insert(0, entry); while (RecentLogs.Count > 500) RecentLogs.RemoveAt(RecentLogs.Count - 1); }
        lock (QueueStateLock) { PendingLogs.Enqueue(entry); IdleSignal.Reset(); }
        LogSignal.Set();
        try { LogAdded?.Invoke(entry); } catch { }
    }

    public static IReadOnlyList<LogEntry> GetRecentLogs() { lock (EntriesLock) { var snap = new LogEntry[RecentLogs.Count]; RecentLogs.CopyTo(snap, 0); return snap; } }

    private static void ProcessQueue()
    {
        var batch = new List<LogEntry>(32);
        while (true)
        {
            LogSignal.WaitOne();
            while (true)
            {
                batch.Clear();
                lock (QueueStateLock) { while (batch.Count < 64 && PendingLogs.TryDequeue(out var next)) batch.Add(next); if (batch.Count == 0) { IdleSignal.Set(); break; } }
                WriteBatch(batch);
            }
        }
    }

    private static void WriteBatch(List<LogEntry> entries)
    {
        try
        {
            lock (FileLock)
            {
                if (!Directory.Exists(LogDirectory)) Directory.CreateDirectory(LogDirectory);
                var day = DateTime.Today;
                if (_lastRetentionDay != day)
                {
                    _lastRetentionDay = day;
                    foreach (var p in Directory.EnumerateFiles(LogDirectory, "veloce_*.log"))
                    {
                        var name = Path.GetFileNameWithoutExtension(p);
                        if ((name.Length == 15 || (name.Length == 24 && name.EndsWith("_previous", StringComparison.Ordinal))) &&
                            DateTime.TryParseExact(name.AsSpan(7, 8), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt) && dt < day.AddDays(-30))
                            try { File.Delete(p); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    }
                }
                var sb = new StringBuilder();
                foreach (var e in entries) sb.AppendLine(e.ToString());
                var filePath = Path.Combine(LogDirectory, $"veloce_{day:yyyyMMdd}.log");
                if (new FileInfo(filePath) is { Exists: true, Length: >= 8 * 1024 * 1024 })
                    File.Move(filePath, Path.Combine(LogDirectory, $"veloce_{day:yyyyMMdd}_previous.log"), overwrite: true);
                File.AppendAllText(filePath, sb.ToString(), Encoding.UTF8);
            }
        }
        catch { }
    }
}
