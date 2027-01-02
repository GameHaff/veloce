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
    public sealed record TaskSortOption(string Key, string Label);

    private IReadOnlyList<ScheduledTaskInfo> _scheduledTasks = [];
    private IReadOnlyList<ScheduledTaskInfo>? _cachedTaskSource;
    private string? _cachedTaskLanguage;
    private string? _cachedTaskQuery;
    private string? _cachedTaskFilter;
    private string? _cachedTaskSort;
    private ScheduledTaskRow[] _cachedScheduledTaskRows = [];
    private int _readingTasks;
    private bool _hasLoadedScheduledTasks;
    private bool? _taskManagementElevated;

    private bool IsReadingTasks => Volatile.Read(ref _readingTasks) != 0;
    public bool IsReadingScheduledTasks => IsReadingTasks;
    public bool IsScheduledTasksEmpty => !IsReadingTasks && _hasLoadedScheduledTasks && _scheduledTasks.Count == 0 && string.IsNullOrEmpty(ScheduledTaskError);
    public bool IsScheduledTasksReadyToLoad => !IsReadingTasks && !_hasLoadedScheduledTasks && _scheduledTasks.Count == 0 && string.IsNullOrEmpty(ScheduledTaskError);
    public bool IsScheduledTasksFilteredEmpty => !IsReadingTasks && _hasLoadedScheduledTasks && _scheduledTasks.Count > 0 && !ScheduledTaskRows.Any() && string.IsNullOrEmpty(ScheduledTaskError);
    public string ScheduledTasksCountText => _hasLoadedScheduledTasks
        ? string.Format(Loc["Task_CountFormat"], ScheduledTaskRows.Count(), _scheduledTasks.Count)
        : string.Empty;

    public string ScheduledTasksSearchQuery
    {
        get => field;
        set
        {
            if (SetProperty(ref field, value ?? string.Empty))
                RefreshScheduledTasksProjection();
        }
    } = string.Empty;

    public string ScheduledTasksFilter
    {
        get => field;
        set
        {
            string normalized = value switch
            {
                "Manageable" or "Enabled" or "Disabled" or "Protected" or "BackedUp" => value,
                _ => "All"
            };
            if (SetProperty(ref field, normalized))
                RefreshScheduledTasksProjection();
        }
    } = "All";

    public string ScheduledTasksSortOrder
    {
        get => field;
        set
        {
            string normalized = value switch
            {
                "PathAsc" or "PathDesc" or "State" or "LastRunDesc" or "NextRunAsc" => value,
                _ => "ManageableFirst"
            };
            if (SetProperty(ref field, normalized))
                RefreshScheduledTasksProjection();
        }
    } = "ManageableFirst";

    public IReadOnlyList<TaskSortOption> ScheduledTasksSortOptions =>
    [
        new("ManageableFirst", Loc["Task_Sort_ManageableFirst"]),
        new("PathAsc", Loc["Task_Sort_PathAsc"]),
        new("PathDesc", Loc["Task_Sort_PathDesc"]),
        new("State", Loc["Task_Sort_State"]),
        new("LastRunDesc", Loc["Task_Sort_LastRunDesc"]),
        new("NextRunAsc", Loc["Task_Sort_NextRunAsc"])
    ];

    public sealed record ScheduledTaskRow(ScheduledTaskInfo Task, string State)
    {
        public string Path => Task.Path;
        public bool IsProtected => Task.IsProtected;
        public bool HasBackup => Task.HasBackup;
    }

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
    public string? ScheduledTaskError { get; private set { if (SetProperty(ref field, value)) Notify(nameof(IsScheduledTasksEmpty), nameof(IsScheduledTasksReadyToLoad), nameof(IsScheduledTasksFilteredEmpty)); } }

    public IEnumerable<ScheduledTaskRow> ScheduledTaskRows
    {
        get
        {
            var source = _scheduledTasks;
            var lang = Loc.CurrentLanguage;
            var query = ScheduledTasksSearchQuery;
            var filter = ScheduledTasksFilter;
            var sort = ScheduledTasksSortOrder;
            if (!ReferenceEquals(_cachedTaskSource, source)
                || !string.Equals(_cachedTaskLanguage, lang, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(_cachedTaskQuery, query, StringComparison.Ordinal)
                || !string.Equals(_cachedTaskFilter, filter, StringComparison.Ordinal)
                || !string.Equals(_cachedTaskSort, sort, StringComparison.Ordinal))
            {
                string trimmed = query?.Trim() ?? string.Empty;
                IEnumerable<ScheduledTaskRow> rows = source
                    .Where(t => filter switch
                    {
                        "Manageable" => !t.IsProtected,
                        "Enabled" => t.Enabled,
                        "Disabled" => !t.Enabled,
                        "Protected" => t.IsProtected,
                        "BackedUp" => t.HasBackup,
                        _ => true
                    })
                    .Select(t => new ScheduledTaskRow(t, Loc[t.StateKey ?? "Session_Unknown"]));

                if (trimmed.Length > 0)
                {
                    rows = rows.Where(r =>
                        r.Path.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
                        || r.State.Contains(trimmed, StringComparison.CurrentCultureIgnoreCase));
                }

                rows = sort switch
                {
                    "PathAsc" => rows.OrderBy(r => r.Path, StringComparer.OrdinalIgnoreCase),
                    "PathDesc" => rows.OrderByDescending(r => r.Path, StringComparer.OrdinalIgnoreCase),
                    "State" => rows.OrderBy(r => r.State, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Path, StringComparer.OrdinalIgnoreCase),
                    "LastRunDesc" => rows.OrderByDescending(r => r.Task.LastRun.HasValue).ThenByDescending(r => r.Task.LastRun).ThenBy(r => r.Path, StringComparer.OrdinalIgnoreCase),
                    "NextRunAsc" => rows.OrderByDescending(r => r.Task.NextRun.HasValue).ThenBy(r => r.Task.NextRun).ThenBy(r => r.Path, StringComparer.OrdinalIgnoreCase),
                    _ => rows.OrderBy(r => r.Task.IsProtected).ThenBy(r => r.Path, StringComparer.OrdinalIgnoreCase)
                };

                _cachedScheduledTaskRows = rows.ToArray();
                _cachedTaskSource = source;
                _cachedTaskLanguage = lang;
                _cachedTaskQuery = query;
                _cachedTaskFilter = filter;
                _cachedTaskSort = sort;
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
    public RelayCommand SetScheduledTasksFilterCommand => field ??= new RelayCommand(p => ScheduledTasksFilter = p?.ToString() ?? "All");

    internal void SetScheduledTasksForTest(IReadOnlyList<ScheduledTaskInfo> tasks)
    {
        _scheduledTasks = tasks ?? [];
        _cachedTaskSource = null;
        _hasLoadedScheduledTasks = true;
        RefreshScheduledTasksProjection();
    }

    private void RefreshScheduledTasksProjection()
    {
        string? previousPath = SelectedTask?.Path;
        _cachedTaskSource = null;
        var rows = ScheduledTaskRows;
        Notify(nameof(ScheduledTaskRows), nameof(ScheduledTasksCountText), nameof(IsScheduledTasksEmpty), nameof(IsScheduledTasksReadyToLoad), nameof(IsScheduledTasksFilteredEmpty));
        if (previousPath != null)
        {
            var match = rows.FirstOrDefault(r => string.Equals(r.Path, previousPath, StringComparison.OrdinalIgnoreCase));
            if (match == null) SelectedTask = null;
            else if (!ReferenceEquals(SelectedTask, match)) SelectedTask = match;
        }
    }

    private void NotifyReadingTasksChanged()
    {
        Notify(nameof(CanToggleTask), nameof(CanRestoreTask), nameof(IsReadingScheduledTasks), nameof(IsScheduledTasksEmpty), nameof(IsScheduledTasksReadyToLoad), nameof(IsScheduledTasksFilteredEmpty));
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
                Notify(nameof(ScheduledTaskRows), nameof(ScheduledTasksCountText), nameof(IsTaskBrokerUacRequired), nameof(IsScheduledTasksEmpty), nameof(IsScheduledTasksReadyToLoad), nameof(IsScheduledTasksFilteredEmpty));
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
