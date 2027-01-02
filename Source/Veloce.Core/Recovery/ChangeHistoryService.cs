using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.Core.Storage;

namespace Veloce.Core.Recovery;

public sealed class ChangeHistoryService
{
    private readonly SnapshotEngine _snapshotEngine;
    public ChangeHistoryService() : this(new SnapshotEngine()) { }
    public ChangeHistoryService(SnapshotEngine snapshotEngine) => _snapshotEngine = snapshotEngine;

    public IReadOnlyList<ChangeHistoryEntry> GetUnifiedHistory()
    {
        bool kr = LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
        var entries = new List<ChangeHistoryEntry>();

        foreach (var snap in _snapshotEngine.GetAllSnapshots())
        {
            if (snap.Items.Count == 0 && !snap.IsPowerPlanExperiment)
            {
                entries.Add(new ChangeHistoryEntry
                {
                    Id = snap.Id, TimestampUtc = snap.CreatedAt, SourceCategory = snap.GameSession != null ? (kr ? "게임 세션" : "Game Session") : (kr ? "시스템 스냅샷" : "System Snapshot"),
                    TargetName = snap.GameName, Summary = snap.ResultDisplay, BeforeValue = "-", AfterValue = "-", StatusDisplay = snap.ResultDisplay,
                    CanRestore = snap.CanRetry && snap.Items.Any(i => i.NeedsRestore), RestoreReferenceId = snap.Id
                });
                continue;
            }
            foreach (var item in snap.Items)
                entries.Add(new ChangeHistoryEntry
                {
                    Id = $"{snap.Id}:{item.Category}:{item.TargetName}", TimestampUtc = snap.CreatedAt, SourceCategory = snap.GameSession != null ? (kr ? "세션 부스트" : "Session Boost") : (kr ? "영구 트윅" : "Persistent Tweak"),
                    TargetName = $"{snap.GameName} · {item.Category} ({item.TargetName})", Summary = snap.ResultDisplay,
                    BeforeValue = string.IsNullOrEmpty(item.BeforeValue) ? (kr ? "(없음)" : "(Absent)") : item.BeforeValue, AfterValue = item.AfterActualValue ?? item.TargetValue,
                    StatusDisplay = item.RestoreDisplay, CanRestore = item.NeedsRestore, RestoreReferenceId = snap.Id
                });
        }

        foreach (var svc in SafeReadList<ServiceBackupRecord>(VeloceDataPaths.GetManagementBackupPath("services.json")))
            entries.Add(new ChangeHistoryEntry
            {
                Id = $"svc:{svc.ServiceName}", TimestampUtc = svc.ChangedAtUtc, SourceCategory = kr ? "서비스 관리" : "Services",
                TargetName = $"{svc.DisplayName} ({svc.ServiceName})", Summary = kr ? "시작 유형 수동 전환 및 중지" : "Switched to Manual and stopped",
                BeforeValue = $"{svc.OriginalStartType} / {svc.OriginalStatus}", AfterValue = $"{svc.ObservedStartType ?? svc.TargetStartType} / {svc.ObservedStatus ?? svc.TargetStatus}",
                StatusDisplay = kr ? "백업 보유 (복원 가능)" : "Backed Up (Restorable)", CanRestore = true, RestoreReferenceId = svc.ServiceName
            });

        foreach (var st in SafeReadList<StartupBackupRecord>(VeloceDataPaths.GetManagementBackupPath("startup.json")))
            entries.Add(new ChangeHistoryEntry
            {
                Id = $"startup:{st.Name}:{st.Use32BitView}", TimestampUtc = st.ChangedAtUtc, SourceCategory = kr ? "시작프로그램" : "Startup",
                TargetName = st.Name, Summary = st.Location, BeforeValue = st.OriginalValue, AfterValue = st.TargetEnabled ? (kr ? "활성화" : "Enabled") : (kr ? "비활성화" : "Disabled"),
                StatusDisplay = st.IsPendingOrApplied ? (kr ? "기록됨" : "Recorded") : (kr ? "완료" : "Completed"), CanRestore = false, RestoreReferenceId = st.Name
            });

        if (Directory.Exists(VeloceDataPaths.TaskBackupsDirectory))
        {
            foreach (var file in Directory.GetFiles(VeloceDataPaths.TaskBackupsDirectory, "*.json"))
            {
                try
                {
                    if (AtomicFileStore.ReadJsonOrDefault<TaskBackupRecord>(file) is not { } task) continue;
                    entries.Add(new ChangeHistoryEntry
                    {
                        Id = $"task:{task.Path}", TimestampUtc = File.GetLastWriteTimeUtc(file), SourceCategory = kr ? "예약 작업" : "Scheduled Tasks",
                        TargetName = task.Path, Summary = kr ? "예약 작업 상태 변경 백업" : "Scheduled task state backup",
                        BeforeValue = task.Enabled ? (kr ? "활성화" : "Enabled") : (kr ? "비활성화" : "Disabled"),
                        AfterValue = task.Enabled ? (kr ? "비활성화" : "Disabled") : (kr ? "활성화" : "Enabled"),
                        StatusDisplay = kr ? "백업 보유 (복원 가능)" : "Backed Up (Restorable)", CanRestore = true, RestoreReferenceId = task.Path
                    });
                }
                catch (Exception ex) { Veloce.Core.Logging.Logger.Warning($"Failed to read scheduled task backup [{file}]: {ex.Message}", "ChangeHistory"); }
            }
        }

        foreach (var app in SafeReadList<DebloatHistoryRecord>(VeloceDataPaths.GetManagementBackupPath("debloat-history.json")))
            entries.Add(new ChangeHistoryEntry
            {
                Id = $"debloat:{app.Id}", TimestampUtc = app.RemovedAtUtc, SourceCategory = kr ? "앱 제거/복구" : "Debloat", TargetName = app.Name, Summary = app.PackageFullName,
                BeforeValue = kr ? "설치됨" : "Installed", AfterValue = app.VerificationState, StatusDisplay = app.VerificationState, CanRestore = !string.IsNullOrWhiteSpace(app.PackageFamilyName), RestoreReferenceId = app.PackageFamilyName
            });

        foreach (var rp in SystemRestorePointService.ReadHistory())
            entries.Add(new ChangeHistoryEntry { Id = $"rp:{rp.Id}", TimestampUtc = rp.CreatedAtUtc, SourceCategory = kr ? "Windows 복원 지점" : "Restore Point", TargetName = rp.Description, Summary = rp.Message, BeforeValue = "-", AfterValue = rp.Outcome.ToString(), StatusDisplay = rp.Outcome.ToString(), CanRestore = false });

        return entries.OrderByDescending(e => e.TimestampUtc).ToArray();
    }

    private static List<T> SafeReadList<T>(string path) where T : class
    {
        try { return (AtomicFileStore.ReadJsonOrDefault<List<T>>(path) ?? []).Where(x => x != null).ToList(); }
        catch (Exception ex) { Veloce.Core.Logging.Logger.Warning($"Failed to read change history file [{path}]: {ex.Message}", "ChangeHistory"); return []; }
    }
}
