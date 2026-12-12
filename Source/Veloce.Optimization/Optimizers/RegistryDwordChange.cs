using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Core.Models;

namespace Veloce.Optimization.Optimizers;

internal static class RegistryDwordChange
{
    public static OptimizationResult Apply(IOptimizer optimizer, SnapshotRecord snapshot, RegistryKey root,
        string path, string name, int desired)
    {
        var before = Read(root, path, name);
        var target = desired.ToString();
        if (before == target) return Result(optimizer, OptimizerStatus.Skipped, "The setting already has the selected value.");
        var item = snapshot.RecordPendingChange(new SnapshotItem
        {
            Category = optimizer.Id,
            TargetName = name,
            BeforeValue = before,
            TargetValue = target
        });
        using (var key = root.CreateSubKey(path) ?? throw new InvalidOperationException($"Registry key '{path}' is unavailable."))
        {
            try
            {
                key.SetValue(name, desired, RegistryValueKind.DWord);
            }
            catch
            {
                string observed = before;
                try { observed = Read(root, path, name); } catch { }
                item.RecordObservedValue(observed, false);
                throw;
            }
        }

        var actual = Read(root, path, name);
        item.RecordObservedValue(actual, actual == target);
        var result = Result(optimizer, item.Status, actual == target ? "Verified registry change." : "Could not verify registry change.");
        result.BeforeValue = before;
        result.TargetValue = target;
        result.ActualValue = actual;
        return result;
    }

    public static OptimizationResult Restore(IOptimizer optimizer, SnapshotRecord snapshot, RegistryKey root,
        string path, string name)
    {
        var item = snapshot.Items.FirstOrDefault(candidate => candidate.Category == optimizer.Id &&
            candidate.TargetName == name && candidate.NeedsRestore);
        if (item == null) return Result(optimizer, OptimizerStatus.Skipped, "No registry change requires restoration.");
        var current = Read(root, path, name);
        if (current == item.BeforeValue)
        {
            var satisfied = Result(optimizer, OptimizerStatus.Skipped, "The original registry value is already present.");
            satisfied.RestoreAlreadySatisfied = true;
            return satisfied;
        }
        if (RestoreValueGuard.Check(optimizer, item, current) is { } guarded) return guarded;

        using (var key = root.OpenSubKey(path, writable: true) ?? throw new InvalidOperationException("Registry key is unavailable."))
        {
            if (item.BeforeValue.Length == 0)
                key.DeleteValue(name, throwOnMissingValue: false);
            else if (int.TryParse(item.BeforeValue, out int original))
                key.SetValue(name, original, RegistryValueKind.DWord);
            else
                return Result(optimizer, OptimizerStatus.Failed, "The original registry value in the snapshot is invalid.");
        }

        bool restored = Read(root, path, name) == item.BeforeValue;
        return Result(optimizer, restored ? OptimizerStatus.Success : OptimizerStatus.Failed,
            restored ? "Verified registry restoration." : "Could not verify registry restoration.");
    }

    internal static string Read(RegistryKey root, string path, string name)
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

    internal static OptimizationResult Result(IOptimizer optimizer, OptimizerStatus status, string message,
        string? before = null, string? target = null, string? actual = null, bool alreadySatisfied = false) =>
        CreateResult(optimizer, status, message, before, target, actual, alreadySatisfied);

    private static OptimizationResult CreateResult(IOptimizer optimizer, OptimizerStatus status, string message,
        string? before, string? target, string? actual, bool alreadySatisfied)
    {
        var result = new OptimizationResult
        {
            OptimizerName = optimizer.Name, RiskLevel = optimizer.RiskLevel, Status = status, Message = message,
            RestoreAlreadySatisfied = alreadySatisfied
        };
        if (before != null) result.BeforeValue = before;
        if (target != null) result.TargetValue = target;
        if (actual != null) result.ActualValue = actual;
        return result;
    }

    internal static Task<string> QueryTextAsync(bool supported, string unsupportedText, Func<string> query)
    {
        if (!supported) return Task.FromResult(unsupportedText);
        try { return Task.FromResult(query()); }
        catch { return Task.FromResult("Unknown"); }
    }

    internal static Task<OptimizationResult> RestoreItemAsync(IOptimizer optimizer, SnapshotRecord snapshot,
        RegistryKey root, string path, string name, SnapshotItem item)
    {
        if (!item.NeedsRestore)
            return Task.FromResult(Result(optimizer, OptimizerStatus.Skipped, "No registry change requires restoration."));
        var current = Read(root, path, name);
        if (current == item.BeforeValue)
            return Task.FromResult(Result(optimizer, OptimizerStatus.Skipped,
                "The original registry value is already present.", alreadySatisfied: true));
        if (RestoreValueGuard.Check(optimizer, item, current) is { } guarded)
            return Task.FromResult(guarded);
        using (var key = root.OpenSubKey(path, writable: true) ?? throw new InvalidOperationException("Registry key is unavailable."))
        {
            if (item.BeforeValue.Length == 0)
                key.DeleteValue(name, throwOnMissingValue: false);
            else if (int.TryParse(item.BeforeValue, out int original))
                key.SetValue(name, original, RegistryValueKind.DWord);
            else
                return Task.FromResult(Result(optimizer, OptimizerStatus.Failed, "The original registry value in the snapshot is invalid."));
        }
        bool restored = Read(root, path, name) == item.BeforeValue;
        return Task.FromResult(Result(optimizer, restored ? OptimizerStatus.Success : OptimizerStatus.Failed,
            restored ? "Verified registry restoration." : "Could not verify registry restoration."));
    }

    internal static async Task<OptimizationResult> RestoreMatchingItemsAsync(IOptimizer optimizer, SnapshotRecord snapshot,
        Func<SnapshotItem, Task<OptimizationResult>> restoreItem, string noneMessage,
        string? successMessage = null, string? alreadyMessage = null)
    {
        var items = snapshot.Items.Where(i => i.Category == optimizer.Id && i.NeedsRestore).ToList();
        if (items.Count == 0)
            return Result(optimizer, OptimizerStatus.Skipped, noneMessage);
        OptimizationResult? last = null;
        foreach (var item in items)
        {
            last = await restoreItem(item).ConfigureAwait(false);
            if (last.Status == OptimizerStatus.Failed) return last;
        }
        if (last!.Status == OptimizerStatus.Success && successMessage != null)
            return Result(optimizer, OptimizerStatus.Success, successMessage);
        if (last.RestoreAlreadySatisfied && alreadyMessage != null)
            return Result(optimizer, OptimizerStatus.Skipped, alreadyMessage, alreadySatisfied: true);
        return last;
    }
}
