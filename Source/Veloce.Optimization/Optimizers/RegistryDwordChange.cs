using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;

namespace Veloce.Optimization.Optimizers;

internal static class RegistryDwordChange
{
    public static OptimizationResult Apply(
        IOptimizer optimizer,
        SnapshotRecord snapshot,
        RegistryKey root,
        string path,
        string name,
        int desired)
    {
        return ApplyAsync(optimizer, snapshot, root, path, name, desired, brokerClient: null)
            .GetAwaiter().GetResult();
    }

    public static async Task<OptimizationResult> ApplyAsync(
        IOptimizer optimizer,
        SnapshotRecord snapshot,
        RegistryKey root,
        string path,
        string name,
        int desired,
        PowerBrokerClient? brokerClient = null)
    {
        var before = Read(root, path, name);
        var target = desired.ToString();
        if (before == target)
            return Result(optimizer, OptimizerStatus.Skipped, "The setting already has the selected value.");

        var item = snapshot.RecordPendingChange(new SnapshotItem
        {
            Category = optimizer.Id,
            TargetName = name,
            BeforeValue = before,
            TargetValue = target
        });

        try
        {
            if (ShouldUseBroker(root))
            {
                var client = brokerClient ?? new PowerBrokerClient();
                var action = new PowerBrokerActionItem
                {
                    ActionType = PowerBrokerActionType.SetWhitelistedRegistryValue,
                    SnapshotId = snapshot.Id,
                    OptimizerId = optimizer.Id,
                    SubKeyPath = path,
                    ValueName = name,
                    ValueKind = RegistryValueKind.DWord,
                    ValueData = target,
                    ExpectedCurrentValue = before,
                    IsRestore = false
                };

                var brokerResult = await client.ExecuteBatchAsync(new[] { action }).ConfigureAwait(false);
                if (brokerResult.Outcome != PowerBrokerOutcome.Applied)
                    throw new InvalidOperationException(string.IsNullOrWhiteSpace(brokerResult.Message)
                        ? "The elevated broker refused or failed the registry change."
                        : brokerResult.Message);
            }
            else
            {
                using var key = root.CreateSubKey(path)
                    ?? throw new InvalidOperationException($"Registry key '{path}' is unavailable.");
                key.SetValue(name, desired, RegistryValueKind.DWord);
            }
        }
        catch
        {
            string observed = before;
            try { observed = Read(root, path, name); } catch { }
            item.RecordObservedValue(observed, false);
            throw;
        }

        var actual = Read(root, path, name);
        item.RecordObservedValue(actual, actual == target);
        var result = Result(optimizer, item.Status, actual == target ? "Verified registry change." : "Could not verify registry change.");
        result.BeforeValue = before;
        result.TargetValue = target;
        result.ActualValue = actual;
        return result;
    }

    public static PreparedBrokerChange? PrepareHklmApply(
        IOptimizer optimizer,
        SnapshotRecord snapshot,
        string path,
        string name,
        int desired)
    {
        var before = Read(Registry.LocalMachine, path, name);
        var target = desired.ToString();
        if (before == target) return null;

        var item = snapshot.RecordPendingChange(new SnapshotItem
        {
            Category = optimizer.Id,
            TargetName = name,
            BeforeValue = before,
            TargetValue = target
        });

        var action = new PowerBrokerActionItem
        {
            ActionType = PowerBrokerActionType.SetWhitelistedRegistryValue,
            SnapshotId = snapshot.Id,
            OptimizerId = optimizer.Id,
            SubKeyPath = path,
            ValueName = name,
            ValueKind = RegistryValueKind.DWord,
            ValueData = target,
            ExpectedCurrentValue = before,
            IsRestore = false
        };

        return new PreparedBrokerChange(optimizer, item, action);
    }

    public static OptimizationResult FinalizeHklmBatchApply(
        IOptimizer optimizer,
        IReadOnlyList<(string Path, string Name, PreparedBrokerChange Change)> entries,
        IReadOnlyList<PowerBrokerActionResult> actionResults)
    {
        if (entries.Count == 0)
            return Result(optimizer, OptimizerStatus.Skipped, "The setting already has the selected value.");

        bool allVerified = true;
        string firstBefore = entries[0].Change.SnapshotItem.BeforeValue;
        string firstTarget = entries[0].Change.SnapshotItem.TargetValue;
        string lastActual = string.Empty;
        string? firstError = null;

        for (int i = 0; i < entries.Count; i++)
        {
            var (path, name, change) = entries[i];
            string actual = change.SnapshotItem.BeforeValue;
            try { actual = Read(Registry.LocalMachine, path, name); } catch { }
            bool ok = actual == change.SnapshotItem.TargetValue;
            change.SnapshotItem.RecordObservedValue(actual, ok);
            lastActual = actual;
            if (!ok)
            {
                allVerified = false;
                firstError ??= actionResults.ElementAtOrDefault(i)?.Message;
            }
        }

        var result = Result(
            optimizer,
            allVerified ? OptimizerStatus.Success : OptimizerStatus.Failed,
            allVerified ? "Verified registry change." : (firstError ?? "Could not verify registry change."));
        result.BeforeValue = firstBefore;
        result.TargetValue = firstTarget;
        result.ActualValue = lastActual;
        return result;
    }

