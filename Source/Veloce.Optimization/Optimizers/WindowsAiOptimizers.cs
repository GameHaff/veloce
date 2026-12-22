using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.ServiceProcess;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;
using Veloce.Core.SystemInfo;

namespace Veloce.Optimization.Optimizers;

public sealed class WindowsCopilotOptimizer : HklmDwordPolicyOptimizerBase
{
    internal const string RegistryPath = @"SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot";
    internal const string ValueName = "TurnOffWindowsCopilot";
    public override string Id => "WindowsCopilot";
    public override string CategoryKey => "Ai";
    public override string TargetValueDisplay => "1 (Copilot Disabled by Policy)";
    protected override string RegPath => RegistryPath;
    protected override string ValName => ValueName;
    protected override string LocKey => "Opt_WindowsCopilot";
    protected override string LocDescKey => "Opt_WindowsCopilot_Desc";
    protected override string UnsupportedShort => "Windows 11 22H2+ Required";
    protected override string UnsupportedApply => "Windows Copilot policy requires Windows 11 22H2+.";
    protected override string QueryOptText => "Copilot: Disabled (Policy)";
    protected override string QueryDefText => "Copilot: Default / Enabled";
    protected override string LiveOptText => "Disabled (1)";
    public override bool IsSupported() => WindowsVersionInfo.IsWindows11_22H2OrLater;
}

public sealed class WindowsRecallOptimizer : HklmDwordPolicyOptimizerBase
{
    internal const string RegistryPath = @"SOFTWARE\Policies\Microsoft\Windows\WindowsAI";
    internal const string ValueName = "DisableAIDataAnalysis";
    public override string Id => "WindowsRecall";
    public override string CategoryKey => "Ai";
    public override string TargetValueDisplay => "1 (Recall Snapshots Disabled)";
    public override bool RequiresReboot => true;
    protected override string RegPath => RegistryPath;
    protected override string ValName => ValueName;
    protected override string LocKey => "Opt_WindowsRecall";
    protected override string LocDescKey => "Opt_WindowsRecall_Desc";
    protected override string UnsupportedShort => "Windows 11 24H2+ Required";
    protected override string UnsupportedApply => "Windows Recall policy requires Windows 11 24H2 (Build 26100)+.";
    protected override string QueryOptText => "Recall: Disabled (Policy)";
    protected override string QueryDefText => "Recall: Default";
    protected override string LiveOptText => "Disabled (1)";
    public override bool IsSupported() => WindowsVersionInfo.IsWindows11_24H2OrLater;
}

public sealed class WindowsWidgetsOptimizer : HklmDwordPolicyOptimizerBase
{
    internal const string RegistryPath = @"SOFTWARE\Policies\Microsoft\Dsh";
    internal const string ValueName = "AllowNewsAndInterests";
    public override string Id => "WindowsWidgets";
    public override string CategoryKey => "Ai";
    public override string TargetValueDisplay => "0 (Widgets Feed Disabled)";
    protected override int DesiredValue => 0;
    protected override string RegPath => RegistryPath;
    protected override string ValName => ValueName;
    protected override string LocKey => "Opt_WindowsWidgets";
    protected override string LocDescKey => "Opt_WindowsWidgets_Desc";
    protected override string UnsupportedShort => "Windows 11 Required";
    protected override string UnsupportedApply => "Windows Widgets policy control requires Windows 11.";
    protected override string QueryOptText => "Widgets: Disabled (Policy)";
    protected override string QueryDefText => "Widgets: Default / Enabled";
    protected override string LiveOptText => "Disabled (0)";
    public override bool IsSupported() => WindowsVersionInfo.IsWindows11;
}

public sealed class BuiltInAppAiOptimizer : IOptimizer, IBatchBrokerCapableOptimizer
{
    private static readonly (string Path, string ValueName, int Desired)[] PolicyTargets =
    [
        (@"SOFTWARE\Policies\Microsoft\WindowsNotepad", "DisableAIFeatures", 1),
        (@"SOFTWARE\Policies\Microsoft\Paint", "DisableCocreator", 1),
        (@"SOFTWARE\Policies\Microsoft\Paint", "DisableImageCreator", 1),
        (@"SOFTWARE\Policies\Microsoft\Paint", "DisableGenerativeFill", 1)
    ];

    public string Id => "BuiltInAppAi";
    public string Name => LocalizationManager.Instance["Opt_BuiltInAppAi"];
    public string Description => LocalizationManager.Instance["Opt_BuiltInAppAi_Desc"];
    public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
    public OptimizationScope Scope => OptimizationScope.Persistent;
    public string CategoryKey => "Ai";
    public bool RequiresElevation => true;
    public bool RequiresReboot => false;
    public string TechnicalTarget => @"HKLM\SOFTWARE\Policies\Microsoft\{WindowsNotepad, Paint}\Disable* (REG_DWORD = 1)";
    public string TargetValueDisplay => "1 (Notepad / Paint AI Disabled)";
    public bool IsSupported() => WindowsVersionInfo.IsWindows11_22H2OrLater;

