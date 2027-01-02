using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using Veloce.App.ViewModels;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.Management;
using Veloce.Native;
using Veloce.Optimization;
using Veloce.Optimization.Optimizers;
using Xunit;

namespace Veloce.Tests;

public sealed class V2StableWave3Tests
{
    private static readonly XNamespace WpfNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    [Fact]
    public void Accessibility_AllSidebarRadiosAndDashboardActions_HaveAutomationIdAndName()
    {
        string root = FindRepoRoot();
        var mainDoc = XDocument.Load(Path.Combine(root, "Source", "Veloce.App", "MainWindow.xaml"));
        var sidebarRadios = mainDoc
            .Descendants(WpfNs + "RadioButton")
            .Where(el => (string?)el.Attribute("GroupName") == "Sections")
            .ToList();

        Assert.Equal(14, sidebarRadios.Count);
        foreach (var radio in sidebarRadios)
        {
            string? id = (string?)radio.Attribute("AutomationProperties.AutomationId");
            string? name = (string?)radio.Attribute("AutomationProperties.Name");
            Assert.False(string.IsNullOrWhiteSpace(id));
            Assert.StartsWith("Navigation.", id);
            Assert.False(string.IsNullOrWhiteSpace(name));
        }

        var dashDoc = XDocument.Load(Path.Combine(root, "Source", "Veloce.App", "Views", "DashboardView.xaml"));
        var expectedDashboardButtons = new[]
        {
            "Dashboard.BoostNow",
            "Dashboard.CleanStorage",
            "Dashboard.RestoreBaseline",
            "Dashboard.AddGame"
        };

        foreach (string expectedId in expectedDashboardButtons)
        {
            var btn = dashDoc
                .Descendants()
                .FirstOrDefault(el => (el.Name.LocalName == "Button" || el.Name.LocalName == "ConfirmButton")
                                      && (string?)el.Attribute("AutomationProperties.AutomationId") == expectedId);
            Assert.NotNull(btn);
            Assert.False(string.IsNullOrWhiteSpace((string?)btn.Attribute("AutomationProperties.Name")));
        }
    }

