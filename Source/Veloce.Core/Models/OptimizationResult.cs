using System;
using System.Collections.Generic;
using Veloce.Core.Localization;

namespace Veloce.Core.Models
{
    public class OptimizationResult
    {
        public string OptimizerName { get; set; } = string.Empty;
        public OptimizationRiskLevel RiskLevel { get; set; } = OptimizationRiskLevel.Safe;
        public OptimizerStatus Status { get; set; } = OptimizerStatus.Success;
        public string StatusDisplay => LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase)
            ? (Status switch
            {
                OptimizerStatus.Success => "적용 완료",
                OptimizerStatus.Running => "실행 중",
                OptimizerStatus.Skipped => "건너뜀",
                OptimizerStatus.Failed => "실패",
                OptimizerStatus.Unsupported => "지원되지 않음",
                _ => Status.ToString()
            })
            : Status.ToString();
        public bool RestoreAlreadySatisfied { get; set; }
        public string? RestoreConflictValue { get; set; }
        public bool RestoreExternalValueKept { get; set; }
        public string Message { get; set; } = string.Empty;
        public string? MessageKey { get; set; }
        public string[]? MessageArgs { get; set; }
        public string MessageDisplay => OptimizationMessageLocalizer.Localize(Message, MessageKey, MessageArgs);
        public string BeforeValue { get; set; } = string.Empty;
        public string TargetValue { get; set; } = string.Empty;
        public string ActualValue { get; set; } = string.Empty;
        public TimeSpan Duration { get; set; }
    }

    public sealed record SnapshotRestoreResult(bool SettingsRestored, bool Saved);

    public class BoostSummary
    {
        public string SessionId { get; set; } = string.Empty;
        public string GameName { get; set; } = string.Empty;
        public PerformanceProfileType Profile { get; set; } = PerformanceProfileType.Gaming;
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;
        public int AppliedCount { get; set; }
        public int SkippedCount { get; set; }
        public int FailedCount { get; set; }
        public bool PersistenceFailed { get; set; }
        public List<OptimizationResult> Results { get; set; } = new();
        public SnapshotRecord? Snapshot { get; set; }
        public bool IsSuccessful => FailedCount == 0;
    }
}
