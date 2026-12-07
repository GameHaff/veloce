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

namespace Veloce.Core.Recovery
{
    public sealed record RestorePointResult(
        RestorePointOutcome Outcome,
        string MessageKey,
        string Message,
        string Detail);

    public sealed class SystemRestorePointService
    {
        private readonly PowerBrokerClient _brokerClient;
        private readonly Func<string, (RestorePointOutcome Outcome, string Message)>? _elevatedOverride;

        public SystemRestorePointService()
            : this(new PowerBrokerClient(), null)
        {
        }

        internal SystemRestorePointService(
            PowerBrokerClient brokerClient,
            Func<string, (RestorePointOutcome Outcome, string Message)>? elevatedOverride = null)
        {
            _brokerClient = brokerClient;
            _elevatedOverride = elevatedOverride;
        }

        public static IReadOnlyList<RestorePointRecord> ReadHistory()
        {
            try
            {
                string path = VeloceDataPaths.GetManagementBackupPath("restore-points.json");
                return AtomicFileStore.ReadJsonOrDefault<List<RestorePointRecord>>(path) ?? new List<RestorePointRecord>();
            }
            catch
            {
                return Array.Empty<RestorePointRecord>();
            }
        }

        public async Task<RestorePointResult> CreateRestorePointAsync(
            string description,
            CancellationToken cancellationToken = default)
        {
            string sanitized = SanitizeDescription(description);
            if (!OperatingSystem.IsWindows() && _elevatedOverride == null)
            {
                return BuildResult(sanitized, RestorePointOutcome.Unsupported, "System restore points require Windows.");
            }

            RestorePointOutcome outcome;
            string detail;

            try
            {
                if (_brokerClient.IsElevatedInstance)
                {
                    var result = await Task.Run(
                        () => (_elevatedOverride ?? ElevatedActionExecutor.ExecuteCreateRestorePointCore)(sanitized),
                        cancellationToken).ConfigureAwait(false);
                    outcome = result.Outcome;
                    detail = result.Message;
                }
                else
                {
                    var action = new PowerBrokerActionItem
                    {
                        ActionType = PowerBrokerActionType.CreateSystemRestorePoint,
                        RestorePointDescription = sanitized
                    };
                    var brokerResult = await _brokerClient.ExecuteBatchAsync(new[] { action }, cancellationToken).ConfigureAwait(false);
                    var actionResult = brokerResult.ActionResults.FirstOrDefault();
                    if (brokerResult.Outcome == PowerBrokerOutcome.Applied)
                    {
                        outcome = RestorePointOutcome.Created;
                        detail = actionResult?.Message ?? brokerResult.Message;
                    }
                    else if (Enum.TryParse<RestorePointOutcome>(actionResult?.ObservedValue, ignoreCase: true, out var parsed))
                    {
                        outcome = parsed;
                        detail = actionResult?.Message ?? brokerResult.Message;
                    }
                    else
                    {
                        outcome = RestorePointOutcome.Failed;
                        detail = actionResult?.Message ?? brokerResult.Message;
                    }
                }
            }
            catch (OperationCanceledException ex)
            {
                outcome = RestorePointOutcome.ElevationCancelled;
                detail = ex.Message;
            }
            catch (Exception ex)
            {
                outcome = ClassifyErrorMessage(ex.Message);
                detail = ex.Message;
            }

            var built = BuildResult(sanitized, outcome, detail);
            TryAppendHistory(new RestorePointRecord
            {
                Description = sanitized,
                Outcome = built.Outcome,
                Message = built.Message,
                CreatedAtUtc = DateTime.UtcNow
            });
            return built;
        }

        private static string SanitizeDescription(string description)
        {
            string raw = string.IsNullOrWhiteSpace(description) ? "Veloce System Checkpoint" : description.Trim();
            var clean = new string(raw.Where(ch => !char.IsControl(ch) && ch != '\\' && ch != '"' && ch != '\'').ToArray());
            if (string.IsNullOrWhiteSpace(clean)) clean = "Veloce System Checkpoint";
            return clean.Length <= 64 ? clean : clean[..64];
        }

        private static RestorePointOutcome ClassifyErrorMessage(string message)
        {
            if (message.Contains("disabled", StringComparison.OrdinalIgnoreCase) || message.Contains("1058", StringComparison.OrdinalIgnoreCase))
                return RestorePointOutcome.SystemProtectionDisabled;
            if (message.Contains("frequency", StringComparison.OrdinalIgnoreCase) || message.Contains("24", StringComparison.OrdinalIgnoreCase))
                return RestorePointOutcome.FrequencyLimitReached;
            if (message.Contains("cancel", StringComparison.OrdinalIgnoreCase))
                return RestorePointOutcome.ElevationCancelled;
            return RestorePointOutcome.Failed;
        }

        private static RestorePointResult BuildResult(string description, RestorePointOutcome outcome, string detail)
        {
            bool isKr = LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
            var (key, message) = outcome switch
            {
                RestorePointOutcome.Created => (
                    "RestorePoint_Created",
                    isKr ? $"Windows 시스템 복원 지점을 생성했습니다: {description}" : $"Created Windows system restore point: {description}"),
                RestorePointOutcome.SystemProtectionDisabled => (
                    "RestorePoint_Disabled",
                    isKr ? "시스템 드라이브의 Windows 시스템 보호가 비활성화되어 있어 복원 지점을 만들 수 없습니다. 제어판(시스템 보호)에서 보호를 켜세요."
                         : "System Protection is disabled on the system drive. Enable System Protection in Windows System Properties to create restore points."),
                RestorePointOutcome.FrequencyLimitReached => (
                    "RestorePoint_FrequencyLimit",
                    isKr ? "Windows 24시간 복원 지점 생성 빈도 제한에 도달하여 새 복원 지점을 건너뛰었습니다."
                         : "Windows 24-hour restore point frequency limit was reached; creation was skipped safely."),
                RestorePointOutcome.ElevationCancelled => (
                    "RestorePoint_Cancelled",
                    isKr ? "관리자 권한 승인이 취소되어 시스템 복원 지점을 생성하지 않았습니다."
                         : "Administrator approval was cancelled; restore point was not created."),
                RestorePointOutcome.Unsupported => (
                    "RestorePoint_Unsupported",
                    isKr ? "현재 OS 환경에서는 Windows 시스템 복원 지점을 지원하지 않습니다."
                         : "Windows system restore points are not supported on this platform."),
                _ => (
                    "RestorePoint_Failed",
                    isKr ? $"시스템 복원 지점을 생성하지 못했습니다: {detail}"
                         : $"Could not create system restore point: {detail}")
            };

            return new RestorePointResult(outcome, key, message, detail);
        }

        private static void TryAppendHistory(RestorePointRecord record)
        {
            try
            {
                string path = VeloceDataPaths.GetManagementBackupPath("restore-points.json");
                var existing = AtomicFileStore.ReadJsonOrDefault<List<RestorePointRecord>>(path) ?? new List<RestorePointRecord>();
                existing.Insert(0, record);
                if (existing.Count > 100)
                    existing.RemoveRange(100, existing.Count - 100);
                AtomicFileStore.WriteJsonAtomic(path, existing);
            }
            catch (Exception ex)
            {
                Logger.Warning($"Failed to record restore point history: {ex.Message}", "SystemRestorePoint");
            }
        }
    }
}
