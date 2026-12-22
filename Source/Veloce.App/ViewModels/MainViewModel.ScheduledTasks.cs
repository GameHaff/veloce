using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Veloce.Management;

namespace Veloce.App.ViewModels;

public partial class MainViewModel
{
    private IReadOnlyList<ScheduledTaskInfo> _scheduledTasks = [];
    private bool _readingTasks;
    private bool? _taskManagementElevated;

    public sealed record ScheduledTaskRow(ScheduledTaskInfo Task, string State) { public string Path => Task.Path; }
    public ScheduledTaskRow? SelectedTask { get => field; set { if (SetProperty(ref field, value)) Notify(nameof(CanToggleTask), nameof(CanRestoreTask), nameof(ScheduledTaskDetails)); } }
    public bool CanToggleTask => !_readingTasks && _taskManagementElevated == true && SelectedTask?.Task is { IsProtected: false, HasBackup: false };
    public bool CanRestoreTask => !_readingTasks && _taskManagementElevated == true && SelectedTask?.Task is { IsProtected: false, HasBackup: true };
    public bool IsTaskBrokerUacRequired => _taskManagementElevated == true && !ScheduledTasks.IsElevated();
    public string? ScheduledTaskError { get; private set => SetProperty(ref field, value); }
    public IEnumerable<ScheduledTaskRow> ScheduledTaskRows => _scheduledTasks.Select(t => new ScheduledTaskRow(t, Loc[t.StateKey ?? "Session_Unknown"]));

    public string ScheduledTaskDetails
    {
        get
        {
            if (SelectedTask?.Task is not { } task) return string.Empty;
            var info = string.Format(Loc["Task_Details"], task.LastRun?.ToString("g") ?? Loc["Session_Unknown"],
                task.NextRun?.ToString("g") ?? Loc["Session_Unknown"], task.LastResult?.ToString("X8") ?? Loc["Session_Unknown"]);
            if (task.IsProtected) return info + Environment.NewLine + Loc["Task_Protected"];
            if (_taskManagementElevated == false) return info + Environment.NewLine + Loc["Task_AdminRequired"];
            return !ScheduledTasks.IsElevated() ? info + Environment.NewLine + Loc["Task_BrokerReady"] : info;
        }
    }

    public RelayCommand RefreshScheduledTasksCommand => field ??= new RelayCommand(async _ => await RefreshScheduledTasksAsync());
    public RelayCommand ToggleScheduledTaskCommand => field ??= new RelayCommand(async _ => await ChangeScheduledTaskAsync(restore: false));
    public RelayCommand RestoreScheduledTaskCommand => field ??= new RelayCommand(async _ => await ChangeScheduledTaskAsync(restore: true));

    private void SetReadingTasks(bool value) { _readingTasks = value; Notify(nameof(CanToggleTask), nameof(CanRestoreTask)); }

    private async Task ChangeScheduledTaskAsync(bool restore)
    {
        if (_readingTasks || SelectedTask is not { Task: { IsProtected: false } task }) return;
        SetReadingTasks(true); ScheduledTaskError = null;
        try { if (restore) await ScheduledTasks.RestoreAsync(task.Path); else await ScheduledTasks.SetEnabledAsync(task.Path, !task.Enabled); }
        catch (Exception ex) { ScheduledTaskError = ex.Message; return; }
        finally { SetReadingTasks(false); }
        await RefreshScheduledTasksAsync();
        ReloadRecoveryLedgers();
    }

    private async Task RefreshScheduledTasksAsync()
    {
        if (_readingTasks) return;
        string? previousPath = SelectedTask?.Path;
        SetReadingTasks(true); ScheduledTaskError = null;
        try
        {
            _scheduledTasks = await ScheduledTasks.ReadAsync();
            _taskManagementElevated = ScheduledTasks.CanManageWithBroker();
            Notify(nameof(ScheduledTaskRows), nameof(IsTaskBrokerUacRequired));
            SelectedTask = previousPath == null
                ? null
                : ScheduledTaskRows.FirstOrDefault(r => string.Equals(r.Path, previousPath, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) { ScheduledTaskError = ex.Message; }
        finally { SetReadingTasks(false); }
    }
}
