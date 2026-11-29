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
    public sealed record ScheduledTaskRow(string Path, string State);
    public IEnumerable<ScheduledTaskRow> ScheduledTaskRows => _scheduledTasks.Select(task => new ScheduledTaskRow(
        task.Path, Loc[task.StateKey ?? "Session_Unknown"]));
    public string? ScheduledTaskError => _scheduledTaskError;
    public RelayCommand RefreshScheduledTasksCommand => new(async _ => await RefreshScheduledTasksAsync());

    private async Task RefreshScheduledTasksAsync()
    {
        if (_readingTasks) return;
        _readingTasks = true;
        _scheduledTaskError = null;
        OnPropertyChanged(nameof(ScheduledTaskError));
        try
        {
            _scheduledTasks = await ScheduledTasks.ReadAsync();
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
