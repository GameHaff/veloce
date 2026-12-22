using System;
using System.Collections.Generic;
using Veloce.Core.Logging;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;

namespace Veloce.Core.Recovery
{
    public class CrashRecoveryEngine
    {
        private readonly SnapshotEngine _snapshotEngine;

        public CrashRecoveryEngine(SnapshotEngine snapshotEngine)
        {
            _snapshotEngine = snapshotEngine;
        }

        public bool HasUnfinishedSessions(out List<SnapshotRecord> pendingSnapshots)
        {
            pendingSnapshots = _snapshotEngine.GetActiveUnrestoredSnapshots()
                .FindAll(s => !s.IsPersistent || s.RecoveryRequired);
            if (pendingSnapshots.Count > 0)
            {
                Logger.Warning($"Detected {pendingSnapshots.Count} unfinished optimization sessions from prior run", "CrashRecovery");
                return true;
            }
            return _snapshotEngine.HasUnreadableSnapshots;
        }

        public void DismissSnapshot(string snapshotId)
        {
            var snap = _snapshotEngine.GetSnapshot(snapshotId);
            if (snap is { IsPowerPlanExperiment: false })
            {
                snap.IsActive = false;
                snap.RecoveryRequired = false;
                if (_snapshotEngine.SaveSnapshot(snap))
                    Logger.Info($"Dismissed recovery snapshot [{snapshotId}] without restore", "CrashRecovery");
                else
                    Logger.Warning($"Failed to persist dismissal of recovery snapshot [{snapshotId}]", "CrashRecovery");
            }
        }
    }
}
