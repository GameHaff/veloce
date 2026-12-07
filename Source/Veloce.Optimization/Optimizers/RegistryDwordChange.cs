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

    private static string Read(RegistryKey root, string path, string name)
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

    private static OptimizationResult Result(IOptimizer optimizer, OptimizerStatus status, string message) =>
        new() { OptimizerName = optimizer.Name, RiskLevel = optimizer.RiskLevel, Status = status, Message = message };
}