    public static OptimizationResult Restore(
        IOptimizer optimizer,
        SnapshotRecord snapshot,
        RegistryKey root,
        string path,
        string name)
    {
        return RestoreAsync(optimizer, snapshot, root, path, name, brokerClient: null)
            .GetAwaiter().GetResult();
    }

    public static Task<OptimizationResult> RestoreAsync(
        IOptimizer optimizer,
        SnapshotRecord snapshot,
        RegistryKey root,
        string path,
        string name,
        PowerBrokerClient? brokerClient = null)
    {
        var item = snapshot.Items.FirstOrDefault(candidate =>
            candidate.Category == optimizer.Id &&
            candidate.TargetName == name &&
            candidate.NeedsRestore);
        if (item == null)
            return Task.FromResult(Result(optimizer, OptimizerStatus.Skipped, "No registry change requires restoration."));

        return RestoreItemAsync(optimizer, snapshot, root, path, name, item, brokerClient);
    }

    public static async Task<OptimizationResult> RestoreItemAsync(
        IOptimizer optimizer,
        SnapshotRecord snapshot,
        RegistryKey root,
        string path,
        string name,
        SnapshotItem item,
        PowerBrokerClient? brokerClient = null)
    {
        if (!item.NeedsRestore)
            return Result(optimizer, OptimizerStatus.Skipped, "No registry change requires restoration.");

        var current = Read(root, path, name);
        if (current == item.BeforeValue)
        {
            var satisfied = Result(optimizer, OptimizerStatus.Skipped, "The original registry value is already present.");
            satisfied.RestoreAlreadySatisfied = true;
            return satisfied;
        }

        if (RestoreValueGuard.Check(optimizer, item, current) is { } guarded)
            return guarded;

        if (item.BeforeValue.Length != 0 && !int.TryParse(item.BeforeValue, out _))
            return Result(optimizer, OptimizerStatus.Failed, "The original registry value in the snapshot is invalid.");

        if (ShouldUseBroker(root))
        {
            var client = brokerClient ?? new PowerBrokerClient();
            var action = new PowerBrokerActionItem
            {
                ActionType = PowerBrokerActionType.SetWhitelistedRegistryValue,
                SnapshotId = snapshot.Id,
                OptimizerId = optimizer.Id,
                SubKeyPath = path,
                ValueName = name,
                ValueKind = RegistryValueKind.DWord,
                ValueData = item.BeforeValue,
                DeleteValue = item.BeforeValue.Length == 0,
                ExpectedCurrentValue = current,
                IsRestore = true
            };

            var brokerResult = await client.ExecuteBatchAsync(new[] { action }).ConfigureAwait(false);
            if (brokerResult.Outcome != PowerBrokerOutcome.Applied)
            {
                return Result(optimizer, OptimizerStatus.Failed,
                    string.IsNullOrWhiteSpace(brokerResult.Message)
                        ? "Could not verify registry restoration."
                        : brokerResult.Message);
            }
        }
        else
        {
            using var key = root.OpenSubKey(path, writable: true)
                ?? throw new InvalidOperationException("Registry key is unavailable.");
            if (item.BeforeValue.Length == 0)
                key.DeleteValue(name, throwOnMissingValue: false);
            else
                key.SetValue(name, int.Parse(item.BeforeValue), RegistryValueKind.DWord);
        }

        bool restored = Read(root, path, name) == item.BeforeValue;
        return Result(optimizer, restored ? OptimizerStatus.Success : OptimizerStatus.Failed,
            restored ? "Verified registry restoration." : "Could not verify registry restoration.");
    }

    public static string Read(RegistryKey root, string path, string name)
    {
        using var key = root.OpenSubKey(path);
        var value = key?.GetValue(name);
        return value switch
        {
            null => string.Empty,
            int number => number.ToString(),
            _ => throw new InvalidOperationException($"{name} is not a DWORD.")
        };
    }

    private static bool ShouldUseBroker(RegistryKey root) =>
        root == Registry.LocalMachine && !PowerBrokerClient.IsElevated();

    private static OptimizationResult Result(IOptimizer optimizer, OptimizerStatus status, string message) =>
        new() { OptimizerName = optimizer.Name, RiskLevel = optimizer.RiskLevel, Status = status, Message = message };
}
