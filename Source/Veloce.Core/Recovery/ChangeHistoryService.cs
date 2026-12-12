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
        var loc = LocalizationManager.Instance;
        var entries = new List<ChangeHistoryEntry>();

        foreach (var snap in _snapshotEngine.GetAllSnapshots())
        {
            if (snap.Items.Count == 0 && !snap.IsPowerPlanExperiment)
            {
                entries.Add(new ChangeHistoryEntry
                {
                    Id = snap.Id, TimestampUtc = snap.CreatedAt, SourceCategory = snap.GameSession != null ? loc["History_GameSession"] : loc["History_SystemSnapshot"],
                    TargetName = snap.GameName, Summary = snap.ResultDisplay, BeforeValue = "-", AfterValue = "-", StatusDisplay = snap.ResultDisplay,
                    CanRestore = snap.CanRetry && snap.Items.Any(i => i.NeedsRestore), RestoreReferenceId = snap.Id
                });
                continue;
            }
            foreach (var item in snap.Items)
                entries.Add(new ChangeHistoryEntry
                {
                    Id = $"{snap.Id}:{item.Category}:{item.TargetName}", TimestampUtc = snap.CreatedAt, SourceCategory = snap.GameSession != null ? loc["History_SessionBoost"] : loc["History_PersistentTweak"],
                    TargetName = $"{snap.GameName} · {item.Category} ({item.TargetName})", Summary = snap.ResultDisplay,
                    BeforeValue = string.IsNullOrEmpty(item.BeforeValue) ? loc["History_Absent"] : item.BeforeValue, AfterValue = item.AfterActualValue ?? item.TargetValue,
                    StatusDisplay = item.RestoreDisplay, CanRestore = item.NeedsRestore, RestoreReferenceId = snap.Id
                });
        }

        foreach (var svc in AtomicFileStore.ReadJsonOrDefault<List<ServiceBackupRecord>>(VeloceDataPaths.GetManagementBackupPath("services.json")) ?? [])
            entries.Add(new ChangeHistoryEntry
            {
                Id = $"svc:{svc.ServiceName}", TimestampUtc = svc.ChangedAtUtc, SourceCategory = loc["History_Services"],
                TargetName = $"{svc.DisplayName} ({svc.ServiceName})", Summary = loc["History_ServiceSummary"],
                BeforeValue = $"{svc.OriginalStartType} / {svc.OriginalStatus}", AfterValue = $"{svc.ObservedStartType ?? svc.TargetStartType} / {svc.ObservedStatus ?? svc.TargetStatus}",
                StatusDisplay = loc["History_BackedUp"], CanRestore = true, RestoreReferenceId = svc.ServiceName
            });

        foreach (var st in AtomicFileStore.ReadJsonOrDefault<List<StartupBackupRecord>>(VeloceDataPaths.GetManagementBackupPath("startup.json")) ?? [])
            entries.Add(new ChangeHistoryEntry
            {
                Id = $"startup:{st.Name}:{st.Use32BitView}", TimestampUtc = st.ChangedAtUtc, SourceCategory = loc["History_Startup"],
                TargetName = st.Name, Summary = st.Location, BeforeValue = st.OriginalValue, AfterValue = st.TargetEnabled ? loc["History_Enabled"] : loc["History_Disabled"],
                StatusDisplay = st.IsPendingOrApplied ? loc["History_Recorded"] : loc["History_Completed"], CanRestore = false, RestoreReferenceId = st.Name
            });

        if (Directory.Exists(VeloceDataPaths.TaskBackupsDirectory))
        {
            foreach (var file in Directory.GetFiles(VeloceDataPaths.TaskBackupsDirectory, "*.json"))
            {
                try
                {
                    if (JsonSerializer.Deserialize<TaskBackupRecord>(File.ReadAllText(file)) is not { } task) continue;
                    entries.Add(new ChangeHistoryEntry
                    {
                        Id = $"task:{task.Path}", TimestampUtc = File.GetLastWriteTimeUtc(file), SourceCategory = loc["History_ScheduledTasks"],
                        TargetName = task.Path, Summary = loc["History_TaskSummary"],
                        BeforeValue = task.Enabled ? loc["History_Enabled"] : loc["History_Disabled"],
                        AfterValue = task.Enabled ? loc["History_Disabled"] : loc["History_Enabled"],
                        StatusDisplay = loc["History_BackedUp"], CanRestore = true, RestoreReferenceId = task.Path
                    });
                }
                catch { }
            }
        }

        foreach (var app in AtomicFileStore.ReadJsonOrDefault<List<DebloatHistoryRecord>>(VeloceDataPaths.GetManagementBackupPath("debloat-history.json")) ?? [])
            entries.Add(new ChangeHistoryEntry
            {
                Id = $"debloat:{app.Id}", TimestampUtc = app.RemovedAtUtc, SourceCategory = loc["History_Debloat"], TargetName = app.Name, Summary = app.PackageFullName,
                BeforeValue = loc["History_Installed"], AfterValue = app.VerificationState, StatusDisplay = app.VerificationState, CanRestore = !string.IsNullOrWhiteSpace(app.PackageFamilyName), RestoreReferenceId = app.PackageFamilyName
            });

        foreach (var rp in RestorePointHistory.Read())
            entries.Add(new ChangeHistoryEntry { Id = $"rp:{rp.Id}", TimestampUtc = rp.CreatedAtUtc, SourceCategory = loc["History_RestorePoint"], TargetName = rp.Description, Summary = rp.Message, BeforeValue = "-", AfterValue = rp.Outcome.ToString(), StatusDisplay = rp.Outcome.ToString(), CanRestore = false });

        return entries.OrderByDescending(e => e.TimestampUtc).ToArray();
    }
}
