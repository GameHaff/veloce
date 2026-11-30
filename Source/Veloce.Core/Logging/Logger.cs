using System;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Veloce.Core.Models;

namespace Veloce.Core.Logging
{
    public class LogEntry
    {
        public DateTime Timestamp { get; set; } = DateTime.Now;
        public LogLevel Level { get; set; } = LogLevel.Info;
        public string Message { get; set; } = string.Empty;
        public string Source { get; set; } = string.Empty;

        public override string ToString()
        {
            return $"[{Timestamp:yyyy-MM-dd HH:mm:ss}] [{Level.ToString().ToUpper()}] [{Source}] {Message}";
        }
    }

    public static class Logger
    {
        private static readonly string LogDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Veloce", "Logs");

        private static readonly object FileLock = new();
        private static readonly ConcurrentQueue<LogEntry> PendingLogs = new();
        public static ObservableCollection<LogEntry> RecentLogs { get; } = new();
        private const int MaxInMemoryLogs = 500;
        private const long MaxLogFileBytes = 8 * 1024 * 1024;
        private static DateTime _lastRetentionDay;

        public static event Action<LogEntry>? LogAdded;

        static Logger()
        {
            try
            {
                if (!Directory.Exists(LogDirectory))
                {
                    Directory.CreateDirectory(LogDirectory);
                }
            }
            catch { }
        }

        public static void Info(string message, string source = "Veloce") => Log(LogLevel.Info, message, source);
        public static void Warning(string message, string source = "Veloce") => Log(LogLevel.Warning, message, source);
        public static void Error(string message, string source = "Veloce") => Log(LogLevel.Error, message, source);
        public static void Debug(string message, string source = "Veloce") => Log(LogLevel.Debug, message, source);

        public static void Log(LogLevel level, string message, string source = "Veloce")
        {
            var entry = new LogEntry
            {
                Timestamp = DateTime.Now,
                Level = level,
                Message = message,
                Source = source
            };

            // Write to disk in thread-safe manner
            Task.Run(() =>
            {
                try
                {
                    lock (FileLock)
                    {
                        var day = DateTime.Today;
                        if (_lastRetentionDay != day)
                        {
                            _lastRetentionDay = day;
                            foreach (var path in Directory.EnumerateFiles(LogDirectory, "veloce_*.log"))
                            {
                                var name = Path.GetFileNameWithoutExtension(path);
                                if ((name.Length == 15 || (name.Length == 24 && name.EndsWith("_previous", StringComparison.Ordinal))) &&
                                    DateTime.TryParseExact(name.AsSpan(7, 8), "yyyyMMdd",
                                    System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var created) &&
                                    created < day.AddDays(-30))
                                {
                                    try { File.Delete(path); }
                                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                                }
                            }
                        }
                        var filePath = Path.Combine(LogDirectory, $"veloce_{day:yyyyMMdd}.log");
                        var file = new FileInfo(filePath);
                        if (file.Exists && file.Length >= MaxLogFileBytes)
                            File.Move(filePath, Path.Combine(LogDirectory, $"veloce_{day:yyyyMMdd}_previous.log"), overwrite: true);
                        File.AppendAllText(filePath, entry.ToString() + Environment.NewLine, Encoding.UTF8);
                    }
                }
                catch { }
            });

            LogAdded?.Invoke(entry);
        }

        public static string GetLogDirectory() => LogDirectory;
    }
}
