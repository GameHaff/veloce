using System;

namespace Veloce.Core.Models
{
    public enum OptimizationRiskLevel
    {
        Safe,
        Advanced,
        Experimental
    }

    public enum OptimizationState
    {
        Idle,
        Detecting,
        Snapshotting,
        Boosting,
        BoostActive,
        Restoring,
        Restored,
        Error,
        RecoveryRequired
    }

    public enum OptimizerStatus
    {
        Success,
        Running,
        Skipped,
        Failed,
        Unsupported
    }

    public enum PerformanceProfileType
    {
        Safe,
        Balanced,
        Gaming,
        Aggressive,
        Experimental
    }

    public enum ProcessPriorityLevel
    {
        Normal,
        AboveNormal,
        High,
        Unchanged
    }

    public enum PackageRecommendation
    {
        Keep,
        Optional,
        Remove,
        Unknown
    }

    public enum ServiceRiskLevel
    {
        Safe,
        LowRisk,
        MediumRisk,
        HighRisk,
        Protected
    }

    public enum LogLevel
    {
        Info,
        Warning,
        Error,
        Debug
    }
}
