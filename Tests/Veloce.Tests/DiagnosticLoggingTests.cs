using System;
using System.IO;
using System.Linq;
using Veloce.Core.Logging;
using Veloce.Core.Models;
using Veloce.Core.Recovery;
using Veloce.Core.Snapshot;
using Veloce.Core.Storage;
using Xunit;

namespace Veloce.Tests;

public sealed class DiagnosticLoggingTests
{
    [Fact]
    public void SnapshotQuarantine_LogsWarningForUnreadableSnapshotFile()
    {
        using var isolation = new TestDataIsolation("diag-snapshot");
        Directory.CreateDirectory(isolation.SnapshotsDirectory);
        string corruptPath = Path.Combine(isolation.SnapshotsDirectory, "corrupt-diag-snap.json");
        File.WriteAllText(corruptPath, "{ invalid json");

        var engine = new SnapshotEngine(isolation.SnapshotsDirectory);
        int quarantined = engine.QuarantineUnreadableSnapshots();

        Assert.Equal(1, quarantined);
        Assert.Contains(Logger.GetRecentLogs(), entry =>
            entry.Level == LogLevel.Warning
            && entry.Source == "SnapshotEngine"
            && entry.Message.Contains("corrupt-diag-snap.json", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ChangeHistoryAndRestorePoints_LogWarningsForCorruptFilesWithoutThrowing()
    {
        using var isolation = new TestDataIsolation("diag-history");
        Directory.CreateDirectory(VeloceDataPaths.ManagementBackupsDirectory);
        Directory.CreateDirectory(VeloceDataPaths.TaskBackupsDirectory);

        File.WriteAllText(VeloceDataPaths.GetManagementBackupPath("services.json"), "{ broken services json");
        File.WriteAllText(VeloceDataPaths.GetManagementBackupPath("restore-points.json"), "{ broken restore-points json");
        File.WriteAllText(Path.Combine(VeloceDataPaths.TaskBackupsDirectory, "broken-task.json"), "{ broken task json");

        var service = new ChangeHistoryService(new SnapshotEngine(isolation.SnapshotsDirectory));
        var entries = service.GetUnifiedHistory();

        Assert.NotNull(entries);
        var logs = Logger.GetRecentLogs();
        Assert.Contains(logs, e => e.Level == LogLevel.Warning && e.Source == "ChangeHistory" && e.Message.Contains("services.json", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(logs, e => e.Level == LogLevel.Warning && e.Source == "ChangeHistory" && e.Message.Contains("broken-task.json", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(logs, e => e.Level == LogLevel.Warning && e.Source == "SystemRestorePoint" && e.Message.Contains("restore point history", StringComparison.OrdinalIgnoreCase));
    }
}
