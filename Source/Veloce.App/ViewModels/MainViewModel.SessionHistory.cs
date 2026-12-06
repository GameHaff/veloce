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
    public sealed record SessionHistoryRow(SnapshotRecord Snapshot, string GameName, string Date, string Duration,
        string Settings, string Recovery, string Performance);

    public sealed record SessionHistoryLabels(string Title, string Snapshots, string Search, string Filter,
        string Empty, string Loading, string Changes, string Duration, string ViewConflicts, string BackToHistory);

    public sealed record SessionHistoryFilterOption(string Id, string Label);

    private static readonly SessionHistoryLabels KoreanHistoryLabels = new("게임 세션 이력", "스냅샷 목록", "게임 검색",
        "세션 필터", "조건에 맞는 종료된 게임 세션이 없습니다.", "성능 측정 기록을 불러오는 중…", "변경한 설정 {0}개", "플레이 {0}", "복원 충돌 보기", "세션 이력으로 돌아가기");
    private static readonly SessionHistoryLabels EnglishHistoryLabels = new("Game session history", "Snapshots", "Search games",
        "Filter sessions", "No completed game sessions match.", "Loading performance measurements…", "Settings changed · {0}", "Played {0}", "View restore conflicts", "Back to session history");

    private bool _sessionHistorySelected;
    private string _sessionHistoryQuery = string.Empty;
    private string _sessionHistoryFilter = "All";
    private Dictionary<string, SessionPerformanceSummary> _historyPerformance = new(StringComparer.Ordinal);
    private CancellationTokenSource? _historyLoad;

    private bool IsKoreanHistory => Loc.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
    public SessionHistoryLabels HistoryLabels => IsKoreanHistory ? KoreanHistoryLabels : EnglishHistoryLabels;
    public bool IsShowingSessionHistory => IsShowingSnapshotList && _sessionHistorySelected;
    public bool IsShowingRawSnapshots => IsShowingSnapshotList && !_sessionHistorySelected;
    public string SessionHistoryHeader => _sessionHistorySelected ? HistoryLabels.Title : Loc["Snapshots_Title"];
    public string SessionDetailsBackLabel => _sessionHistorySelected ? HistoryLabels.BackToHistory : Loc["Session_AllSnapshots"];

    public string SessionHistoryQuery
    {
        get => _sessionHistoryQuery;
        set { if (SetProperty(ref _sessionHistoryQuery, value)) NotifySessionHistoryRows(); }
    }

    public string SessionHistoryFilter
    {
        get => _sessionHistoryFilter;
        set
        {
            if (value == null || !SetProperty(ref _sessionHistoryFilter, value)) return;
            NotifySessionHistoryRows();
            OnPropertyChanged(nameof(SessionHistoryEmptyMessage));
        }
    }

    public IReadOnlyList<SessionHistoryFilterOption> SessionHistoryFilterOptions => IsKoreanHistory
        ? [new("All", "모든 세션"), new("Failed", "복원 실패 또는 복구 필요"), new("Measured", "성능 측정 기록 있음")]
        : [new("All", "All sessions"), new("Failed", "Restore failed or needs recovery"), new("Measured", "With performance measurements")];

    private IReadOnlyList<SessionHistoryRow> _sessionHistoryRows = [];
    public IReadOnlyList<SessionHistoryRow> SessionHistoryRows => _sessionHistoryRows;
    public bool IsSessionHistoryEmpty => SessionHistoryRows.Count == 0;
    public string SessionHistoryEmptyMessage => SessionHistoryFilter == "Measured" && _historyLoad != null
        ? HistoryLabels.Loading : HistoryLabels.Empty;

    private RelayCommand? _showSessionHistoryCommand;
    public RelayCommand ShowSessionHistoryCommand => _showSessionHistoryCommand ??= new RelayCommand(_ => { _sessionHistorySelected = true; RefreshSessionHistory(); });

    private RelayCommand? _showRawSnapshotsCommand;
    public RelayCommand ShowRawSnapshotsCommand => _showRawSnapshotsCommand ??= new RelayCommand(_ => { _sessionHistorySelected = false; RefreshSessionHistory(); });

    private RelayCommand<string>? _openHistorySessionCommand;
    public RelayCommand<string> OpenHistorySessionCommand => _openHistorySessionCommand ??= new RelayCommand<string>(id => { if (id != null) SetSessionDetails(id); });

    private void RefreshSessionHistory()
    {
        OnPropertyChanged(nameof(IsShowingSessionHistory));
        OnPropertyChanged(nameof(IsShowingRawSnapshots));
        OnPropertyChanged(nameof(SessionHistoryHeader));
        OnPropertyChanged(nameof(SessionDetailsBackLabel));
        OnPropertyChanged(nameof(HistoryLabels));
        OnPropertyChanged(nameof(SessionHistoryEmptyMessage));
        OnPropertyChanged(nameof(SessionHistoryFilterOptions));
        _historyLoad?.Cancel();
        if (!_sessionHistorySelected || CurrentView != "Snapshots")
        {
            _historyPerformance.Clear();
            UpdateSessionHistoryRows([]);
            return;
        }
        if (!IsShowingSessionHistory) return;

        NotifySessionHistoryRows();
        var ids = Snapshots.Where(snapshot => snapshot.GameSession?.EndedAt != null)
            .Select(snapshot => snapshot.GameSession!.Id).Where(id => !string.IsNullOrEmpty(id))
            .Distinct(StringComparer.Ordinal).ToArray();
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
                    try
                    {
                        if (_frameCaptureStore.ReadSummary(id) is { Statistics: not null } summary) results[id] = summary;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                    {
                        // A missing or damaged capture is shown as unavailable for this session.
                    }
                }
                return results;
            }, source.Token);
            if (source.IsCancellationRequested) return;
            _historyPerformance = summaries;
            NotifySessionHistoryRows();
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_historyLoad, source))
            {
                _historyLoad = null;
                OnPropertyChanged(nameof(SessionHistoryEmptyMessage));
            }
        }
    }

    private void NotifySessionHistoryRows()
    {
        if (!IsShowingSessionHistory || CurrentView != "Snapshots") return;
        UpdateSessionHistoryRows(BuildHistoryRows(Snapshots, _historyPerformance, SessionHistoryQuery, SessionHistoryFilter));
    }

    private void UpdateSessionHistoryRows(IReadOnlyList<SessionHistoryRow> rows)
    {
        if (_sessionHistoryRows.Count == 0 && rows.Count == 0) return;
        _sessionHistoryRows = rows;
        OnPropertyChanged(nameof(SessionHistoryRows));
        OnPropertyChanged(nameof(IsSessionHistoryEmpty));
    }

    internal IReadOnlyList<SessionHistoryRow> BuildHistoryRows(IEnumerable<SnapshotRecord> snapshots,
        IReadOnlyDictionary<string, SessionPerformanceSummary> performance, string query, string filter)
    {
        query = query?.Trim() ?? string.Empty;
        var culture = CultureInfo.GetCultureInfo(IsKoreanHistory ? "ko-KR" : "en-US");
        var labels = HistoryLabels;
        return snapshots.Where(snapshot => snapshot.GameSession?.EndedAt != null &&
                (culture.CompareInfo.IndexOf(snapshot.GameName ?? string.Empty, query, CompareOptions.IgnoreCase) >= 0 ||
                 snapshot.ProcessName?.Contains(query, StringComparison.OrdinalIgnoreCase) == true))
            .Where(snapshot => filter switch
            {
                "Failed" => snapshot.RecoveryRequired || snapshot.Items.Any(item => item.RestoreStatus == OptimizerStatus.Failed),
                "Measured" => performance.ContainsKey(snapshot.GameSession!.Id ?? string.Empty),
                _ => true
            })
            .OrderByDescending(snapshot => snapshot.GameSession!.EndedAt)
            .Select(snapshot =>
            {
                var session = snapshot.GameSession!;
                var duration = session.EndedAt!.Value - session.DetectedAt;
                string durationText = session.DetectedAt == default || duration < TimeSpan.Zero
                    ? Loc["Session_Unknown"]
                    : duration >= TimeSpan.FromHours(1)
                        ? string.Format(culture, "{0}:{1:00}:{2:00}", (long)duration.TotalHours, duration.Minutes, duration.Seconds)
                        : duration.ToString(@"m\:ss", culture);
                string performanceText = performance.TryGetValue(session.Id ?? string.Empty, out var summary)
                    ? string.Format(culture, Loc[summary.Metric == FrameMetric.Submitted ? "Perf_SessionSubmitted" : "Perf_Session"],
                        summary.Statistics.AverageFps, summary.Statistics.Count)
                    : string.Empty;
                return new SessionHistoryRow(snapshot, snapshot.GameName ?? Loc["Session_Unknown"],
                    session.EndedAt.Value.ToLocalTime().ToString("g", culture),
                    string.Format(culture, labels.Duration, durationText), string.Format(culture, labels.Changes, snapshot.ChangedCount),
                    snapshot.ResultDisplay, performanceText);
            }).ToArray();
    }
}
