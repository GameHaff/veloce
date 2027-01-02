using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;

namespace Veloce.Optimization.Optimizers;

public abstract class HklmDwordPolicyOptimizerBase : IOptimizer, IBatchBrokerCapableOptimizer
{
    protected abstract string RegPath { get; }
    protected abstract string ValName { get; }
    protected abstract string LocKey { get; }
    protected abstract string LocDescKey { get; }
    protected abstract string QueryOptText { get; }
    protected abstract string QueryDefText { get; }
    protected abstract string LiveOptText { get; }
    protected virtual int DesiredValue => 1;
    protected virtual string UnsupportedShort => "";
    protected virtual string UnsupportedApply => "";
    public abstract string Id { get; }
    public abstract string CategoryKey { get; }
    public abstract string TargetValueDisplay { get; }
    public virtual bool RequiresReboot => false;
    public string Name => LocalizationManager.Instance[LocKey];
    public string Description => LocalizationManager.Instance[LocDescKey];
    public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
    public OptimizationScope Scope => OptimizationScope.Persistent;
    public bool RequiresElevation => true;
    public string TechnicalTarget => $@"HKLM\{RegPath}\{ValName} (REG_DWORD)";
    public virtual bool IsSupported() => true;
    public Task<string> QueryCurrentValueAsync() => RegistryDwordChange.QueryTextAsync(IsSupported(), UnsupportedShort, () => RegistryDwordChange.Read(Registry.LocalMachine, RegPath, ValName) == DesiredValue.ToString() ? QueryOptText : QueryDefText);
    public Task<OptimizerLiveState> QueryLiveStateAsync() => RegistryDwordChange.QueryLiveDwordAsync(IsSupported(), UnsupportedShort, Registry.LocalMachine, RegPath, ValName, DesiredValue.ToString(), LiveOptText);
    public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null) => RegistryDwordChange.ApplySupportedAsync(this, IsSupported(), UnsupportedApply, snapshot, Registry.LocalMachine, RegPath, ValName, DesiredValue);
    public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot) => RegistryDwordChange.RestoreAsync(this, snapshot, Registry.LocalMachine, RegPath, ValName);
    public IReadOnlyList<PreparedBrokerChange> PrepareApplyBatch(SnapshotRecord snapshot, PerformanceProfileType profile) => RegistryDwordChange.PrepareSingleHklm(this, IsSupported(), snapshot, RegPath, ValName, DesiredValue);
    public OptimizationResult FinalizeBatchApply(SnapshotRecord snapshot, IReadOnlyList<PreparedBrokerChange> prepared, IReadOnlyList<PowerBrokerActionResult> actionResults) => RegistryDwordChange.FinalizeSingleHklm(this, RegPath, ValName, prepared, actionResults);
}

internal static class RegistryDwordChange
{
    public static OptimizationResult Apply(IOptimizer optimizer, SnapshotRecord snapshot, RegistryKey root, string path, string name, int desired) =>
        ApplyAsync(optimizer, snapshot, root, path, name, desired, brokerClient: null).GetAwaiter().GetResult();

    public static async Task<OptimizationResult> ApplyAsync(IOptimizer optimizer, SnapshotRecord snapshot, RegistryKey root, string path, string name, int desired, PowerBrokerClient? brokerClient = null)
    {
        var before = Read(root, path, name);
        var target = desired.ToString();
        if (before == target) return Result(optimizer, OptimizerStatus.Skipped, "The setting already has the selected value.");
        var item = snapshot.RecordPendingChange(new SnapshotItem { Category = optimizer.Id, TargetName = name, BeforeValue = before, TargetValue = target });
        try
        {
            if (root == Registry.LocalMachine && !PowerBrokerClient.IsElevated())
            {
                var br = await (brokerClient ?? new PowerBrokerClient()).ExecuteBatchAsync([BuildBrokerAction(optimizer.Id, snapshot.Id, path, name, target, before, false, false)]).ConfigureAwait(false);
                if (br.Outcome != PowerBrokerOutcome.Applied) throw new InvalidOperationException(string.IsNullOrWhiteSpace(br.Message) ? "The elevated broker refused or failed the registry change." : br.Message);
            }
            else { using var key = root.CreateSubKey(path) ?? throw new InvalidOperationException($"Registry key '{path}' is unavailable."); key.SetValue(name, desired, RegistryValueKind.DWord); }
        }
        catch { string obs = before; try { obs = Read(root, path, name); } catch { } item.RecordObservedValue(obs, false); throw; }
        var actual = Read(root, path, name);
        item.RecordObservedValue(actual, actual == target);
        return Result(optimizer, item.Status, actual == target ? "Verified registry change." : "Could not verify registry change.", before: before, target: target, actual: actual, messageKey: actual == target ? null : "Opt_Fail_RegistryVerify");
    }

