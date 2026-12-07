using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Veloce.Management;

namespace Veloce.App.ViewModels;

public partial class MainViewModel
{
    private IReadOnlyList<ScheduledTaskInfo> _scheduledTasks = Array.Empty<ScheduledTaskInfo>();
    private bool _readingTasks;
    private string? _scheduledTaskError;
    private ScheduledTaskRow? _selectedTask;
    private bool? _taskManagementElevated;
    public sealed record ScheduledTaskRow(ScheduledTaskInfo Task, string State)
    {
        public string Path => Task.Path;
    }
    public ScheduledTaskRow? SelectedTask
    {
        get => _selectedTask;
        set
        {
            if (!SetProperty(ref _selectedTask, value)) return;
            OnPropertyChanged(nameof(CanToggleTask));
            OnPropertyChanged(nameof(CanRestoreTask));
            OnPropertyChanged(nameof(ScheduledTaskDetails));
        }
    }
    public bool CanToggleTask => _taskManagementElevated == true && SelectedTask?.Task is { IsProtected: false, HasBackup: false };
    public bool CanRestoreTask => _taskManagementElevated == true && SelectedTask?.Task is { IsProtected: false, HasBackup: true };
    public bool IsTaskBrokerUacRequired => _taskManagementElevated == true && !ScheduledTasks.IsElevated();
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
    public IEnumerable<ScheduledTaskRow> ScheduledTaskRows => _scheduledTasks.Select(task => new ScheduledTaskRow(
        task, Loc[task.StateKey ?? "Session_Unknown"]));
    public string? ScheduledTaskError => _scheduledTaskError;
    private RelayCommand? _refreshScheduledTasksCommand;
    public RelayCommand RefreshScheduledTasksCommand => _refreshScheduledTasksCommand ??= new RelayCommand(async _ => await RefreshScheduledTasksAsync());

    private RelayCommand? _toggleScheduledTaskCommand;
    public RelayCommand ToggleScheduledTaskCommand => _toggleScheduledTaskCommand ??= new RelayCommand(async _ => await ChangeScheduledTaskAsync(restore: false));

    private RelayCommand? _restoreScheduledTaskCommand;
    public RelayCommand RestoreScheduledTaskCommand => _restoreScheduledTaskCommand ??= new RelayCommand(async _ => await ChangeScheduledTaskAsync(restore: true));

    private async Task ChangeScheduledTaskAsync(bool restore)
    {
        if (_readingTasks || SelectedTask is not { Task: { IsProtected: false } task }) return;
        _readingTasks = true;
        _scheduledTaskError = null;
        OnPropertyChanged(nameof(ScheduledTaskError));
        try
        {
            if (restore) await ScheduledTasks.RestoreAsync(task.Path);
            else await ScheduledTasks.SetEnabledAsync(task.Path, !task.Enabled);
        }
        catch (Exception ex)
        {
            _scheduledTaskError = ex.Message;
            OnPropertyChanged(nameof(ScheduledTaskError));
            return;
        }
        finally { _readingTasks = false; }
        await RefreshScheduledTasksAsync();
        ReloadRecoveryLedgers();
    }

    private async Task RefreshScheduledTasksAsync()
    {
        if (_readingTasks) return;
        _readingTasks = true;
        _scheduledTaskError = null;
        OnPropertyChanged(nameof(ScheduledTaskError));
        try
        {
            _scheduledTasks = await ScheduledTasks.ReadAsync();
            _taskManagementElevated = ScheduledTasks.CanManageWithBroker();
            SelectedTask = null;
            OnPropertyChanged(nameof(ScheduledTaskRows));
            OnPropertyChanged(nameof(IsTaskBrokerUacRequired));
        }
        catch (Exception ex)
        {
            _scheduledTaskError = ex.Message;
            OnPropertyChanged(nameof(ScheduledTaskError));
        }
        finally { _readingTasks = false; }
    }
}
