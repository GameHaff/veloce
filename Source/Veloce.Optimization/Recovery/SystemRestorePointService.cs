using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Localization;
using Veloce.Core.Logging;
using Veloce.Core.Models;
using Veloce.Core.Recovery;
using Veloce.Optimization.Optimizers;

namespace Veloce.Optimization.Recovery
{
    public sealed record RestorePointResult(RestorePointOutcome Outcome, string MessageKey, string Message, string Detail);

    /// <summary>
    /// Creates Windows system restore points before destructive work. The
    /// creation itself runs elevated through the PowerBroker whitelist
    /// operation; every attempt is recorded in the per-user history that the
    /// unified change ledger reads.
    /// </summary>
    public sealed class SystemRestorePointService
    {
        private readonly BrokerPowerSchemeSetter _broker;
        private readonly Func<string, CancellationToken, Task<(string Outcome, string Message)>>? _creatorOverride;

        public SystemRestorePointService() : this(new BrokerPowerSchemeSetter(), null) { }

        internal SystemRestorePointService(BrokerPowerSchemeSetter broker,
            Func<string, CancellationToken, Task<(string Outcome, string Message)>>? creatorOverride)
        {
            _broker = broker;
            _creatorOverride = creatorOverride;
        }

        public async Task<RestorePointResult> CreateRestorePointAsync(
            string description, CancellationToken cancellationToken = default)
        {
            string clean = new string((string.IsNullOrWhiteSpace(description)
                ? "Veloce System Checkpoint" : description.Trim())
                .Where(ch => !char.IsControl(ch) && ch is not ('\\' or '"' or '\'')).ToArray());
            if (string.IsNullOrWhiteSpace(clean)) clean = "Veloce System Checkpoint";
            string sanitized = clean.Length <= 64 ? clean : clean[..64];

            RestorePointOutcome outcome;
            string detail;
            if (!OperatingSystem.IsWindows() && _creatorOverride == null)
            {
                outcome = RestorePointOutcome.Unsupported;
                detail = "System restore points require Windows.";
            }
            else
            {
                try
                {
                    var (outcomeName, message) = _creatorOverride != null
                        ? await _creatorOverride(sanitized, cancellationToken).ConfigureAwait(false)
                        : await _broker.CreateRestorePointAsync(sanitized, cancellationToken).ConfigureAwait(false);
                    detail = message;
                    outcome = Enum.TryParse<RestorePointOutcome>(outcomeName, ignoreCase: true, out var parsed)
                        ? parsed : RestorePointOutcome.Failed;
                }
                catch (OperationCanceledException ex) { outcome = RestorePointOutcome.ElevationCancelled; detail = ex.Message; }
                catch (Exception ex) { outcome = ClassifyErrorMessage(ex.Message); detail = ex.Message; }
            }

            var built = BuildResult(sanitized, outcome, detail);
            try
            {
                RestorePointHistory.Append(new RestorePointRecord
                {
                    Description = sanitized,
                    Outcome = built.Outcome,
                    Message = built.Message,
                    CreatedAtUtc = DateTime.UtcNow
                });
            }
            catch (Exception ex)
            {
                Logger.Warning($"Failed to record restore point history: {ex.Message}", "SystemRestorePoint");
            }
            return built;
        }

        private static RestorePointOutcome ClassifyErrorMessage(string msg) =>
            msg.Contains("disabled", StringComparison.OrdinalIgnoreCase) || msg.Contains("1058")
                ? RestorePointOutcome.SystemProtectionDisabled
            : msg.Contains("frequency", StringComparison.OrdinalIgnoreCase)
                ? RestorePointOutcome.FrequencyLimitReached
            : msg.Contains("cancel", StringComparison.OrdinalIgnoreCase)
                ? RestorePointOutcome.ElevationCancelled
            : RestorePointOutcome.Failed;

        private static RestorePointResult BuildResult(string description, RestorePointOutcome outcome, string detail)
        {
            var loc = LocalizationManager.Instance;
            (string key, string msg) = outcome switch
            {
                RestorePointOutcome.Created => ("RestorePoint_Created",
                    string.Format(loc["RestorePoint_Created"], description)),
                RestorePointOutcome.SystemProtectionDisabled => ("RestorePoint_Disabled", loc["RestorePoint_Disabled"]),
                RestorePointOutcome.FrequencyLimitReached => ("RestorePoint_FrequencyLimit", loc["RestorePoint_FrequencyLimit"]),
                RestorePointOutcome.ElevationCancelled => ("RestorePoint_Cancelled", loc["RestorePoint_Cancelled"]),
                RestorePointOutcome.Unsupported => ("RestorePoint_Unsupported", loc["RestorePoint_Unsupported"]),
                _ => ("RestorePoint_Failed", string.Format(loc["RestorePoint_Failed"], detail))
            };
            return new RestorePointResult(outcome, key, msg, detail);
        }
    }
}