    internal static bool IsOptionalAiFabricServicePresent()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            var services = ServiceController.GetServices();
            try { return services.Any(s => string.Equals(s.ServiceName, "AIFabricSvc", StringComparison.OrdinalIgnoreCase)); }
            finally { foreach (var s in services) s.Dispose(); }
        }
        catch { return false; }
    }

    public Task<string> QueryCurrentValueAsync() => RegistryDwordChange.QueryTextAsync(IsSupported(), "Windows 11 22H2+ Required",
        () => $"{PolicyTargets.Count(t => RegistryDwordChange.Read(Registry.LocalMachine, t.Path, t.ValueName) == t.Desired.ToString())}/{PolicyTargets.Length} AI Policies Active");

    public Task<OptimizerLiveState> QueryLiveStateAsync()
    {
        if (!IsSupported()) return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unsupported, "Windows 11 22H2+ Required"));
        try
        {
            var vals = PolicyTargets.Select(t => RegistryDwordChange.Read(Registry.LocalMachine, t.Path, t.ValueName)).ToArray();
            int active = vals.Count(v => v == "1");
            return Task.FromResult(active == PolicyTargets.Length
                ? new OptimizerLiveState(OptimizerLiveStatus.Optimized, "All Disabled (4/4)", "4/4")
                : vals.All(string.IsNullOrEmpty)
                    ? new OptimizerLiveState(OptimizerLiveStatus.Default, "Default (Unset)", "0/4")
                    : new OptimizerLiveState(OptimizerLiveStatus.Custom, $"Partial ({active}/4)", $"{active}/4"));
        }
        catch { return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unknown, "Unknown")); }
    }

    public async Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
    {
        if (!IsSupported()) return RegistryDwordChange.Result(this, OptimizerStatus.Unsupported, "Built-in app AI policies require Windows 11 22H2+.");
        var prepared = PrepareApplyBatch(snapshot, profile);
        if (prepared.Count == 0) return RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "Notepad and Paint AI policies are already disabled.");
        if (PowerBrokerClient.IsElevated())
        {
            var applied = new List<PowerBrokerActionResult>(prepared.Count);
            OptimizationResult? finalResult = null;
            try
            {
                for (int i = 0; i < prepared.Count; i++)
                {
                    var p = prepared[i];
                    var target = FindTarget(p.SnapshotItem.TargetName);
                    using var key = Registry.LocalMachine.CreateSubKey(target.Path, writable: true) ?? throw new InvalidOperationException($"Registry key '{target.Path}' is unavailable.");
                    key.SetValue(target.ValueName, target.Desired, RegistryValueKind.DWord);
                    applied.Add(new PowerBrokerActionResult { Index = i, ActionType = p.Action.ActionType, Outcome = PowerBrokerOutcome.Applied });
                }
            }
            finally
            {
                while (applied.Count < prepared.Count)
                    applied.Add(new PowerBrokerActionResult { Index = applied.Count, ActionType = prepared[applied.Count].Action.ActionType, Outcome = PowerBrokerOutcome.Failed });
                finalResult = FinalizeBatchApply(snapshot, prepared, applied);
            }
            return finalResult!;
        }
        PowerBrokerResult br;
        try { br = await new PowerBrokerClient().ExecuteBatchAsync(prepared.Select(p => p.Action).ToArray()).ConfigureAwait(false); }
        catch (OperationCanceledException) { foreach (var p in prepared) p.SnapshotItem.RecordObservedValue(p.SnapshotItem.BeforeValue, false); throw; }
        catch (Exception ex)
        {
            var failResults = prepared.Select((p, i) => new PowerBrokerActionResult { Index = i, ActionType = p.Action.ActionType, Outcome = PowerBrokerOutcome.Failed, Message = ex.Message }).ToArray();
            FinalizeBatchApply(snapshot, prepared, failResults);
            throw;
        }
        var results = br.ActionResults.Count == 0 && br.Outcome != PowerBrokerOutcome.Applied
            ? prepared.Select((p, i) => new PowerBrokerActionResult { Index = i, ActionType = p.Action.ActionType, Outcome = br.Outcome, Message = br.Message }).ToArray()
            : (IReadOnlyList<PowerBrokerActionResult>)br.ActionResults;
        return FinalizeBatchApply(snapshot, prepared, results);
    }

    public IReadOnlyList<PreparedBrokerChange> PrepareApplyBatch(SnapshotRecord snapshot, PerformanceProfileType profile) => !IsSupported()
        ? Array.Empty<PreparedBrokerChange>()
        : PolicyTargets.Select(t => RegistryDwordChange.PrepareHklmApply(this, snapshot, t.Path, t.ValueName, t.Desired)).OfType<PreparedBrokerChange>().ToArray();

    public OptimizationResult FinalizeBatchApply(SnapshotRecord snapshot, IReadOnlyList<PreparedBrokerChange> prepared, IReadOnlyList<PowerBrokerActionResult> actionResults) =>
        RegistryDwordChange.FinalizeHklmBatchApply(this, prepared.Select(c => (FindTarget(c.SnapshotItem.TargetName).Path, c.SnapshotItem.TargetName, c)).ToArray(), actionResults);

    public Task<OptimizationResult> RestoreItemAsync(SnapshotRecord snapshot, SnapshotItem item) =>
        FindTarget(item.TargetName) is { Path.Length: > 0 } match
            ? RegistryDwordChange.RestoreItemAsync(this, snapshot, Registry.LocalMachine, match.Path, match.ValueName, item)
            : Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Failed, $"Unknown BuiltInAppAi target '{item.TargetName}'."));

    public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot) =>
        RegistryDwordChange.RestoreMatchingItemsAsync(this, snapshot, i => RestoreItemAsync(snapshot, i),
            "No built-in app AI policies require restoration.", "Restored Notepad/Paint AI policies.", "Original AI policy values already present.");

    private static (string Path, string ValueName, int Desired) FindTarget(string name) =>
        PolicyTargets.FirstOrDefault(t => string.Equals(t.ValueName, name, StringComparison.OrdinalIgnoreCase));
}
