using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Veloce.Management;

namespace Veloce.App.ViewModels;

public partial class MainViewModel
{
    private IReadOnlyList<ScheduledTaskInfo> _scheduledTasks = [];
    private IReadOnlyList<ScheduledTaskInfo>? _cachedTaskSource;
    private string? _cachedTaskLanguage;
    private ScheduledTaskRow[] _cachedScheduledTaskRows = [];
    private int _readingTasks;
    private bool _hasLoadedScheduledTasks;
    private bool? _taskManagementElevated;

    private bool IsReadingTasks => Volatile.Read(ref _readingTasks) != 0;
    public bool IsReadingScheduledTasks => IsReadingTasks;
    public bool IsScheduledTasksEmpty => !IsReadingTasks && _hasLoadedScheduledTasks && _scheduledTasks.Count == 0 && string.IsNullOrEmpty(ScheduledTaskError);
    public bool IsScheduledTasksReadyToLoad => !IsReadingTasks && !_hasLoadedScheduledTasks && _scheduledTasks.Count == 0 && string.IsNullOrEmpty(ScheduledTaskError);

    public sealed record ScheduledTaskRow(ScheduledTaskInfo Task, string State) { public string Path => Task.Path; }
    public ScheduledTaskRow? SelectedTask
    {
        get => field;
        set
        {
            if (SetProperty(ref field, value))
            {
                Notify(nameof(CanToggleTask), nameof(CanRestoreTask), nameof(ScheduledTaskDetails));
                RunOnUI(CommandManager.InvalidateRequerySuggested);
            }
        }
    }
    public bool CanToggleTask => !IsReadingTasks && _taskManagementElevated == true && SelectedTask?.Task is { IsProtected: false, HasBackup: false };
    public bool CanRestoreTask => !IsReadingTasks && _taskManagementElevated == true && SelectedTask?.Task is { IsProtected: false, HasBackup: true };
    public bool IsTaskBrokerUacRequired => _taskManagementElevated == true && !ScheduledTasks.IsElevated();
    public string? ScheduledTaskError { get; private set { if (SetProperty(ref field, value)) Notify(nameof(IsScheduledTasksEmpty), nameof(IsScheduledTasksReadyToLoad)); } }

    public IEnumerable<ScheduledTaskRow> ScheduledTaskRows
    {
        get
        {
            var source = _scheduledTasks;
            var lang = Loc.CurrentLanguage;
            if (!ReferenceEquals(_cachedTaskSource, source) || !string.Equals(_cachedTaskLanguage, lang, StringComparison.OrdinalIgnoreCase))
            {
                _cachedScheduledTaskRows = source.Select(t => new ScheduledTaskRow(t, Loc[t.StateKey ?? "Session_Unknown"])).ToArray();
                _cachedTaskSource = source;
                _cachedTaskLanguage = lang;
            }
            return _cachedScheduledTaskRows;
        }
    }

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

    public RelayCommand RefreshScheduledTasksCommand => field ??= new RelayCommand(async _ => await RefreshScheduledTasksAsync(), _ => !IsReadingTasks);
    public RelayCommand ToggleScheduledTaskCommand => field ??= new RelayCommand(async _ => await ChangeScheduledTaskAsync(restore: false), _ => CanToggleTask);
    public RelayCommand RestoreScheduledTaskCommand => field ??= new RelayCommand(async _ => await ChangeScheduledTaskAsync(restore: true), _ => CanRestoreTask);

    private void NotifyReadingTasksChanged()
    {
        Notify(nameof(CanToggleTask), nameof(CanRestoreTask), nameof(IsReadingScheduledTasks), nameof(IsScheduledTasksEmpty), nameof(IsScheduledTasksReadyToLoad));
        RunOnUI(CommandManager.InvalidateRequerySuggested);
    }

    private async Task ChangeScheduledTaskAsync(bool restore)
    {
        if (SelectedTask is not { Task: { IsProtected: false } task }) return;
        if (Interlocked.CompareExchange(ref _readingTasks, 1, 0) != 0) return;
        NotifyReadingTasksChanged();
        RunOnUI(() => ScheduledTaskError = null);
        try
        {
            if (restore) await ScheduledTasks.RestoreAsync(task.Path).ConfigureAwait(false);
            else await ScheduledTasks.SetEnabledAsync(task.Path, !task.Enabled).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            RunOnUI(() => ScheduledTaskError = ex.Message);
            return;
        }
        finally
        {
            Interlocked.Exchange(ref _readingTasks, 0);
            NotifyReadingTasksChanged();
        }
        await RefreshScheduledTasksAsync().ConfigureAwait(false);
        ReloadRecoveryLedgers();
    }

    internal async Task RefreshScheduledTasksAsync()
    {
        if (Interlocked.CompareExchange(ref _readingTasks, 1, 0) != 0) return;
        string? previousPath = SelectedTask?.Path;
        NotifyReadingTasksChanged();
        RunOnUI(() => ScheduledTaskError = null);
        try
        {
            var tasks = await ScheduledTasks.ReadAsync().ConfigureAwait(false);
            var canManage = ScheduledTasks.CanManageWithBroker();
            RunOnUI(() =>
            {
                _scheduledTasks = tasks;
                _cachedTaskSource = null;
                _taskManagementElevated = canManage;
                _hasLoadedScheduledTasks = true;
                var rows = ScheduledTaskRows;
                Notify(nameof(ScheduledTaskRows), nameof(IsTaskBrokerUacRequired), nameof(IsScheduledTasksEmpty), nameof(IsScheduledTasksReadyToLoad));
                SelectedTask = previousPath == null
                    ? null
                    : rows.FirstOrDefault(r => string.Equals(r.Path, previousPath, StringComparison.OrdinalIgnoreCase));
            });
        }
        catch (Exception ex) { RunOnUI(() => ScheduledTaskError = ex.Message); }
        finally
        {
            Interlocked.Exchange(ref _readingTasks, 0);
            NotifyReadingTasksChanged();
        }
    }
}
