using System;
using System.Collections.Generic;
using System.Linq;

namespace Veloce.Core.Models
{
    /// <summary>
    /// Identifies a user-facing boost preset. This is the single source of truth
    /// shared by the dashboard, boost view and diagnostics: every surface that
    /// talks about a preset reads the same <see cref="BoostPresetDefinition"/>.
    /// The preset maps to an existing <see cref="PerformanceProfileType"/> value;
    /// no new profile enum values are introduced.
    /// </summary>
    public enum BoostPresetId
    {
        SafeGamingRecommended,
        LowLatencyMaxPerformance
    }

    /// <summary>
    /// A preset definition: which profile to run and which optimizer ids are
    /// in scope. Audit ids (HAGS/HPET/BCD) never appear here because audits
    /// are read-only and cannot be applied. CoreParking stays excluded from
    /// every preset by design (see veloce-프리셋-항목-목록.md §5); its write
    /// now goes through the PowerBroker like the power plan change.
    /// </summary>
    public sealed class BoostPresetDefinition
    {
        public BoostPresetId Id { get; init; }
        public string NameKey { get; init; } = "";
        public string DescriptionKey { get; init; } = "";
        public string CautionKey { get; init; } = "";
        public IReadOnlyList<string> OptimizerIds { get; init; } = Array.Empty<string>();
        public PerformanceProfileType ProfileType { get; init; }

        public bool ContainsOptimizer(string optimizerId) =>
            OptimizerIds.Contains(optimizerId, StringComparer.Ordinal);
    }

    /// <summary>
    /// The single registry of boost presets. Dashboard, boost and diagnostics
    /// must use <see cref="All"/> / <see cref="Get(BoostPresetId)"/> instead of
    /// redefining preset contents locally.
    /// </summary>
    public static class BoostPresets
    {
        private static readonly IReadOnlyList<BoostPresetDefinition> _all = new[]
        {
            new BoostPresetDefinition
            {
                Id = BoostPresetId.SafeGamingRecommended,
                NameKey = "Boost_Preset_SafeGaming_Name",
                DescriptionKey = "Boost_Preset_SafeGaming_Desc",
                CautionKey = "",
                OptimizerIds = new[] { "PowerPlan", "ProcessPriority", "GameMode", "Registry" },
                ProfileType = PerformanceProfileType.Gaming
            },
            new BoostPresetDefinition
            {
                Id = BoostPresetId.LowLatencyMaxPerformance,
                NameKey = "Boost_Preset_LowLatency_Name",
                DescriptionKey = "Boost_Preset_LowLatency_Desc",
                CautionKey = "Boost_Preset_LowLatency_Caution",
                OptimizerIds = new[] { "PowerPlan", "ProcessPriority", "GameMode", "Registry", "TimerResolution" },
                ProfileType = PerformanceProfileType.Aggressive
            }
        };

        public static IReadOnlyList<BoostPresetDefinition> All => _all;

        public static BoostPresetDefinition Get(BoostPresetId id)
        {
            var preset = _all.FirstOrDefault(candidate => candidate.Id == id);
            if (preset == null)
                throw new ArgumentOutOfRangeException(nameof(id), id, "Unknown boost preset id.");
            return preset;
        }

        public static bool TryGet(BoostPresetId id, out BoostPresetDefinition? preset)
        {
            preset = _all.FirstOrDefault(candidate => candidate.Id == id);
            return preset != null;
        }

        public static BoostPresetDefinition? FromProfileType(PerformanceProfileType profileType) =>
            _all.FirstOrDefault(candidate => candidate.ProfileType == profileType);
    }
}
