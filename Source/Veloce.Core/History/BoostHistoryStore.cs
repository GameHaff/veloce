using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Veloce.Core.Logging;
using Veloce.Core.Models;

namespace Veloce.Core.History
{
    public class BoostRecordItem
    {
        public string Name { get; set; } = string.Empty;
        public OptimizerStatus Status { get; set; }
        public string Message { get; set; } = string.Empty;
        public double DurationMs { get; set; }
    }

    /// <summary>The most recent boost, kept so the Boost screen can show it after a restart.</summary>
    public class BoostRecord
    {
        public DateTime TimestampUtc { get; set; }
        public string GameName { get; set; } = string.Empty;
        public PerformanceProfileType Profile { get; set; }
        public bool Succeeded { get; set; }
        public int AppliedCount { get; set; }
        public int SkippedCount { get; set; }
        public int FailedCount { get; set; }
        public List<BoostRecordItem> Items { get; set; } = new();

        public static BoostRecord FromSummary(BoostSummary summary) => new()
        {
            TimestampUtc = summary.Timestamp,
            GameName = summary.GameName,
            Profile = summary.Profile,
            Succeeded = summary.IsSuccessful && !summary.PersistenceFailed,
            AppliedCount = summary.AppliedCount,
            SkippedCount = summary.SkippedCount,
            FailedCount = summary.FailedCount,
            Items = summary.Results.Select(r => new BoostRecordItem
            {
                Name = r.OptimizerName,
                Status = r.Status,
                Message = r.Message,
                DurationMs = r.Duration.TotalMilliseconds
            }).ToList()
        };

        public List<OptimizationResult> ToResults() => Items.Select(i => new OptimizationResult
        {
            OptimizerName = i.Name,
            Status = i.Status,
            Message = i.Message,
            Duration = TimeSpan.FromMilliseconds(i.DurationMs)
        }).ToList();
    }

    /// <summary>Stores the last boost in <c>last_boost.json</c> under the Veloce data folder.</summary>
    public static class BoostHistoryStore
    {
        private static readonly object FileLock = new();
        private static string FilePath => Path.Combine(AppPaths.DataRoot, "last_boost.json");

        public static void Save(BoostRecord record)
        {
            try
            {
                lock (FileLock)
                {
                    Directory.CreateDirectory(AppPaths.DataRoot);
                    string tmp = FilePath + ".tmp";
                    File.WriteAllText(tmp, JsonSerializer.Serialize(record, new JsonSerializerOptions { WriteIndented = true }));
                    File.Move(tmp, FilePath, overwrite: true);
                }
            }
            catch (Exception ex)
            {
                Logger.Warning($"Could not save last boost record: {ex.Message}", "BoostHistory");
            }
        }

        public static BoostRecord? Load()
        {
            try
            {
                lock (FileLock)
                {
                    if (!File.Exists(FilePath)) return null;
                    return JsonSerializer.Deserialize<BoostRecord>(File.ReadAllText(FilePath));
                }
            }
            catch (Exception ex)
            {
                Logger.Warning($"Could not read last boost record: {ex.Message}", "BoostHistory");
                return null;
            }
        }
    }
}
