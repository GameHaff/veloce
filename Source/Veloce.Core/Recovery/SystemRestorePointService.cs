using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Localization;
using Veloce.Core.Logging;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;
using Veloce.Core.Storage;

namespace Veloce.Core.Recovery;

public sealed record RestorePointResult(RestorePointOutcome Outcome, string MessageKey, string Message, string Detail);

public sealed class SystemRestorePointService
{
    private static readonly object HistoryLock = new();
    private readonly PowerBrokerClient _brokerClient;
    private readonly Func<string, (RestorePointOutcome Outcome, string Message)>? _elevatedOverride;

    public SystemRestorePointService() : this(new PowerBrokerClient(), null) { }

    internal SystemRestorePointService(PowerBrokerClient brokerClient, Func<string, (RestorePointOutcome Outcome, string Message)>? elevatedOverride = null) =>
        (_brokerClient, _elevatedOverride) = (brokerClient, elevatedOverride);

    public static IReadOnlyList<RestorePointRecord> ReadHistory()
    {
        lock (HistoryLock)
        {
            try { return AtomicFileStore.ReadJsonOrDefault<List<RestorePointRecord>>(VeloceDataPaths.GetManagementBackupPath("restore-points.json")) ?? []; }
            catch (Exception ex) { Logger.Warning($"Failed to read restore point history: {ex.Message}", "SystemRestorePoint"); return Array.Empty<RestorePointRecord>(); }
        }
    }

    public async Task<RestorePointResult> CreateRestorePointAsync(string description, CancellationToken cancellationToken = default)
    {
        string clean = new string((string.IsNullOrWhiteSpace(description) ? "Veloce System Checkpoint" : description).Where(ch => !char.IsControl(ch) && ch is not ('\\' or '"' or '\'')).ToArray()).Trim();
        string sanitized = (clean.Length <= 64 ? clean : clean[..64]).Trim();
        if (string.IsNullOrWhiteSpace(sanitized)) sanitized = "Veloce System Checkpoint";
        if (!OperatingSystem.IsWindows() && _elevatedOverride == null) return BuildResult(sanitized, RestorePointOutcome.Unsupported, "System restore points require Windows.");

        RestorePointOutcome outcome; string detail;
        try
        {
            if (_brokerClient.IsElevatedInstance)
                (outcome, detail) = await Task.Run(() => (_elevatedOverride ?? ElevatedActionExecutor.ExecuteCreateRestorePointCore)(sanitized), cancellationToken).ConfigureAwait(false);
            else
            {
                var br = await _brokerClient.ExecuteBatchAsync([new PowerBrokerActionItem { ActionType = PowerBrokerActionType.CreateSystemRestorePoint, RestorePointDescription = sanitized }], cancellationToken).ConfigureAwait(false);
                var ar = br.ActionResults.FirstOrDefault();
                detail = ar?.Message ?? br.Message;
                outcome = br.Outcome == PowerBrokerOutcome.Applied ? RestorePointOutcome.Created : Enum.TryParse<RestorePointOutcome>(ar?.ObservedValue, ignoreCase: true, out var parsed) ? parsed : RestorePointOutcome.Failed;
            }
        }
        catch (OperationCanceledException ex) { outcome = RestorePointOutcome.ElevationCancelled; detail = cancellationToken.IsCancellationRequested ? "Operation cancelled by caller." : ex.Message; }
        catch (Exception ex) { outcome = ClassifyErrorMessage(ex.Message); detail = ex.Message; }

        var built = BuildResult(sanitized, outcome, detail);
        try
        {
            lock (HistoryLock)
            {
                string path = VeloceDataPaths.GetManagementBackupPath("restore-points.json");
                var existing = System.IO.File.Exists(path)
                    ? AtomicFileStore.ReadJsonOrDefault<List<RestorePointRecord>>(path) ?? []
                    : [];
                existing.Insert(0, new RestorePointRecord { Description = sanitized, Outcome = built.Outcome, Message = built.Message, CreatedAtUtc = DateTime.UtcNow });
                if (existing.Count > 100) existing.RemoveRange(100, existing.Count - 100);
                AtomicFileStore.WriteJsonAtomic(path, existing);
            }
        }
        catch (Exception ex) { Logger.Warning($"Failed to record restore point history: {ex.Message}", "SystemRestorePoint"); }
        return built;
    }

    private static RestorePointOutcome ClassifyErrorMessage(string msg) =>
        msg.Contains("disabled", StringComparison.OrdinalIgnoreCase) || msg.Contains("1058", StringComparison.OrdinalIgnoreCase) ? RestorePointOutcome.SystemProtectionDisabled :
        msg.Contains("frequency", StringComparison.OrdinalIgnoreCase) || msg.Contains("24 hour", StringComparison.OrdinalIgnoreCase) ||
        msg.Contains("24-hour", StringComparison.OrdinalIgnoreCase) || msg.Contains("0x800423F3", StringComparison.OrdinalIgnoreCase) ? RestorePointOutcome.FrequencyLimitReached :
        msg.Contains("cancel", StringComparison.OrdinalIgnoreCase) ? RestorePointOutcome.ElevationCancelled : RestorePointOutcome.Failed;

    private static RestorePointResult BuildResult(string description, RestorePointOutcome outcome, string detail)
    {
        var loc = LocalizationManager.Instance;
        (string key, string msg) = outcome switch
        {
            RestorePointOutcome.Created => ("RestorePoint_Created", string.Format(loc["RestorePoint_Created"], description)),
            RestorePointOutcome.SystemProtectionDisabled => ("RestorePoint_Disabled", loc["RestorePoint_Disabled"]),
            RestorePointOutcome.FrequencyLimitReached => ("RestorePoint_FrequencyLimit", loc["RestorePoint_FrequencyLimit"]),
            RestorePointOutcome.ElevationCancelled => ("RestorePoint_Cancelled", loc["RestorePoint_Cancelled"]),
            RestorePointOutcome.Unsupported => ("RestorePoint_Unsupported", loc["RestorePoint_Unsupported"]),
            _ => ("RestorePoint_Failed", string.Format(loc["RestorePoint_Failed"], detail))
        };
        return new RestorePointResult(outcome, key, msg, detail);
    }
}
