using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Veloce.App.ViewModels;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.Performance;
using Xunit;

namespace Veloce.Tests;

public sealed class SessionHistoryTests
{
    [Fact]
    public async Task HistoryShowsCompletedGamesAndFiltersByNameRestoreFailureAndCapture()
    {
        await WpfTestHost.RunAsync(() =>
        {
            string directory = Path.Combine(Path.GetTempPath(), $"veloce-history-{Guid.NewGuid():N}");
            var localization = LocalizationManager.Instance;
            string language = localization.CurrentLanguage;
            try
            {
                var store = new SnapshotEngine(directory);
                var reloaded = new MainViewModel(store, null);
                localization.CurrentLanguage = "en-US";
                var stock = new SnapshotRecord { GameName = "Manual snapshot" };
                var running = new SnapshotRecord { GameName = "OpenTTD", GameSession = new GameSessionRecord() };
                DateTime ended = new(2026, 12, 1, 10, 30, 0, DateTimeKind.Utc);
                var normal = MakeSession("OpenTTD", "openttd", ended.AddMinutes(5), TimeSpan.FromMinutes(3));
                var failed = MakeSession("Snow Rally", "rally_dx12", ended, TimeSpan.FromSeconds(3723));
                failed.Items.Add(new SnapshotItem
                {
                    IsMutated = true, BeforeValue = "original", AfterActualValue = "selected", RestoreStatus = OptimizerStatus.Failed
                });
                SnapshotRecord[] snapshots = [stock, running, failed, normal];
                var captures = new Dictionary<string, SessionPerformanceSummary>
                {
                    [normal.GameSession!.Id] = new SessionPerformanceSummary(
                        new FrameStatistics(600, 60, 50, null, 15, 18, 25, 34, []), null, FrameMetric.Submitted)
                };

                var all = reloaded.BuildHistoryRows(snapshots, captures, "", "All");
                Assert.Collection(all, row =>
                {
                    Assert.Equal(normal.Id, row.Snapshot.Id);
                    Assert.Contains("submitted frames", row.Performance, StringComparison.OrdinalIgnoreCase);
                }, row =>
                {
                    Assert.Equal(failed.Id, row.Snapshot.Id);
                    Assert.Contains("1:02:03", row.Duration);
                    Assert.Equal("Settings changed · 1", row.Settings);
                });

                Assert.Single(reloaded.BuildHistoryRows(snapshots, captures, " RALLY_DX12 ", "All"));
                Assert.Equal(failed.Id, Assert.Single(reloaded.BuildHistoryRows(snapshots, captures, "", "Failed")).Snapshot.Id);
                Assert.Equal(normal.Id, Assert.Single(reloaded.BuildHistoryRows(snapshots, captures, "", "Measured")).Snapshot.Id);

                Assert.True(store.SaveSnapshot(failed));
                reloaded.ReloadSnapshots();
                reloaded.NavigateCommand.Execute("Snapshots");
                reloaded.ShowSessionHistoryCommand.Execute(null);
                Assert.True(reloaded.IsShowingSessionHistory);
                var selected = Assert.Single(reloaded.SessionHistoryRows);
                reloaded.OpenHistorySessionCommand.Execute(selected.Snapshot.Id);
                Assert.False(reloaded.IsShowingSessionHistory);
                Assert.Equal(failed.Id, reloaded.SessionDetails?.Id);
                reloaded.CloseSessionDetailsCommand.Execute(null);
                Assert.True(reloaded.IsShowingSessionHistory);
                reloaded.NavigateCommand.Execute("Dashboard");
                Assert.Empty(reloaded.SessionHistoryRows);
                reloaded.NavigateCommand.Execute("Snapshots");
                Assert.Equal(failed.Id, Assert.Single(reloaded.SessionHistoryRows).Snapshot.Id);
                reloaded.NavigateCommand.Execute("Dashboard");
            }
            finally
            {
                localization.CurrentLanguage = language;
                Directory.Delete(directory, recursive: true);
            }
        });
    }

    private static SnapshotRecord MakeSession(string name, string process, DateTime end, TimeSpan duration) => new()
    {
        GameName = name,
        ProcessName = process,
        IsActive = false,
        IsPersisted = true,
        GameSession = new GameSessionRecord { DetectedAt = end - duration, EndedAt = end }
    };
}
