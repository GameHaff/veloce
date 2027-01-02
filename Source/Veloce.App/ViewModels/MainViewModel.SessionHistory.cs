using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.Performance;

namespace Veloce.App.ViewModels;

public partial class MainViewModel
{
    public sealed record SessionHistoryRow(SnapshotRecord Snapshot, string GameName, string Date, string Duration, string Settings, string Recovery, string Performance);
    public sealed record SessionHistoryLabels(string Title, string Snapshots, string Search, string Filter, string Empty, string Loading, string Changes, string Duration, string ViewConflicts, string BackToHistory);
    public sealed record SessionHistoryFilterOption(string Id, string Label);

    private static readonly SessionHistoryLabels KoreanHistoryLabels = new("게임 세션 이력", "스냅샷 목록", "게임 검색", "세션 필터", "조건에 맞는 종료된 게임 세션이 없습니다.", "성능 측정 기록을 불러오는 중…", "변경한 설정 {0}개", "플레이 {0}", "복원 충돌 보기", "세션 이력으로 돌아가기");
    private static readonly SessionHistoryLabels EnglishHistoryLabels = new("Game session history", "Snapshots", "Search games", "Filter sessions", "No completed game sessions match.", "Loading performance measurements…", "Settings changed · {0}", "Played {0}", "View restore conflicts", "Back to session history");

    private bool _sessionHistorySelected;
    private Dictionary<string, SessionPerformanceSummary> _historyPerformance = new(StringComparer.Ordinal);
    private CancellationTokenSource? _historyLoad;

    private bool IsKoreanHistory => Loc.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
    public SessionHistoryLabels HistoryLabels => IsKoreanHistory ? KoreanHistoryLabels : EnglishHistoryLabels;
    public string SessionHistoryHeader => _snapshotActiveSubTab == "History" ? HistoryLabels.Title : Loc["Snapshots_Title"];
    public string SessionDetailsBackLabel => _snapshotActiveSubTab == "History" ? HistoryLabels.BackToHistory : Loc["Session_AllSnapshots"];

    public string SessionHistoryQuery { get; set { if (SetProperty(ref field, value)) NotifySessionHistoryRows(); } } = string.Empty;
    public string SessionHistoryFilter
    {
        get => field;
        set { if (value != null && SetProperty(ref field, value)) { NotifySessionHistoryRows(); OnPropertyChanged(nameof(SessionHistoryEmptyMessage)); } }
    } = "All";

    public IReadOnlyList<SessionHistoryFilterOption> SessionHistoryFilterOptions => IsKoreanHistory
        ? [new("All", "모든 세션"), new("Failed", "복원 실패 또는 복구 필요"), new("Measured", "성능 측정 기록 있음")]
        : [new("All", "All sessions"), new("Failed", "Restore failed or needs recovery"), new("Measured", "With performance measurements")];

    public IReadOnlyList<SessionHistoryRow> SessionHistoryRows { get; private set; } = [];
    public bool IsSessionHistoryEmpty => SessionHistoryRows.Count == 0;
    public string SessionHistoryEmptyMessage => SessionHistoryFilter == "Measured" && _historyLoad != null ? HistoryLabels.Loading : HistoryLabels.Empty;

    public RelayCommand ShowSessionHistoryCommand => field ??= new RelayCommand(_ => { _sessionHistorySelected = true; _snapshotActiveSubTab = "History"; RefreshSessionHistory(); });
    public RelayCommand ShowRawSnapshotsCommand => field ??= new RelayCommand(_ => { _sessionHistorySelected = false; _snapshotActiveSubTab = "Raw"; RefreshSessionHistory(); });
    public RelayCommand<string> OpenHistorySessionCommand => field ??= new RelayCommand<string>(id => { if (id != null) SetSessionDetails(id); });

    private void CancelSessionHistoryLoad() => TryIgnore(() => _historyLoad?.Cancel());