    public static PreparedBrokerChange? PrepareHklmApply(IOptimizer optimizer, SnapshotRecord snapshot, string path, string name, int desired)
    {
        var before = Read(Registry.LocalMachine, path, name);
        var target = desired.ToString();
        if (before == target) return null;
        var item = snapshot.RecordPendingChange(new SnapshotItem { Category = optimizer.Id, TargetName = name, BeforeValue = before, TargetValue = target });
        return new PreparedBrokerChange(optimizer, item, BuildBrokerAction(optimizer.Id, snapshot.Id, path, name, target, before, false, false));
    }

    public static OptimizationResult FinalizeHklmBatchApply(IOptimizer optimizer, IReadOnlyList<(string Path, string Name, PreparedBrokerChange Change)> entries, IReadOnlyList<PowerBrokerActionResult> actionResults)
    {
        if (entries.Count == 0) return Result(optimizer, OptimizerStatus.Skipped, "The setting already has the selected value.");
        bool allOk = true;
        string lastActual = string.Empty;
        string? firstErr = null;
        for (int i = 0; i < entries.Count; i++)
        {
            var (path, name, change) = entries[i];
            var brokerRes = actionResults.ElementAtOrDefault(i);
            bool brokerOk = actionResults.Count == 0 || brokerRes is { Outcome: PowerBrokerOutcome.Applied };
            string actual = change.SnapshotItem.BeforeValue;
            try { actual = Read(Registry.LocalMachine, path, name); } catch { }
            bool ok = brokerOk && actual == change.SnapshotItem.TargetValue;
            change.SnapshotItem.RecordObservedValue(actual, ok);
            lastActual = actual;
            if (!ok)
            {
                allOk = false;
                if (string.IsNullOrWhiteSpace(firstErr) && !string.IsNullOrWhiteSpace(brokerRes?.Message))
                    firstErr = brokerRes.Message;
            }
        }
        return Result(optimizer, allOk ? OptimizerStatus.Success : OptimizerStatus.Failed,
            allOk ? "Verified registry change." : (string.IsNullOrWhiteSpace(firstErr) ? "Could not verify registry change." : firstErr),
            before: entries[0].Change.SnapshotItem.BeforeValue, target: entries[0].Change.SnapshotItem.TargetValue, actual: lastActual,
            messageKey: !allOk && string.IsNullOrWhiteSpace(firstErr) ? "Opt_Fail_RegistryVerify" : null);
    }

    public static OptimizationResult Restore(IOptimizer optimizer, SnapshotRecord snapshot, RegistryKey root, string path, string name) =>
        RestoreAsync(optimizer, snapshot, root, path, name, brokerClient: null).GetAwaiter().GetResult();

    public static Task<OptimizationResult> RestoreAsync(IOptimizer optimizer, SnapshotRecord snapshot, RegistryKey root, string path, string name, PowerBrokerClient? brokerClient = null) =>
        snapshot.Items.FirstOrDefault(c => c.Category == optimizer.Id && c.TargetName == name && c.NeedsRestore) is { } item
            ? RestoreItemAsync(optimizer, snapshot, root, path, name, item, brokerClient)
            : Task.FromResult(Result(optimizer, OptimizerStatus.Skipped, "No registry change requires restoration."));

    public static async Task<OptimizationResult> RestoreItemAsync(IOptimizer optimizer, SnapshotRecord snapshot, RegistryKey root, string path, string name, SnapshotItem item, PowerBrokerClient? brokerClient = null)
    {
        if (!item.NeedsRestore) return Result(optimizer, OptimizerStatus.Skipped, "No registry change requires restoration.");
        var current = Read(root, path, name);
        if (current == item.BeforeValue) return Result(optimizer, OptimizerStatus.Skipped, "The original registry value is already present.", alreadySatisfied: true);
        if (RestoreValueGuard.Check(optimizer, item, current) is { } guarded) return guarded;
        if (item.BeforeValue.Length != 0 && !int.TryParse(item.BeforeValue, out _)) return Result(optimizer, OptimizerStatus.Failed, "The original registry value in the snapshot is invalid.");
        if (root == Registry.LocalMachine && !PowerBrokerClient.IsElevated())
        {
            var br = await (brokerClient ?? new PowerBrokerClient()).ExecuteBatchAsync([BuildBrokerAction(optimizer.Id, snapshot.Id, path, name, item.BeforeValue, current, item.BeforeValue.Length == 0, true)]).ConfigureAwait(false);
            if (br.Outcome != PowerBrokerOutcome.Applied) return Result(optimizer, OptimizerStatus.Failed, string.IsNullOrWhiteSpace(br.Message) ? "Could not verify registry restoration." : br.Message, messageKey: string.IsNullOrWhiteSpace(br.Message) ? "Opt_Fail_RegistryRestoreVerify" : null);
        }
        else
        {
            using var key = (item.BeforeValue.Length == 0 ? root.OpenSubKey(path, writable: true) : root.CreateSubKey(path, writable: true)) ?? throw new InvalidOperationException("Registry key is unavailable.");
            if (item.BeforeValue.Length == 0) key.DeleteValue(name, throwOnMissingValue: false);
            else key.SetValue(name, int.Parse(item.BeforeValue), RegistryValueKind.DWord);
        }
        bool restored = Read(root, path, name) == item.BeforeValue;
        return Result(optimizer, restored ? OptimizerStatus.Success : OptimizerStatus.Failed, restored ? "Verified registry restoration." : "Could not verify registry restoration.", messageKey: restored ? null : "Opt_Fail_RegistryRestoreVerify");
    }

