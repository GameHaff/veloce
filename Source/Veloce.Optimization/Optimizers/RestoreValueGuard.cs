using Veloce.Core.Models;

namespace Veloce.Optimization.Optimizers;

internal static class RestoreValueGuard
{
    /// <summary>Returns a finished result when restoration must leave the observed value in place.</summary>
    public static OptimizationResult? Check(IOptimizer optimizer, SnapshotItem item, string observedValue, string? ownedValue = null)
    {
        if (item.AuthorizeConflictDecision && item.LastConflictDecision is { } decision)
        {
            if (!string.Equals(decision.ExpectedCurrentValue, observedValue, StringComparison.OrdinalIgnoreCase))
                return Conflict(optimizer, observedValue, "The setting changed after the value was shown. Review it again.");

            return decision.KeepCurrentValue ? new OptimizationResult
            {
                OptimizerName = optimizer.Name,
                RiskLevel = optimizer.RiskLevel,
                Status = OptimizerStatus.Skipped,
                RestoreExternalValueKept = true
            } : null;
        }

        return (ownedValue == null ? item.MatchesAppliedValue(observedValue) :
            string.Equals(ownedValue, observedValue, StringComparison.OrdinalIgnoreCase)) ? null :
            Conflict(optimizer, observedValue, "The setting changed outside Veloce. Review the conflict before restoring it.");
    }

    private static OptimizationResult Conflict(IOptimizer optimizer, string observedValue, string message) => new()
    {
        OptimizerName = optimizer.Name,
        RiskLevel = optimizer.RiskLevel,
        Status = OptimizerStatus.Failed,
        Message = message,
        RestoreConflictValue = observedValue
    };
}
