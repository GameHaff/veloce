using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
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
            return $"[{Timestamp:yyyy-MM-dd HH:mm:ss}] [{Level.ToString().ToUpperInvariant()}] [{Source}] {Message}";
        }
    }

    /// <summary>
    /// Thread-safe application logger. Entries are kept in a bounded in-memory buffer (for the Logs view)
    /// and written to a daily log file by a single background writer so that ordering is preserved.
    /// </summary>
    public static class Logger
    {
        private static readonly string LogDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Veloce", "Logs");

        private const int MaxInMemoryLogs = 500;
        private const int LogRetentionDays = 14;

        private static readonly object BufferLock = new();
        private static readonly LinkedList<LogEntry> Buffer = new();
        private static readonly BlockingCollection<LogEntry> WriteQueue = new(new ConcurrentQueue<LogEntry>());

        public static event Action<LogEntry>? LogAdded;

        static Logger()
        {
            try
            {
                Directory.CreateDirectory(LogDirectory);
                PruneOldLogFiles();
            }
            catch { }

            var writer = new Thread(WriterLoop)
            {
                IsBackground = true,
                Name = "Veloce.LogWriter"
            };
            writer.Start();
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

            lock (BufferLock)
            {
                Buffer.AddLast(entry);
                while (Buffer.Count > MaxInMemoryLogs) Buffer.RemoveFirst();
            }

            try { WriteQueue.Add(entry); } catch { }

            try { LogAdded?.Invoke(entry); } catch { }
        }

        /// <summary>Returns a snapshot of the most recent log entries, oldest first.</summary>
        public static List<LogEntry> GetRecentEntries()
        {
            lock (BufferLock)
            {
                return new List<LogEntry>(Buffer);
            }
        }

        public static void ClearRecentEntries()
        {
            lock (BufferLock)
            {
                Buffer.Clear();
            }
        }

        /// <summary>Blocks until queued entries are written to disk (bounded by timeout).</summary>
        public static void Flush(int timeoutMs = 2000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (WriteQueue.Count > 0 && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(20);
            }
        }

        public static string GetLogDirectory() => LogDirectory;

        private static void WriterLoop()
        {
            foreach (var entry in WriteQueue.GetConsumingEnumerable())
            {
                try
                {
                    var sb = new StringBuilder();
                    sb.AppendLine(entry.ToString());
                    // Batch whatever else is already queued to reduce file open/close churn.
                    while (sb.Length < 64 * 1024 && WriteQueue.TryTake(out var next))
                    {
                        sb.AppendLine(next.ToString());
                    }

                    string filePath = Path.Combine(LogDirectory, $"veloce_{DateTime.Now:yyyyMMdd}.log");
                    File.AppendAllText(filePath, sb.ToString(), Encoding.UTF8);
                }
                catch { }
            }
        }

        private static void PruneOldLogFiles()
        {
            var cutoff = DateTime.Now.AddDays(-LogRetentionDays);
            foreach (var file in Directory.EnumerateFiles(LogDirectory, "veloce_*.log"))
            {
                try
                {
                    if (File.GetLastWriteTime(file) < cutoff) File.Delete(file);
                }
                catch { }
            }
        }
    }
}
