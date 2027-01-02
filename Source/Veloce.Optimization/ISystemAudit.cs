using System.Threading.Tasks;
using Veloce.Core.Models;

namespace Veloce.Optimization
{
    public interface ISystemAudit
    {
        string Id { get; }
        string Name { get; }
        string Description { get; }
        OptimizationRiskLevel RiskLevel { get; }
        string CategoryKey => "Audit";
        string TechnicalTarget => string.Empty;
        bool RequiresReboot => false;

        bool IsSupported();
        Task<string> QueryCurrentValueAsync();

        async Task<OptimizerLiveState> QueryLiveStateAsync()
        {
            if (!IsSupported())
                return new OptimizerLiveState(OptimizerLiveStatus.Unsupported, "Unsupported");
            string current = await QueryCurrentValueAsync().ConfigureAwait(false);
            return new OptimizerLiveState(OptimizerLiveStatus.Default, current, current);
        }

        Task<OptimizationResult> AuditAsync();
    }
}