    public static string Read(RegistryKey root, string path, string name)
    {
        using var key = root.OpenSubKey(path);
        return key?.GetValue(name) switch { null => string.Empty, int number => number.ToString(), _ => throw new InvalidOperationException($"{name} is not a DWORD.") };
    }

    internal static Task<string> QueryTextAsync(bool supported, string unsupportedText, Func<string> reader, string fallback = "Unknown")
    {
        if (!supported) return Task.FromResult(unsupportedText);
        try { return Task.FromResult(reader()); } catch { return Task.FromResult(fallback); }
    }

    internal static Task<OptimizerLiveState> QueryLiveDwordAsync(bool supported, string unsupportedText, RegistryKey root, string path, string name, string desiredVal, string optimizedDisplay, string defaultRaw = "", string defaultDisplay = "Default (Unset)", Func<string, string>? customDisplay = null)
    {
        if (!supported) return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unsupported, unsupportedText));
        try
        {
            string val = Read(root, path, name);
            if (val == desiredVal) return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Optimized, optimizedDisplay, desiredVal));
            if (string.IsNullOrEmpty(val) || val == defaultRaw) return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Default, defaultDisplay, val));
            return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Custom, customDisplay?.Invoke(val) ?? val, val));
        }
        catch { return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unknown, "Unknown")); }
    }

    internal static Task<OptimizationResult> ApplySupportedAsync(IOptimizer opt, bool supported, string unsupportedMsg, SnapshotRecord snapshot, RegistryKey root, string path, string name, int desired) =>
        !supported ? Task.FromResult(Result(opt, OptimizerStatus.Unsupported, unsupportedMsg)) : ApplyAsync(opt, snapshot, root, path, name, desired);

    internal static IReadOnlyList<PreparedBrokerChange> PrepareSingleHklm(IOptimizer opt, bool supported, SnapshotRecord snapshot, string path, string name, int desired) =>
        supported && PrepareHklmApply(opt, snapshot, path, name, desired) is { } c ? [c] : Array.Empty<PreparedBrokerChange>();

    internal static OptimizationResult FinalizeSingleHklm(IOptimizer opt, string path, string name, IReadOnlyList<PreparedBrokerChange> prepared, IReadOnlyList<PowerBrokerActionResult> actionResults) =>
        FinalizeHklmBatchApply(opt, prepared.Select(p => (path, name, p)).ToArray(), actionResults);

    internal static async Task<OptimizationResult> RestoreMatchingItemsAsync(IOptimizer opt, SnapshotRecord snapshot, Func<SnapshotItem, Task<OptimizationResult>> restoreItem, string emptyMsg, string restoredMsg, string alreadyMsg)
    {
        var items = snapshot.Items.Where(i => i.Category == opt.Id && i.NeedsRestore).ToArray();
        if (items.Length == 0) return Result(opt, OptimizerStatus.Skipped, emptyMsg);
        bool anySuccess = false, allSatisfied = true, anyKept = false;
        foreach (var item in items)
        {
            var res = await restoreItem(item).ConfigureAwait(false);
            if (res.Status == OptimizerStatus.Failed) return res;
            if (res.Status == OptimizerStatus.Success) anySuccess = true;
            if (res.RestoreExternalValueKept) anyKept = true;
            if (!res.RestoreAlreadySatisfied) allSatisfied = false;
        }
        var summary = Result(opt, anySuccess ? OptimizerStatus.Success : OptimizerStatus.Skipped, anySuccess ? restoredMsg : alreadyMsg, alreadySatisfied: !anySuccess && !anyKept && allSatisfied);
        summary.RestoreExternalValueKept = anyKept;
        return summary;
    }

    internal static OptimizationResult Result(IOptimizer opt, OptimizerStatus status, string message, bool alreadySatisfied = false, string? before = null, string? target = null, string? actual = null, TimeSpan duration = default, string? messageKey = null, string[]? messageArgs = null) => new()
    {
        OptimizerName = opt.Name, RiskLevel = opt.RiskLevel, Status = status, Message = message, MessageKey = messageKey, MessageArgs = messageArgs,
        RestoreAlreadySatisfied = alreadySatisfied, BeforeValue = before ?? string.Empty, TargetValue = target ?? string.Empty, ActualValue = actual ?? string.Empty, Duration = duration
    };

    private static PowerBrokerActionItem BuildBrokerAction(string optimizerId, string snapshotId, string path, string name, string valueData, string expectedCurrent, bool deleteValue, bool isRestore) => new()
    {
        ActionType = PowerBrokerActionType.SetWhitelistedRegistryValue, SnapshotId = snapshotId, OptimizerId = optimizerId, SubKeyPath = path,
        ValueName = name, ValueKind = RegistryValueKind.DWord, ValueData = valueData, DeleteValue = deleteValue, ExpectedCurrentValue = expectedCurrent, IsRestore = isRestore
    };
}