    private void RefreshSessionHistory()
    {
        NotifySnapshotSubTabsChanged();
        Notify(nameof(SessionHistoryHeader), nameof(SessionDetailsBackLabel), nameof(HistoryLabels), nameof(SessionHistoryEmptyMessage), nameof(SessionHistoryFilterOptions), nameof(SessionHistoryFilter));
        CancelSessionHistoryLoad();
        if (!_sessionHistorySelected || CurrentView != "Snapshots") { _historyPerformance = new(StringComparer.Ordinal); UpdateSessionHistoryRows([]); return; }
        if (!IsShowingSessionHistory) return;
        NotifySessionHistoryRows();
        SnapshotRecord[] snapshotCopy;
        lock (_snapshotsLock) snapshotCopy = [.. Snapshots];
        var ids = snapshotCopy.Where(s => s.GameSession?.EndedAt != null).Select(s => s.GameSession!.Id).Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length != 0) _ = LoadHistoryPerformanceAsync(ids);
    }

    private async Task LoadHistoryPerformanceAsync(string[] ids)
    {
        using var source = new CancellationTokenSource();
        _historyLoad = source;
        OnPropertyChanged(nameof(SessionHistoryEmptyMessage));
        try
        {
            var summaries = await Task.Run(() =>
            {
                var results = new Dictionary<string, SessionPerformanceSummary>(StringComparer.Ordinal);
                foreach (var id in ids)
                {
                    source.Token.ThrowIfCancellationRequested();
                    try { if (_frameCaptureStore.ReadSummary(id) is { Statistics: not null } s) results[id] = s; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
                }
                return results;
            }, source.Token).ConfigureAwait(false);
            if (source.IsCancellationRequested || _disposed || IsShuttingDown) return;
            PostToUI(() =>
            {
                if (source.IsCancellationRequested || _disposed || IsShuttingDown) return;
                _historyPerformance = summaries;
                NotifySessionHistoryRows();
            });
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        finally
        {
            PostToUI(() =>
            {
                if (ReferenceEquals(_historyLoad, source))
                {
                    _historyLoad = null;
                    OnPropertyChanged(nameof(SessionHistoryEmptyMessage));
                }
            });
        }
    }

    private void NotifySessionHistoryRows()
    {
        if (!IsShowingSessionHistory || CurrentView != "Snapshots") return;
        SnapshotRecord[] snapshotCopy;
        lock (_snapshotsLock) snapshotCopy = [.. Snapshots];
        UpdateSessionHistoryRows(BuildHistoryRows(snapshotCopy, _historyPerformance, SessionHistoryQuery, SessionHistoryFilter));
    }

    private void UpdateSessionHistoryRows(IReadOnlyList<SessionHistoryRow> rows)
    {
        if (SessionHistoryRows.Count == 0 && rows.Count == 0) return;
        SessionHistoryRows = rows;
        Notify(nameof(SessionHistoryRows), nameof(IsSessionHistoryEmpty));
    }

    internal IReadOnlyList<SessionHistoryRow> BuildHistoryRows(IEnumerable<SnapshotRecord> snapshots, IReadOnlyDictionary<string, SessionPerformanceSummary> performance, string query, string filter)
    {
        query = query?.Trim() ?? string.Empty;
        var culture = CultureInfo.GetCultureInfo(IsKoreanHistory ? "ko-KR" : "en-US");
        var labels = HistoryLabels;
        return snapshots.Where(s => s.GameSession?.EndedAt != null &&
                (culture.CompareInfo.IndexOf(s.GameName ?? string.Empty, query, CompareOptions.IgnoreCase) >= 0 || s.ProcessName?.Contains(query, StringComparison.OrdinalIgnoreCase) == true))
            .Where(s => filter switch { "Failed" => s.RecoveryRequired || s.Items.Any(i => i.RestoreStatus == OptimizerStatus.Failed), "Measured" => performance.ContainsKey(s.GameSession!.Id ?? string.Empty), _ => true })
            .OrderByDescending(s => s.GameSession!.EndedAt)
            .Select(s =>
            {
                var session = s.GameSession!;
                var dur = session.EndedAt!.Value - session.DetectedAt;
                string durText = session.DetectedAt == default || dur < TimeSpan.Zero ? Loc["Session_Unknown"]
                    : dur >= TimeSpan.FromHours(1) ? string.Format(culture, "{0}:{1:00}:{2:00}", (long)dur.TotalHours, dur.Minutes, dur.Seconds) : dur.ToString(@"m\:ss", culture);
                string perfText = performance.TryGetValue(session.Id ?? string.Empty, out var sum)
                    ? string.Format(culture, Loc[sum.Metric == FrameMetric.Submitted ? "Perf_SessionSubmitted" : "Perf_Session"], sum.Statistics.AverageFps, sum.Statistics.Count) : string.Empty;
                return new SessionHistoryRow(s, s.GameName ?? Loc["Session_Unknown"], session.EndedAt.Value.ToLocalTime().ToString("g", culture),
                    string.Format(culture, labels.Duration, durText), string.Format(culture, labels.Changes, s.ChangedCount), s.ResultDisplay, perfText);
            }).ToArray();
    }
}
