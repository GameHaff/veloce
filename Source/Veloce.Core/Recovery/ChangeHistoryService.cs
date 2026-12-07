using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.Core.Storage;

namespace Veloce.Core.Recovery
{
    public sealed class ChangeHistoryService
    {
        private readonly SnapshotEngine _snapshotEngine;

        public ChangeHistoryService() : this(new SnapshotEngine()) { }

        public ChangeHistoryService(SnapshotEngine snapshotEngine)
        {
            _snapshotEngine = snapshotEngine;
        }

        public IReadOnlyList<ChangeHistoryEntry> GetUnifiedHistory()
        {
            bool isKr = LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
            var entries = new List<ChangeHistoryEntry>();

            // 1. Snapshot items (Session Boost & Persistent Tweaks)
            foreach (var snapshot in _snapshotEngine.GetAllSnapshots())
            {
                if (snapshot.Items.Count == 0 && snapshot.IsPowerPlanExperiment == false)
                {
                    entries.Add(new ChangeHistoryEntry
                    {
                        Id = snapshot.Id,
                        TimestampUtc = snapshot.CreatedAt,
                        SourceCategory = snapshot.GameSession != null
                            ? (isKr ? "게임 세션" : "Game Session")
                            : (isKr ? "시스템 스냅샷" : "System Snapshot"),
                        TargetName = snapshot.GameName,
                        Summary = snapshot.ResultDisplay,
                        BeforeValue = "-",
                        AfterValue = "-",
                        StatusDisplay = snapshot.ResultDisplay,
                        CanRestore = snapshot.CanRetry && snapshot.Items.Any(i => i.NeedsRestore),
                        RestoreReferenceId = snapshot.Id
                    });
                    continue;
                }

                foreach (var item in snapshot.Items)
                {
                    string cat = snapshot.GameSession != null
                        ? (isKr ? "세션 부스트" : "Session Boost")
                        : (isKr ? "영구 트윅" : "Persistent Tweak");
                    entries.Add(new ChangeHistoryEntry
                    {
                        Id = $"{snapshot.Id}:{item.Category}:{item.TargetName}",
                        TimestampUtc = snapshot.CreatedAt,
                        SourceCategory = cat,
                        TargetName = $"{snapshot.GameName} · {item.Category} ({item.TargetName})",
                        Summary = snapshot.ResultDisplay,
                        BeforeValue = string.IsNullOrEmpty(item.BeforeValue) ? (isKr ? "(없음)" : "(Absent)") : item.BeforeValue,
                        AfterValue = item.AfterActualValue ?? item.TargetValue,
                        StatusDisplay = item.RestoreDisplay,
                        CanRestore = item.NeedsRestore,
                        RestoreReferenceId = snapshot.Id
                    });
                }
            }

            // 2. Service backups
            var serviceBackups = AtomicFileStore.ReadJsonOrDefault<List<ServiceBackupRecord>>(
                VeloceDataPaths.GetManagementBackupPath("services.json")) ?? new List<ServiceBackupRecord>();
            foreach (var svc in serviceBackups)
            {
                entries.Add(new ChangeHistoryEntry
                {
                    Id = $"svc:{svc.ServiceName}",
                    TimestampUtc = svc.ChangedAtUtc,
                    SourceCategory = isKr ? "서비스 관리" : "Services",
                    TargetName = $"{svc.DisplayName} ({svc.ServiceName})",
                    Summary = isKr ? "시작 유형 수동 전환 및 중지" : "Switched to Manual and stopped",
                    BeforeValue = $"{svc.OriginalStartType} / {svc.OriginalStatus}",
                    AfterValue = $"{svc.ObservedStartType ?? svc.TargetStartType} / {svc.ObservedStatus ?? svc.TargetStatus}",
                    StatusDisplay = isKr ? "백업 보유 (복원 가능)" : "Backed Up (Restorable)",
                    CanRestore = true,
                    RestoreReferenceId = svc.ServiceName
                });
            }

            // 3. Startup backups
            var startupBackups = AtomicFileStore.ReadJsonOrDefault<List<StartupBackupRecord>>(
                VeloceDataPaths.GetManagementBackupPath("startup.json")) ?? new List<StartupBackupRecord>();
            foreach (var st in startupBackups)
            {
                entries.Add(new ChangeHistoryEntry
                {
                    Id = $"startup:{st.Name}:{st.Use32BitView}",
                    TimestampUtc = st.ChangedAtUtc,
                    SourceCategory = isKr ? "시작프로그램" : "Startup",
                    TargetName = st.Name,
                    Summary = st.Location,
                    BeforeValue = st.OriginalValue,
                    AfterValue = st.TargetEnabled ? (isKr ? "활성화" : "Enabled") : (isKr ? "비활성화" : "Disabled"),
                    StatusDisplay = st.IsPendingOrApplied ? (isKr ? "기록됨" : "Recorded") : (isKr ? "완료" : "Completed"),
                    CanRestore = false,
                    RestoreReferenceId = st.Name
                });
            }

            // 4. Scheduled task backups
            string taskBackupDir = VeloceDataPaths.TaskBackupsDirectory;
            if (Directory.Exists(taskBackupDir))
            {
                foreach (var file in Directory.GetFiles(taskBackupDir, "*.json"))
                {
                    try
                    {
                        var task = JsonSerializer.Deserialize<TaskBackupRecord>(File.ReadAllText(file));
                        if (task == null) continue;
                        entries.Add(new ChangeHistoryEntry
                        {
                            Id = $"task:{task.Path}",
                            TimestampUtc = File.GetLastWriteTimeUtc(file),
                            SourceCategory = isKr ? "예약 작업" : "Scheduled Tasks",
                            TargetName = task.Path,
                            Summary = isKr ? "예약 작업 상태 변경 백업" : "Scheduled task state backup",
                            BeforeValue = task.Enabled ? (isKr ? "활성화" : "Enabled") : (isKr ? "비활성화" : "Disabled"),
                            AfterValue = task.Enabled ? (isKr ? "비활성화" : "Disabled") : (isKr ? "활성화" : "Enabled"),
                            StatusDisplay = isKr ? "백업 보유 (복원 가능)" : "Backed Up (Restorable)",
                            CanRestore = true,
                            RestoreReferenceId = task.Path
                        });
                    }
                    catch { }
                }
            }

            // 5. Debloat removal history
            var debloatHistory = AtomicFileStore.ReadJsonOrDefault<List<DebloatHistoryRecord>>(
                VeloceDataPaths.GetManagementBackupPath("debloat-history.json")) ?? new List<DebloatHistoryRecord>();
            foreach (var app in debloatHistory)
            {
                entries.Add(new ChangeHistoryEntry
                {
                    Id = $"debloat:{app.Id}",
                    TimestampUtc = app.RemovedAtUtc,
                    SourceCategory = isKr ? "앱 제거/복구" : "Debloat",
                    TargetName = app.Name,
                    Summary = app.PackageFullName,
                    BeforeValue = isKr ? "설치됨" : "Installed",
                    AfterValue = app.VerificationState,
                    StatusDisplay = app.VerificationState,
                    CanRestore = !string.IsNullOrWhiteSpace(app.PackageFamilyName),
                    RestoreReferenceId = app.PackageFamilyName
                });
            }

            // 6. System restore points
            foreach (var rp in SystemRestorePointService.ReadHistory())
            {
                entries.Add(new ChangeHistoryEntry
                {
                    Id = $"rp:{rp.Id}",
                    TimestampUtc = rp.CreatedAtUtc,
                    SourceCategory = isKr ? "Windows 복원 지점" : "Restore Point",
                    TargetName = rp.Description,
                    Summary = rp.Message,
                    BeforeValue = "-",
                    AfterValue = rp.Outcome.ToString(),
                    StatusDisplay = rp.Outcome.ToString(),
                    CanRestore = false
                });
            }

            return entries.OrderByDescending(e => e.TimestampUtc).ToArray();
        }
    }
}
