using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Veloce.Core.Logging;
using Veloce.Core.Models;

namespace Veloce.Core.Snapshot
{
    public class SnapshotEngine
    {
        private static readonly string DefaultSnapshotDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Veloce", "Snapshots");

        private static readonly object FileLock = new();

        private readonly string _snapshotDirectory;
        public bool HasUnreadableSnapshots { get; private set; }

        public SnapshotEngine() : this(DefaultSnapshotDirectory) { }

        public SnapshotEngine(string snapshotDirectory)
        {
            _snapshotDirectory = snapshotDirectory;
            try
            {
                if (!Directory.Exists(_snapshotDirectory))
                {
                    Directory.CreateDirectory(_snapshotDirectory);
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to create snapshot directory: {ex.Message}", "SnapshotEngine");
            }
        }

        public virtual SnapshotRecord CreateSnapshot(string gameName, string processName, PerformanceProfileType profileType)
        {
            var snapshot = new SnapshotRecord
            {
                Id = Guid.NewGuid().ToString("N"),
                CreatedAt = DateTime.UtcNow,
                GameName = gameName,
                ProcessName = processName,
                ProfileType = profileType,
                IsActive = true,
                IsRestored = false,
                PersistBeforeChange = SaveSnapshot
            };

            Logger.Info($"Created new snapshot [{snapshot.Id}] for game '{gameName}' ({profileType})", "SnapshotEngine");
            return snapshot;
        }

        public virtual bool SaveSnapshot(SnapshotRecord snapshot)
        {
            try
            {
                string filePath = Path.Combine(_snapshotDirectory, $"{snapshot.Id}.json");
                string tempPath = filePath + ".tmp";
                
                string json = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true });
                
                lock (FileLock)
                {
                    using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                    {
                        var bytes = System.Text.Encoding.UTF8.GetBytes(json);
                        fs.Write(bytes, 0, bytes.Length);
                        fs.Flush(true);
                    }
                    for (int attempt = 0; ; attempt++)
                    {
                        try
                        {
                            File.Move(tempPath, filePath, overwrite: true);
                            break;
                        }
                        catch (Exception ex) when (attempt < 4 && ex is IOException or UnauthorizedAccessException)
                        {
                            // External readers can briefly hold the destination without delete sharing.
                            Thread.Sleep(20 << attempt);
                        }
                    }
                }
                
                snapshot.IsPersisted = true;
                Logger.Info($"Snapshot [{snapshot.Id}] persisted to disk ({snapshot.Items.Count} items)", "SnapshotEngine");
                return true;
            }
            catch (Exception ex)
            {
                snapshot.IsPersisted = false;
                Logger.Error($"Failed to save snapshot [{snapshot.Id}]: {ex.Message}", "SnapshotEngine");
                return false;
            }
        }

        private SnapshotRecord? MigrateLegacySnapshot(SnapshotRecord? snap)
        {
            if (snap == null) return null;
            
            snap.IsPersisted = true;

            bool isLegacy = false;
            bool isSafeToMigrate = true;
            foreach (var item in snap.Items)
            {
                if (item.Category == "ProcessPriority" && item.TargetProcessId == null)
                {
                    isLegacy = true;
                    isSafeToMigrate = false;
                }
            }

            if (isLegacy)
            {
                if (!isSafeToMigrate && !snap.IsRestored)
                {
                    snap.RecoveryRequired = true;
                    Logger.Warning($"Loaded unrecoverable legacy v1.0.8 snapshot [{snap.Id}]. Marked for safe recovery without modifying disk record.", "SnapshotEngine");
                }
                else if (isSafeToMigrate)
                {
                    Logger.Info($"Safely migrating legacy snapshot [{snap.Id}] to v1.0.9 format.", "SnapshotEngine");
                    SaveSnapshot(snap);
                }
            }

            return snap;
        }

        public SnapshotRecord? GetSnapshot(string id)
        {
            try
            {
                string filePath = Path.Combine(_snapshotDirectory, $"{id}.json");
                if (File.Exists(filePath))
                {
                    string json;
                    lock (FileLock)
                    {
                        json = File.ReadAllText(filePath);
                    }
                    var snap = JsonSerializer.Deserialize<SnapshotRecord>(json);
                    return MigrateLegacySnapshot(snap);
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
            HasUnreadableSnapshots = false;
            try
            {
                if (Directory.Exists(_snapshotDirectory))
                {
                    var files = Directory.GetFiles(_snapshotDirectory, "*.json");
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
                            if (snap == null || !Guid.TryParseExact(snap.Id, "N", out _) ||
                                !string.Equals(Path.GetFileNameWithoutExtension(file), snap.Id, StringComparison.OrdinalIgnoreCase) ||
                                snap.Items == null || snap.Items.Any(item => item == null))
                                throw new InvalidDataException("Invalid snapshot record.");
                            snap = MigrateLegacySnapshot(snap);
                            if (snap != null) list.Add(snap);
                        }
                        catch (Exception ex)
                        {
                            HasUnreadableSnapshots = true;
                            Logger.Error($"Failed to deserialize snapshot file [{file}]: {ex.Message}", "SnapshotEngine");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                HasUnreadableSnapshots = true;
                Logger.Error($"Failed to enumerate snapshots: {ex.Message}", "SnapshotEngine");
            }

            return list.OrderByDescending(s => s.CreatedAt).ToList();
        }

        public List<SnapshotRecord> GetActiveUnrestoredSnapshots()
        {
            return GetAllSnapshots().Where(s => s.IsActive && !s.IsRestored).ToList();
        }

        public void DeleteSnapshot(string id)
        {
            try
            {
                string filePath = Path.Combine(_snapshotDirectory, $"{id}.json");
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