    [Fact]
    public async Task EmptyAndLoadingStateProperties_AndOptimizerLiveStatusDisplay_WorkAsExpected()
    {
        var loc = LocalizationManager.Instance;
        string prevLang = loc.CurrentLanguage;
        string tempDir = Path.Combine(Path.GetTempPath(), "veloce-wave3-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            loc.CurrentLanguage = "ko-KR";

            using var vm = new MainViewModel(new SnapshotEngine(tempDir), null);
            Assert.True(vm.IsLastBoostResultsEmpty);
            Assert.True(vm.IsSecurityReadyToScan);
            Assert.False(vm.IsSecurityEmpty);
            Assert.True(vm.IsScheduledTasksReadyToLoad);
            Assert.False(vm.IsScheduledTasksEmpty);
            Assert.True(vm.DebloatVM.IsDebloatPackagesEmpty);

            vm.BusyMessage = "";
            Assert.Equal(loc["Common_Loading"], vm.BusyDisplayMessage);

            vm.BusyMessage = "예약 작업";
            Assert.Equal(string.Format(loc["Common_BusyFormat"], "예약 작업"), vm.BusyDisplayMessage);

            vm.BusyMessage = "불러오는 중...";
            Assert.Equal("불러오는 중...", vm.BusyDisplayMessage);

            var stub = new StubSessionOptimizer(OptimizationRiskLevel.Safe, OptimizationScope.Session);
            var card = new OptimizerCardViewModel(stub);

            await card.RefreshLiveStateAsync([]);
            Assert.Equal(OptimizerLiveStatus.Optimized, card.LiveStatus);
            Assert.False(card.HasRestorableSnapshot);
            Assert.Equal(loc["Opt_LiveStatus_AlreadyMet"], card.LiveStatusDisplay);

            var activeSnapshot = new SnapshotRecord
            {
                Id = "snap-1",
                GameName = "TestGame",
                IsActive = true,
                IsRestored = false,
                Items =
                [
                    new SnapshotItem
                    {
                        Category = stub.Id,
                        TargetName = "test-key",
                        BeforeValue = "1",
                        TargetValue = "0",
                        AfterActualValue = "0",
                        IsMutated = true,
                        IsRestorable = true
                    }
                ]
            };

            await card.RefreshLiveStateAsync([activeSnapshot]);
            Assert.True(card.HasRestorableSnapshot);
            Assert.Equal(loc["Opt_LiveStatus_Optimized"], card.LiveStatusDisplay);
        }
        finally
        {
            loc.CurrentLanguage = prevLang;
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void ServicesButtonStates_DashboardActivityFilter_AndDefaultLanguageLabels_WorkAsExpected()
    {
        var runningNormal = new WindowsServiceItem { ServiceName = "Spooler", Status = "Running", RiskLevel = ServiceRiskLevel.Safe };
        var stoppedNormal = new WindowsServiceItem { ServiceName = "Spooler", Status = "Stopped", RiskLevel = ServiceRiskLevel.Safe };
        var runningProtected = new WindowsServiceItem { ServiceName = "vgc", Status = "Running", RiskLevel = ServiceRiskLevel.Protected };
        var stoppedProtected = new WindowsServiceItem { ServiceName = "vgc", Status = "Stopped", RiskLevel = ServiceRiskLevel.Protected };

        Assert.True(runningNormal.CanStopService);
        Assert.False(runningNormal.CanStartService);

        Assert.False(stoppedNormal.CanStopService);
        Assert.True(stoppedNormal.CanStartService);

        Assert.False(runningProtected.CanStopService);
        Assert.False(runningProtected.CanStartService);

        Assert.False(stoppedProtected.CanStopService);
        Assert.True(stoppedProtected.CanStartService);

        Assert.True(MainViewModel.IsInternalDiagnosticLog(""));
        Assert.True(MainViewModel.IsInternalDiagnosticLog("[14:00:00] [DEBUG] [App] detail"));
        Assert.True(MainViewModel.IsInternalDiagnosticLog("[14:00:00] [ThemeSnapshot] Mode=Dark"));
        Assert.True(MainViewModel.IsInternalDiagnosticLog("[14:00:00] [BOOT] Started"));
        Assert.True(MainViewModel.IsInternalDiagnosticLog("[14:00:00] Applied theme: Colors.Dark.xaml"));
        Assert.False(MainViewModel.IsInternalDiagnosticLog("[14:00:00] [INFO] [GameDetection] Game detected: SANABI"));

        var loc = LocalizationManager.Instance;
        string prevLang = loc.CurrentLanguage;
        string tempDir = Path.Combine(Path.GetTempPath(), "veloce-wave3-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            using var vm = new MainViewModel(new SnapshotEngine(tempDir), null);
            vm.RecentLogs.Add("[14:00:00] [ThemeSnapshot] Mode=Dark");
            vm.RecentLogs.Add("[14:00:01] [BOOT] Started");
            vm.RecentLogs.Add("[14:00:02] [DEBUG] noisy");
            vm.RecentLogs.Add("[14:00:03] Applied theme: Colors.Dark.xaml");
            Assert.False(vm.HasDashboardActivity);
            Assert.Empty(vm.DashboardActivity);

            vm.RecentLogs.Add("[14:00:04] SANABI 실행 감지");
            Assert.True(vm.HasDashboardActivity);
            var activity = vm.DashboardActivity.ToList();
            Assert.Single(activity);
            Assert.Contains("SANABI", activity[0]);

            loc.CurrentLanguage = "ko-KR";
            Assert.Contains("(기본)", loc["Settings_Lang_KR"]);
            Assert.DoesNotContain("(기본)", loc["Settings_Lang_EN"]);

            loc.CurrentLanguage = "en-US";
            Assert.Contains("(Default)", loc["Settings_Lang_KR"]);
            Assert.DoesNotContain("(Default)", loc["Settings_Lang_EN"]);
        }
        finally
        {
            loc.CurrentLanguage = prevLang;
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void Localization_RiskLevels_PowerPlanNames_AndGameAndOptimizerMessages_AreLocalized()
    {
        var loc = LocalizationManager.Instance;
        string prevLang = loc.CurrentLanguage;
        try
        {
            var safeCard = new OptimizerCardViewModel(new StubSessionOptimizer(OptimizationRiskLevel.Safe, OptimizationScope.Session));
            var advCard = new OptimizerCardViewModel(new StubSessionOptimizer(OptimizationRiskLevel.Advanced, OptimizationScope.Persistent));
            var expCard = new OptimizerCardViewModel(new StubSessionOptimizer(OptimizationRiskLevel.Experimental, OptimizationScope.Session));

            loc.CurrentLanguage = "ko-KR";
            Assert.Equal("안전", safeCard.RiskLevelDisplay);
            Assert.Equal("고급", advCard.RiskLevelDisplay);
            Assert.Equal("실험적", expCard.RiskLevelDisplay);
            Assert.Equal("고성능", PowerPlanOptimizer.GetPlanFriendlyName(NativeMethods.GUID_MIN_POWER_SAVINGS));
            Assert.Equal("균형 조정", PowerPlanOptimizer.GetPlanFriendlyName(NativeMethods.GUID_TYPICAL_POWER_SAVINGS));
            Assert.Equal("절전", PowerPlanOptimizer.GetPlanFriendlyName(NativeMethods.GUID_MAX_POWER_SAVINGS));
            Assert.Equal("최고 성능", PowerPlanOptimizer.GetPlanFriendlyName(NativeMethods.GUID_ULTIMATE_PERFORMANCE));
            Assert.Equal(loc["PowerPlan_CustomScheme"].Replace("{0}", "12345678"), PowerPlanOptimizer.GetPlanFriendlyName(Guid.Parse("12345678-0000-0000-0000-000000000000")));
            Assert.Equal("검색 완료 · 5개 게임 확인됨", string.Format(loc["Games_ScanComplete"], 5));
            Assert.Equal("Steam: 3개 발견", string.Format(loc["Games_ScanProgress"], "Steam", 3));
            Assert.Equal("실행 중인 게임 프로세스가 없습니다.", loc["Opt_NoActiveGameTarget"]);
            Assert.Contains("타이머 해상도", loc["Opt_TimerDisabledByProfile"]);

            loc.CurrentLanguage = "en-US";
            Assert.Equal("Safe", safeCard.RiskLevelDisplay);
            Assert.Equal("Advanced", advCard.RiskLevelDisplay);
            Assert.Equal("Experimental", expCard.RiskLevelDisplay);
            Assert.Equal("High Performance", PowerPlanOptimizer.GetPlanFriendlyName(NativeMethods.GUID_MIN_POWER_SAVINGS));
        }
        finally
        {
            loc.CurrentLanguage = prevLang;
        }
    }

    private sealed class StubSessionOptimizer(OptimizationRiskLevel risk, OptimizationScope scope) : IOptimizer
    {
        public string Id => "StubSessionOpt";
        public string Name => "Stub";
        public string Description => "Stub optimizer";
        public OptimizationRiskLevel RiskLevel => risk;
        public OptimizationScope Scope => scope;
        public string CategoryKey => "Gaming";
        public bool RequiresElevation => false;
        public bool RequiresReboot => false;
        public string TechnicalTarget => "Stub";
        public string TargetValueDisplay => "Target";
        public bool IsSupported() => true;
        public Task<string> QueryCurrentValueAsync() => Task.FromResult("0");
        public Task<OptimizerLiveState> QueryLiveStateAsync() => Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Optimized, "0", "0"));
        public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null) =>
            Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Success });
        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot) =>
            Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Success });
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Veloce.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? Directory.GetCurrentDirectory();
    }
}
