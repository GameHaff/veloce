using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Veloce.Core.Logging;
using Veloce.Core.Models;

namespace Veloce.Core.Snapshot
{
    public class SnapshotEngine
    {
        private static readonly string SnapshotDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Veloce", "Snapshots");

        private static readonly object FileLock = new();

        public SnapshotEngine()
        {
            try
            {
                if (!Directory.Exists(SnapshotDirectory))
                {
                    Directory.CreateDirectory(SnapshotDirectory);
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to create snapshot directory: {ex.Message}", "SnapshotEngine");
            }
        }

        public SnapshotRecord CreateSnapshot(string gameName, string processName, PerformanceProfileType profileType)
        {
            var snapshot = new SnapshotRecord
            {
                Id = Guid.NewGuid().ToString("N"),
                CreatedAt = DateTime.UtcNow,
                GameName = gameName,
                ProcessName = processName,
                ProfileType = profileType,
                IsActive = true,
                IsRestored = false
            };

            Logger.Info($"Created new snapshot [{snapshot.Id}] for game '{gameName}' ({profileType})", "SnapshotEngine");
            return snapshot;
        }

        public void SaveSnapshot(SnapshotRecord snapshot)
        {
            try
            {
                string filePath = Path.Combine(SnapshotDirectory, $"{snapshot.Id}.json");
                string json = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true });
                lock (FileLock)
                {
                    File.WriteAllText(filePath, json);
                }
                Logger.Info($"Snapshot [{snapshot.Id}] persisted to disk ({snapshot.Items.Count} items)", "SnapshotEngine");
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to save snapshot [{snapshot.Id}]: {ex.Message}", "SnapshotEngine");
            }
        }

        public SnapshotRecord? GetSnapshot(string id)
        {
            try
            {
                string filePath = Path.Combine(SnapshotDirectory, $"{id}.json");
                if (File.Exists(filePath))
                {
                    string json;
                    lock (FileLock)
                    {
                        json = File.ReadAllText(filePath);
                    }
                    return JsonSerializer.Deserialize<SnapshotRecord>(json);
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to read snapshot [{id}]: {ex.Message}", "SnapshotEngine");
            }
            return null;
        }

        public List<SnapshotRecord> GetAllSnapshots()
        {
            var list = new List<SnapshotRecord>();
            try
            {
                if (Directory.Exists(SnapshotDirectory))
                {
                    var files = Directory.GetFiles(SnapshotDirectory, "*.json");
                    foreach (var file in files)
                    {
                        try
                        {
                            string json;
                            lock (FileLock)
                            {
                                json = File.ReadAllText(file);
                            }
                            var snap = JsonSerializer.Deserialize<SnapshotRecord>(json);
                            if (snap != null) list.Add(snap);
                        }
                        catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to enumerate snapshots: {ex.Message}", "SnapshotEngine");
            }
                        // Deduplicate snapshots based on stable identifiers (Minute-resolution Timestamp, GameName, IsRestored) to prevent UI clutter
            var deduplicatedList = list
                .GroupBy(s => new { 
                    TimeKey = s.CreatedAt.ToString("yyyyMMddHHmm"), 
                    s.GameName, 
                    s.IsRestored 
                })
                .Select(g => g.OrderByDescending(s => s.CreatedAt).First())
                .OrderByDescending(s => s.CreatedAt)
                .ToList();

            return deduplicatedList;
        }

        public List<SnapshotRecord> GetActiveUnrestoredSnapshots()
        {
            return GetAllSnapshots().Where(s => s.IsActive && !s.IsRestored).ToList();
        }

        public void DeleteSnapshot(string id)
        {
            try
            {
                string filePath = Path.Combine(SnapshotDirectory, $"{id}.json");
                if (File.Exists(filePath))
                {
                    lock (FileLock)
                    {
                        File.Delete(filePath);
                    }
                    Logger.Info($"Snapshot [{id}] deleted", "SnapshotEngine");
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to delete snapshot [{id}]: {ex.Message}", "SnapshotEngine");
            }
        }
    }
}
