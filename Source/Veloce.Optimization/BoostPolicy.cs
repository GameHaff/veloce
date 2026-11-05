using System;
using System.Collections.Generic;
using Veloce.Core.Configuration;
using Veloce.Core.Models;

namespace Veloce.Optimization
{
    /// <summary>What a boost does with one optimizer.</summary>
    public enum BoostItemState
    {
        /// <summary>The optimizer runs.</summary>
        Apply,
        /// <summary>Turned off by the user (Settings or the Boost screen).</summary>
        DisabledByUser,
        /// <summary>Its risk level is above what the profile allows.</summary>
        BlockedByProfile
    }

    /// <summary>
    /// The single rule set deciding which optimizers a boost applies: the user's on/off switch per
    /// optimizer and the profile's maximum risk level. BoostEngine and the Boost screen both use it,
    /// so what the screen shows is exactly what a boost does.
    /// </summary>
    public static class BoostPolicy
    {
        /// <summary>Profiles offered in the UI. Aggressive/Experimental behave like Gaming (all risk levels).</summary>
        public static readonly IReadOnlyList<PerformanceProfileType> SelectableProfiles = new[]
        {
            PerformanceProfileType.Safe,
            PerformanceProfileType.Balanced,
            PerformanceProfileType.Gaming
        };

        /// <summary>Safe applies only Safe optimizers, Balanced adds Advanced ones, Gaming and above allow all.</summary>
        public static OptimizationRiskLevel MaxRisk(PerformanceProfileType profile) => profile switch
        {
            PerformanceProfileType.Safe => OptimizationRiskLevel.Safe,
            PerformanceProfileType.Balanced => OptimizationRiskLevel.Advanced,
            _ => OptimizationRiskLevel.Experimental
        };

        /// <summary>True when the user can switch this optimizer on or off.</summary>
        public static bool CanToggle(string optimizerId) => optimizerId switch
        {
            "PowerPlan" or "ProcessPriority" or "GameMode" or "Registry" or "CoreParking" or "TimerResolution" => true,
            _ => false
        };

        public static bool IsEnabled(string optimizerId, AppConfig config) => optimizerId switch
        {
            "PowerPlan" => config.EnablePowerPlanOptimization,
            "ProcessPriority" => config.EnableProcessPriorityOptimization,
            "GameMode" => config.EnableGameModeOptimization,
            "Registry" => config.EnableRegistryOptimization,
            "CoreParking" => config.EnableCoreParkingOptimization,
            "TimerResolution" => config.EnableTimerResolutionOptimization,
            _ => true
        };

        public static void SetEnabled(string optimizerId, AppConfig config, bool enabled)
        {
            switch (optimizerId)
            {
                case "PowerPlan": config.EnablePowerPlanOptimization = enabled; break;
                case "ProcessPriority": config.EnableProcessPriorityOptimization = enabled; break;
                case "GameMode": config.EnableGameModeOptimization = enabled; break;
                case "Registry": config.EnableRegistryOptimization = enabled; break;
                case "CoreParking": config.EnableCoreParkingOptimization = enabled; break;
                case "TimerResolution": config.EnableTimerResolutionOptimization = enabled; break;
                default: throw new ArgumentException($"Optimizer '{optimizerId}' cannot be switched off.", nameof(optimizerId));
            }
        }

        public static BoostItemState GetState(string optimizerId, OptimizationRiskLevel risk, PerformanceProfileType profile, AppConfig config)
        {
            if (!IsEnabled(optimizerId, config)) return BoostItemState.DisabledByUser;
            if (risk > MaxRisk(profile)) return BoostItemState.BlockedByProfile;
            return BoostItemState.Apply;
        }
    }
}
