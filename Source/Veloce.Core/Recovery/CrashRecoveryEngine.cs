using System;
using System.Collections.Generic;
using System.Linq;
using Veloce.Core.Logging;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;

namespace Veloce.Core.Recovery;

public class CrashRecoveryEngine
{
    private readonly SnapshotEngine _snapshotEngine;
    private readonly Func<SnapshotRecord, SessionOwnerState> _probeOwner;

    public CrashRecoveryEngine(SnapshotEngine snapshotEngine, Func<SnapshotRecord, SessionOwnerState>? probeOwner = null)
    {
        _snapshotEngine = snapshotEngine;
        _probeOwner = probeOwner ?? SessionOwner.Probe;
    }

    public bool NeedsAttention(SnapshotRecord snapshot)
    {
        if (snapshot.RecoveryRequired && snapshot.RecoveryReasons == RecoveryReason.None)
            snapshot.RecoveryReasons = RecoveryReason.LegacyUnknown;
        if (snapshot.IsRestored) return snapshot.PersistenceFailed || snapshot.RecoveryRequired;
        if (snapshot.RecoveryRequired || snapshot.PersistenceFailed) return true;
        if (!snapshot.IsActive && !snapshot.Items.Any(i => i.IsMutated || i.MutationMayHaveOccurred)) return false;
        if (snapshot.OwnerProcessId == null && snapshot.OwnerStartTimeUtc == null &&
            string.IsNullOrWhiteSpace(snapshot.OwnerExecutablePath))
            snapshot.RecoveryReasons |= RecoveryReason.LegacyUnknown;
        else if (snapshot.OwnerProcessId == null || snapshot.OwnerStartTimeUtc == null ||
            string.IsNullOrWhiteSpace(snapshot.OwnerExecutablePath))
            snapshot.RecoveryReasons |= RecoveryReason.OwnerUnknown;
        else
        {
            var owner = _probeOwner(snapshot);
            if (owner == SessionOwnerState.Alive) return false;
            snapshot.RecoveryReasons |= owner == SessionOwnerState.Ended ? RecoveryReason.OwnerEnded : RecoveryReason.OwnerUnknown;
        }
        // Ended does not assert a crash: normal exit without restore is also possible.
        snapshot.RecoveryRequired = true;
        if (snapshot.Items.Any(i => i.MutationMayHaveOccurred && !i.IsMutated))
            snapshot.RecoveryReasons |= RecoveryReason.IncompleteMutationJournal;
        return true;
    }

    public bool HasUnfinishedSessions(out List<SnapshotRecord> pendingSnapshots)
    {
        pendingSnapshots = _snapshotEngine.GetAllSnapshots().Where(NeedsAttention).ToList();
        if (pendingSnapshots.Count > 0)
            Logger.Warning($"Detected {pendingSnapshots.Count} sessions requiring restore or persistence review", "CrashRecovery");
        return pendingSnapshots.Count > 0;
    }

    public bool DismissSnapshot(string snapshotId)
    {
        var snapshot = _snapshotEngine.GetAllSnapshots().FirstOrDefault(s => s.Id == snapshotId);
        if (snapshot == null || !snapshot.IsRestored || snapshot.RecoveryRequired || snapshot.PersistenceFailed) return false;
        snapshot.IsActive = false;
        return _snapshotEngine.SaveSnapshot(snapshot);
    }
}
