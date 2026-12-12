using System;
using System.Collections.Generic;
using Veloce.Core.Models;
using Veloce.Core.Storage;

namespace Veloce.Core.Recovery
{
    /// <summary>Per-user record of restore point creation attempts.</summary>
    public static class RestorePointHistory
    {
        public static IReadOnlyList<RestorePointRecord> Read()
        {
            try
            {
                return AtomicFileStore.ReadJsonOrDefault<List<RestorePointRecord>>(
                    VeloceDataPaths.GetManagementBackupPath("restore-points.json")) ?? [];
            }
            catch { return Array.Empty<RestorePointRecord>(); }
        }

        public static void Append(RestorePointRecord record)
        {
            string path = VeloceDataPaths.GetManagementBackupPath("restore-points.json");
            var existing = AtomicFileStore.ReadJsonOrDefault<List<RestorePointRecord>>(path) ?? [];
            existing.Insert(0, record);
            if (existing.Count > 100) existing.RemoveRange(100, existing.Count - 100);
            AtomicFileStore.WriteJsonAtomic(path, existing);
        }
    }
}
