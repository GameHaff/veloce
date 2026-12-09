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
    private readonly PowerBrokerClient _brokerClient;
    private readonly Func<string, (RestorePointOutcome Outcome, string Message)>? _elevatedOverride;

    public SystemRestorePointService() : this(new PowerBrokerClient(), null) { }

    internal SystemRestorePointService(PowerBrokerClient brokerClient, Func<string, (RestorePointOutcome Outcome, string Message)>? elevatedOverride = null) =>
        (_brokerClient, _elevatedOverride) = (brokerClient, elevatedOverride);

    public static IReadOnlyList<RestorePointRecord> ReadHistory()
    {
        try { return AtomicFileStore.ReadJsonOrDefault<List<RestorePointRecord>>(VeloceDataPaths.GetManagementBackupPath("restore-points.json")) ?? []; }
        catch { return Array.Empty<RestorePointRecord>(); }
    }

    public async Task<RestorePointResult> CreateRestorePointAsync(string description, CancellationToken cancellationToken = default)
    {
        string clean = new string((string.IsNullOrWhiteSpace(description) ? "Veloce System Checkpoint" : description.Trim()).Where(ch => !char.IsControl(ch) && ch is not ('\\' or '"' or '\'')).ToArray());
        if (string.IsNullOrWhiteSpace(clean)) clean = "Veloce System Checkpoint";
        string sanitized = clean.Length <= 64 ? clean : clean[..64];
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
        catch (OperationCanceledException ex) { outcome = RestorePointOutcome.ElevationCancelled; detail = ex.Message; }
        catch (Exception ex) { outcome = ClassifyErrorMessage(ex.Message); detail = ex.Message; }

        var built = BuildResult(sanitized, outcome, detail);
        try
        {
            string path = VeloceDataPaths.GetManagementBackupPath("restore-points.json");
            var existing = AtomicFileStore.ReadJsonOrDefault<List<RestorePointRecord>>(path) ?? [];
            existing.Insert(0, new RestorePointRecord { Description = sanitized, Outcome = built.Outcome, Message = built.Message, CreatedAtUtc = DateTime.UtcNow });
            if (existing.Count > 100) existing.RemoveRange(100, existing.Count - 100);
            AtomicFileStore.WriteJsonAtomic(path, existing);
        }
        catch (Exception ex) { Logger.Warning($"Failed to record restore point history: {ex.Message}", "SystemRestorePoint"); }
        return built;
    }

    private static RestorePointOutcome ClassifyErrorMessage(string msg) =>
        msg.Contains("disabled", StringComparison.OrdinalIgnoreCase) || msg.Contains("1058", StringComparison.OrdinalIgnoreCase) ? RestorePointOutcome.SystemProtectionDisabled :
        msg.Contains("frequency", StringComparison.OrdinalIgnoreCase) || msg.Contains("24", StringComparison.OrdinalIgnoreCase) ? RestorePointOutcome.FrequencyLimitReached :
        msg.Contains("cancel", StringComparison.OrdinalIgnoreCase) ? RestorePointOutcome.ElevationCancelled : RestorePointOutcome.Failed;

    private static RestorePointResult BuildResult(string description, RestorePointOutcome outcome, string detail)
    {
        bool kr = LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
        (string key, string msg) = outcome switch
        {
            RestorePointOutcome.Created => ("RestorePoint_Created", kr ? $"Windows 시스템 복원 지점을 생성했습니다: {description}" : $"Created Windows system restore point: {description}"),
            RestorePointOutcome.SystemProtectionDisabled => ("RestorePoint_Disabled", kr ? "시스템 드라이브의 Windows 시스템 보호가 비활성화되어 있어 복원 지점을 만들 수 없습니다. 제어판(시스템 보호)에서 보호를 켜세요." : "System Protection is disabled on the system drive. Enable System Protection in Windows System Properties to create restore points."),
            RestorePointOutcome.FrequencyLimitReached => ("RestorePoint_FrequencyLimit", kr ? "Windows 24시간 복원 지점 생성 빈도 제한에 도달하여 새 복원 지점을 건너뛰었습니다." : "Windows 24-hour restore point frequency limit was reached; creation was skipped safely."),
            RestorePointOutcome.ElevationCancelled => ("RestorePoint_Cancelled", kr ? "관리자 권한 승인이 취소되어 시스템 복원 지점을 생성하지 않았습니다." : "Administrator approval was cancelled; restore point was not created."),
            RestorePointOutcome.Unsupported => ("RestorePoint_Unsupported", kr ? "현재 OS 환경에서는 Windows 시스템 복원 지점을 지원하지 않습니다." : "Windows system restore points are not supported on this platform."),
            _ => ("RestorePoint_Failed", kr ? $"시스템 복원 지점을 생성하지 못했습니다: {detail}" : $"Could not create system restore point: {detail}")
        };
        return new RestorePointResult(outcome, key, msg, detail);
    }
}
