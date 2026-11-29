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
        }
    }
    public bool CanToggleTask => SelectedTask?.Task is { IsProtected: false, HasBackup: false };
    public bool CanRestoreTask => SelectedTask?.Task is { IsProtected: false, HasBackup: true };
    public IEnumerable<ScheduledTaskRow> ScheduledTaskRows => _scheduledTasks.Select(task => new ScheduledTaskRow(
        task, Loc[task.StateKey ?? "Session_Unknown"]));
    public string? ScheduledTaskError => _scheduledTaskError;
    public RelayCommand RefreshScheduledTasksCommand => new(async _ => await RefreshScheduledTasksAsync());

    public RelayCommand ToggleScheduledTaskCommand => new(async _ => await ChangeScheduledTaskAsync(restore: false));
    public RelayCommand RestoreScheduledTaskCommand => new(async _ => await ChangeScheduledTaskAsync(restore: true));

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
            SelectedTask = null;
            OnPropertyChanged(nameof(ScheduledTaskRows));
        }
        catch (Exception ex)
        {
            _scheduledTaskError = ex.Message;
            OnPropertyChanged(nameof(ScheduledTaskError));
        }
        finally { _readingTasks = false; }
    }
}
