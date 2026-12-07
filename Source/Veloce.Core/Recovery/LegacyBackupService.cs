using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Veloce.Core.Localization;
using Veloce.Core.Logging;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.Core.Storage;

namespace Veloce.Core.Recovery
{
    public sealed class LegacyBackupService
    {
        private readonly SnapshotEngine _snapshotEngine;
        private readonly string _snapshotsDir;
        private readonly string _quarantineDir;

        public LegacyBackupService()
            : this(new SnapshotEngine(), VeloceDataPaths.SnapshotsDirectory, VeloceDataPaths.QuarantineDirectory)
        {
        }

        public LegacyBackupService(SnapshotEngine snapshotEngine, string snapshotsDir, string quarantineDir)
        {
            _snapshotEngine = snapshotEngine;
            _snapshotsDir = snapshotsDir;
            _quarantineDir = quarantineDir;
        }

        public IReadOnlyList<LegacyBackupEntry> GetLegacyBackups()
        {
            bool isKr = LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
            var list = new List<LegacyBackupEntry>();

            foreach (var snap in _snapshotEngine.GetAllSnapshots())
            {
                bool isLegacyPriority = snap.Items.Any(i => i.Category == "ProcessPriority" && i.TargetProcessId == null);
                if (snap.RecoveryRequired || isLegacyPriority)
                {
                    list.Add(new LegacyBackupEntry
                    {
                        Id = snap.Id,
                        FilePath = Path.Combine(_snapshotsDir, $"{snap.Id}.json"),
                        FileName = $"{snap.Id}.json",
                        BackupType = "LegacySnapshot",
                        Title = isKr
                            ? $"구버전/복구 필요 스냅샷 · {snap.GameName}"
                            : $"Legacy / Recovery Snapshot · {snap.GameName}",
                        Details = $"{snap.ResultDisplay} · {snap.Items.Count} items",
                        CreatedAtUtc = snap.CreatedAt,
                        CanRestore = snap.CanRetry && snap.Items.Any(i => i.NeedsRestore),
                        CanDelete = true
                    });
                }
            }

            if (Directory.Exists(_quarantineDir))
            {
                foreach (var file in Directory.GetFiles(_quarantineDir))
                {
                    var info = new FileInfo(file);
                    list.Add(new LegacyBackupEntry
                    {
                        Id = info.Name,
                        FilePath = file,
                        FileName = info.Name,
                        BackupType = "Quarantine",
                        Title = isKr ? $"격리된 손상 스냅샷 파일 · {info.Name}" : $"Quarantined Corrupt File · {info.Name}",
                        Details = $"{info.Length:N0} bytes",
                        CreatedAtUtc = info.LastWriteTimeUtc,
                        CanRestore = false,
                        CanDelete = true
                    });
                }
            }

            return list.OrderByDescending(e => e.CreatedAtUtc).ToArray();
        }

        public bool DeleteEntry(LegacyBackupEntry entry)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.FilePath)) return false;

            try
            {
                if (entry.BackupType == "LegacySnapshot")
                {
                    _snapshotEngine.DeleteSnapshot(entry.Id);
                    return !File.Exists(entry.FilePath);
                }

                string fullDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_quarantineDir)) + Path.DirectorySeparatorChar;
                string fullFile = Path.GetFullPath(entry.FilePath);
                if (!fullFile.StartsWith(fullDir, StringComparison.OrdinalIgnoreCase))
                    return false;
                if (File.Exists(fullFile))
                    File.Delete(fullFile);
                return !File.Exists(fullFile);
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to delete legacy backup [{entry.FileName}]: {ex.Message}", "LegacyBackupService");
                return false;
            }
        }
    }
}
