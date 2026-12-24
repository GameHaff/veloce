using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Veloce.Core.Logging;
using Veloce.Core.Models;
using Veloce.Core.Storage;

namespace Veloce.Core.Snapshot;

public class SnapshotEngine
{
    private static readonly object FileLock = new();
    private static readonly JsonSerializerOptions WriteIndentedOpts = new() { WriteIndented = true };
    private readonly string _snapshotDirectory;
    public string SnapshotDirectory => _snapshotDirectory;
    public bool HasUnreadableSnapshots { get; private set; }

    public SnapshotEngine() : this(VeloceDataPaths.SnapshotsDirectory) { }

    public SnapshotEngine(string snapshotDirectory)
    {
        _snapshotDirectory = snapshotDirectory;
        try { if (!Directory.Exists(_snapshotDirectory)) Directory.CreateDirectory(_snapshotDirectory); }
        catch (Exception ex) { Logger.Error($"Failed to create snapshot directory: {ex.Message}", "SnapshotEngine"); }
    }

    public virtual SnapshotRecord CreateSnapshot(string gameName, string processName, PerformanceProfileType profileType)
    {
        var snapshot = new SnapshotRecord { Id = Guid.NewGuid().ToString("N"), CreatedAt = DateTime.UtcNow, GameName = gameName, ProcessName = processName, ProfileType = profileType, IsActive = true, IsRestored = false, PersistBeforeChange = SaveSnapshot };
        Logger.Info($"Created new snapshot [{snapshot.Id}] for game '{gameName}' ({profileType})", "SnapshotEngine");
        return snapshot;
    }

    public virtual bool SaveSnapshot(SnapshotRecord snapshot)
    {
        try
        {
            if (snapshot == null || !Guid.TryParseExact(snapshot.Id, "N", out _))
                throw new ArgumentException("Invalid snapshot ID.");
            string filePath = Path.Combine(_snapshotDirectory, $"{snapshot.Id}.json");
            lock (FileLock)
            {
                string json = JsonSerializer.Serialize(snapshot, WriteIndentedOpts);
                AtomicFileStore.WriteTextAtomic(filePath, json);
            }
            snapshot.IsPersisted = true;
            Logger.Info($"Snapshot [{snapshot.Id}] persisted to disk ({snapshot.Items.Count} items)", "SnapshotEngine");
            return true;
        }
        catch (Exception ex) { if (snapshot != null) snapshot.IsPersisted = false; Logger.Error($"Failed to save snapshot [{snapshot?.Id}]: {ex.Message}", "SnapshotEngine"); return false; }
    }

    private static SnapshotRecord? MigrateLegacySnapshot(SnapshotRecord? snap)
    {
        if (snap == null) return null;
        snap.IsPersisted = true;
        if (snap.Items.Any(i => i.Category == "ProcessPriority" && i.TargetProcessId == null) && !snap.IsRestored)
        { snap.RecoveryRequired = true; Logger.Warning($"Loaded unrecoverable legacy v1.0.8 snapshot [{snap.Id}]. Marked for safe recovery without modifying disk record.", "SnapshotEngine"); }
        return snap;
    }

    private static bool IsValidSnapshot(SnapshotRecord? snap, string filePath) =>
        snap != null && Guid.TryParseExact(snap.Id, "N", out _) && string.Equals(Path.GetFileNameWithoutExtension(filePath), snap.Id, StringComparison.OrdinalIgnoreCase) &&
        snap.Items != null && !snap.Items.Any(item => item == null);

    public SnapshotRecord? GetSnapshot(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) return null;
        try
        {
            string p = Path.Combine(_snapshotDirectory, $"{id}.json");
            lock (FileLock)
            {
                if (!File.Exists(p)) return null;
                var snap = JsonSerializer.Deserialize<SnapshotRecord>(File.ReadAllText(p));
                return IsValidSnapshot(snap, p) ? MigrateLegacySnapshot(snap) : null;
            }
        }
        catch (Exception ex) { Logger.Error($"Failed to read snapshot [{id}]: {ex.Message}", "SnapshotEngine"); }
        return null;
    }

    public List<SnapshotRecord> GetAllSnapshots()
    {
        var list = new List<SnapshotRecord>();
        HasUnreadableSnapshots = false;
        try
        {
            string[] files;
            lock (FileLock) { if (!Directory.Exists(_snapshotDirectory)) return list; files = Directory.GetFiles(_snapshotDirectory, "*.json"); }
            foreach (var file in files)
            {
                try
                {
                    string json;
                    lock (FileLock) { if (!File.Exists(file)) continue; json = File.ReadAllText(file); }
                    var snap = JsonSerializer.Deserialize<SnapshotRecord>(json);
                    if (!IsValidSnapshot(snap, file)) throw new InvalidDataException("Invalid snapshot record.");
                    if (MigrateLegacySnapshot(snap) is { } valid) list.Add(valid);
                }
                catch (Exception ex) { HasUnreadableSnapshots = true; Logger.Error($"Failed to deserialize snapshot file [{file}]: {ex.Message}", "SnapshotEngine"); }
            }
        }
        catch (Exception ex) { HasUnreadableSnapshots = true; Logger.Error($"Failed to enumerate snapshots: {ex.Message}", "SnapshotEngine"); }
        return list.OrderByDescending(s => s.CreatedAt).ToList();
    }

    public List<SnapshotRecord> GetActiveUnrestoredSnapshots() => GetAllSnapshots().Where(s => s.IsActive && !s.IsRestored).ToList();

    public int QuarantineUnreadableSnapshots()
    {
        int quarantined = 0; bool remaining = false;
        try
        {
            string qDir = Path.Combine(_snapshotDirectory, "Quarantine");
            lock (FileLock)
            {
                if (!Directory.Exists(_snapshotDirectory)) { HasUnreadableSnapshots = false; return 0; }
                foreach (var file in Directory.GetFiles(_snapshotDirectory, "*.json"))
                {
                    bool readable = false;
                    try { readable = IsValidSnapshot(JsonSerializer.Deserialize<SnapshotRecord>(File.ReadAllText(file)), file); }
                    catch (Exception ex) { Logger.Warning($"Quarantining unreadable snapshot [{file}]: {ex.Message}", "SnapshotEngine"); }
                    if (readable) continue;
                    try { Directory.CreateDirectory(qDir); File.Move(file, Path.Combine(qDir, $"{Path.GetFileName(file)}.corrupt-{DateTime.UtcNow:yyyyMMddHHmmssfff}"), overwrite: true); quarantined++; }
                    catch (Exception ex) { remaining = true; Logger.Error($"Failed to quarantine unreadable snapshot [{file}]: {ex.Message}", "SnapshotEngine"); }
                }
            }
        }
        catch (Exception ex) { remaining = true; Logger.Error($"Failed to scan unreadable snapshots for quarantine: {ex.Message}", "SnapshotEngine"); }
        HasUnreadableSnapshots = remaining;
        return quarantined;
    }

    public void DeleteSnapshot(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) return;
        try { string p = Path.Combine(_snapshotDirectory, $"{id}.json"); lock (FileLock) { if (File.Exists(p)) { File.Delete(p); Logger.Info($"Snapshot [{id}] deleted", "SnapshotEngine"); } } }
        catch (Exception ex) { Logger.Error($"Failed to delete snapshot [{id}]: {ex.Message}", "SnapshotEngine"); }
    }
}
