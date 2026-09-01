using System;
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

        bool IsSupported();
        Task<string> QueryCurrentValueAsync();
        Task<OptimizationResult> AuditAsync();
    }
}
