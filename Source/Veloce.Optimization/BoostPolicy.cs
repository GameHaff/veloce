using System;
using System.Collections.Generic;
using System.Linq;
using Veloce.Core.Configuration;
using Veloce.Core.Models;

namespace Veloce.Optimization
{
    /// <summary>
    /// Enforces separation between session-scoped game boosts and persistent global tweaks.
    /// </summary>
    public static class BoostPolicy
    {
        public static bool IsOptimizerEnabledInConfig(string optimizerId, AppConfig config, GameProfile? requestedProfile = null)
        {
            return optimizerId switch
            {
                "PowerPlan" => requestedProfile == null || !string.Equals(requestedProfile.PowerPlanGuid, GameProfile.KeepCurrentPowerPlan, StringComparison.OrdinalIgnoreCase),
                "ProcessPriority" => config.EnableProcessPriorityOptimization &&
                                     (requestedProfile == null || requestedProfile.Priority != ProcessPriorityLevel.Unchanged),
                "TimerResolution" => config.EnableTimerResolutionOptimization,
                "ProcessEcoQos" => config.EnableProcessEcoQosOptimization,
                "MouseAcceleration" => (requestedProfile?.DisableMouseAcceleration == true) || config.EnableMouseAccelerationOptimization,
                "CoreParking" => config.EnableCoreParkingOptimization,
                "GameMode" => config.EnableGameModeOptimization,
                "Registry" => config.EnableRegistryOptimization,
                "GameDvr" => config.EnableGameDvrOptimization,
                "WindowedGameFlip" => config.EnableWindowedGameOptimization,
                "WindowsCopilot" => config.EnableCopilotControl,
                "WindowsRecall" => config.EnableRecallControl,
                "WindowsWidgets" => config.EnableWidgetsControl,
                "BuiltInAppAi" => config.EnableBuiltInAppAiControl,
                "WindowsUpdateDriverPolicy" => config.EnableWindowsUpdateDriverPolicy,
                "WindowsUpdateNoAutoReboot" => config.EnableWindowsUpdateNoAutoReboot,
                "OsTelemetryPolicy" => config.EnableOsTelemetryControl,
                "NvidiaTelemetry" => config.EnableNvidiaTelemetryControl,
                "NetworkDns" => config.EnableNetworkDnsOptimization,
                _ => true
            };
        }

        public static IReadOnlyList<IOptimizer> FilterForScope(
            IEnumerable<IOptimizer> optimizers,
            OptimizationScope scope) =>
            optimizers.Where(opt => opt.Scope == scope).ToArray();

        public static bool RequiresBrokerBatch(IEnumerable<IOptimizer> optimizers, bool isElevated) =>
            !isElevated && optimizers.Count(opt => opt.RequiresElevation && opt is IBatchBrokerCapableOptimizer) >= 1;
    }
}
