using System;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Native;

namespace Veloce.Optimization.Optimizers
{
    /// <summary>What the elevation boundary needs to corroborate one power scheme change.</summary>
    public sealed record PowerSchemeSetContext(string SnapshotId, Guid ExpectedActiveSchemeGuid, bool IsRestore);

    /// <summary>Applies one active power scheme change, directly or through the elevated broker.</summary>
    public interface IPowerSchemeSetter
    {
        uint SetActiveScheme(Guid schemeGuid, PowerSchemeSetContext context);

        Task<uint> SetActiveSchemeAsync(Guid schemeGuid, PowerSchemeSetContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(SetActiveScheme(schemeGuid, context));
    }

    /// <summary>
    /// Writes the processor core-parking min-cores percent of one scheme,
    /// directly when elevated or through the elevated broker otherwise.
    /// The snapshot record describing the change must already be persisted.
    /// </summary>
    public interface ICoreParkingSetter
    {
        uint SetCoreParkingMinCores(Guid schemeGuid, uint targetPercent, uint expectedPercent, string snapshotId);
    }

    /// <summary>Applies the change in-process. Used when the process already runs elevated.</summary>
    public sealed class NativePowerSchemeSetter : IPowerSchemeSetter
    {
        public uint SetActiveScheme(Guid schemeGuid, PowerSchemeSetContext context) =>
            NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref schemeGuid);
    }
}
