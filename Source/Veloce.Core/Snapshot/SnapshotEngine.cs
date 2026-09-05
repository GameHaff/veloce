using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using Veloce.Core.Recovery;
using System.IO;
using System.Linq;
using System.Text.Json;
using Veloce.Core.Logging;
using Veloce.Core.Models;

namespace Veloce.Core.Snapshot
{
    public class SnapshotEngine
    {
        public string StorageDirectory { get; }

        private static readonly object FileLock = new();
        private readonly ConcurrentDictionary<string, SnapshotRecord> _unsaved = new();

        public void RememberPersistenceFailure(SnapshotRecord snapshot)
        {
            snapshot.IsPersisted = false;
            snapshot.PersistenceFailed = true;
            snapshot.RecoveryReasons |= RecoveryReason.PersistenceFailed;
            _unsaved[snapshot.Id] = snapshot;
        }

        public void ForgetPersistenceFailure(string id) => _unsaved.TryRemove(id, out _);

        public SnapshotEngine() : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Veloce", "Snapshots"))
        {
        }

        public SnapshotEngine(string storageDirectory)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(storageDirectory);
            StorageDirectory = Path.GetFullPath(storageDirectory);
            try
            {
                if (!Directory.Exists(StorageDirectory))
                {
                    Directory.CreateDirectory(StorageDirectory);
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
                IsRestored = false
            };

            SessionOwner.Capture(snapshot);
            Logger.Info($"Created new snapshot [{snapshot.Id}] for game '{gameName}' ({profileType})", "SnapshotEngine");
            return snapshot;
        }

        public virtual bool SaveSnapshot(SnapshotRecord snapshot)
        {
            try
            {
                string filePath = Path.Combine(StorageDirectory, $"{snapshot.Id}.json");
                string tempPath = filePath + ".tmp";
                
                snapshot.PersistenceFailed = false;
                snapshot.RecoveryReasons &= ~RecoveryReason.PersistenceFailed;
                string json = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true });
                
                lock (FileLock)
                {
                    using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                    {
                        var bytes = System.Text.Encoding.UTF8.GetBytes(json);
                        fs.Write(bytes, 0, bytes.Length);
                        fs.Flush(true);
                    }
                    File.Move(tempPath, filePath, true);
                }
                
                snapshot.IsPersisted = true;
                ForgetPersistenceFailure(snapshot.Id);
                Logger.Info($"Snapshot [{snapshot.Id}] persisted to disk ({snapshot.Items.Count} items)", "SnapshotEngine");
                return true;
            }
            catch (Exception ex)
            {
                RememberPersistenceFailure(snapshot);
                Logger.Error($"Failed to save snapshot [{snapshot.Id}]: {ex.Message}", "SnapshotEngine");
                return false;
            }
        }

        private SnapshotRecord? MigrateLegacySnapshot(SnapshotRecord? snap)
        {
            if (snap == null) return null;
            
            snap.IsPersisted = true;

            if (!snap.IsRestored && snap.Items.Any(i => i.Category == "ProcessPriority" &&
                (i.TargetProcessId == null || i.TargetStartTime == null || string.IsNullOrWhiteSpace(i.TargetExecutablePath))))
            {
                snap.RecoveryRequired = true;
                snap.RecoveryReasons |= RecoveryReason.LegacyUnknown | RecoveryReason.IncompleteMutationJournal;
            }

            return snap;
        }

        public SnapshotRecord? GetSnapshot(string id)
        {
            try
            {
                string filePath = Path.Combine(StorageDirectory, $"{id}.json");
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
            try
            {
                if (Directory.Exists(StorageDirectory))
                {
                    var files = Directory.GetFiles(StorageDirectory, "*.json");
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
                            snap = MigrateLegacySnapshot(snap);
                            if (snap != null) list.Add(snap);
                        }
                        catch (Exception ex)
                        {
                            Logger.Error($"Failed to deserialize snapshot file [{file}]: {ex.Message}", "SnapshotEngine");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to enumerate snapshots: {ex.Message}", "SnapshotEngine");
            }

            // Keep the actual in-memory restore outcome visible when disk still contains old state.
            foreach (var pending in _unsaved.Values)
            {
                list.RemoveAll(s => s.Id == pending.Id);
                list.Add(pending);
            }
            return list.OrderByDescending(s => s.CreatedAt).ToList();
        }

        public List<SnapshotRecord> GetActiveUnrestoredSnapshots()
        {
            return GetAllSnapshots().Where(s => s.IsActive && !s.IsRestored).ToList();
        }

        public IReadOnlyList<SnapshotRecord> GetNewerActiveResourceConflicts(SnapshotRecord snapshot)
        {
            ArgumentNullException.ThrowIfNull(snapshot);
            var identities = snapshot.Items
                .Where(i => i.IsMutated || i.MutationMayHaveOccurred)
                .Select(i => i.ResourceIdentity)
                .Where(i => !string.IsNullOrWhiteSpace(i))
                .ToHashSet(StringComparer.Ordinal);
            if (identities.Count == 0) return Array.Empty<SnapshotRecord>();

            return GetAllSnapshots()
                .Where(candidate => candidate.Id != snapshot.Id && candidate.IsActive && !candidate.IsRestored &&
                    candidate.CreatedAt > snapshot.CreatedAt && candidate.Items.Any(item =>
                        (item.IsMutated || item.MutationMayHaveOccurred) &&
                        item.ResourceIdentity != null && identities.Contains(item.ResourceIdentity)))
                .OrderBy(s => s.CreatedAt)
                .ToList();
        }

        public static string BuildResourceIdentity(SnapshotItem item)
        {
            ArgumentNullException.ThrowIfNull(item);
            return string.Join("|", new[]
            {
                item.Category ?? string.Empty,
                item.TargetName ?? string.Empty,
                item.TargetProcessId?.ToString() ?? string.Empty,
                item.TargetStartTime?.ToUniversalTime().ToString("O") ?? string.Empty,
                item.TargetExecutablePath ?? string.Empty
            });
        }

        public void DeleteSnapshot(string id)
        {
            try
            {
                string filePath = Path.Combine(StorageDirectory, $"{id}.json");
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
