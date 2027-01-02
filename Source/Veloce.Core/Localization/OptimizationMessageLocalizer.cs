using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Veloce.Core.Localization;

public static partial class OptimizationMessageLocalizer
{
    private static readonly Dictionary<string, string> ExactKoreanTranslations = new(StringComparer.OrdinalIgnoreCase)
    {
        // BoostEngine & Snapshot persistence
        ["Initial Snapshot Persistence Failed"] = "초기 스냅샷 저장에 실패하여 안전을 위해 최적화를 중단했습니다.",
        ["Snapshot persistence failed after optimization."] = "최적화 적용 후 스냅샷 저장에 실패하여 변경 사항을 롤백합니다.",
        ["Snapshot persistence failed after batch optimization."] = "일괄 최적화 적용 후 스냅샷 저장에 실패하여 변경 사항을 롤백합니다.",
        ["Not supported on this Windows build or hardware."] = "현재 Windows 빌드 또는 하드웨어에서는 지원되지 않습니다.",

        // PowerBroker / UAC / Validation
        ["The administrator UAC approval was cancelled."] = "관리자 UAC 승인이 취소되었습니다.",
        ["The administrator approval was cancelled. The power plan was not changed."] = "관리자 승인이 취소되어 전원 계획이 변경되지 않았습니다.",
        ["Veloce.PowerBroker.exe is unavailable, so elevated changes were not applied."] = "Veloce.PowerBroker.exe를 찾을 수 없어 관리자 권한 변경을 적용하지 않았습니다.",
        ["The Veloce power broker is missing, so the power plan was not changed."] = "Veloce 권한 브로커가 없어 전원 계획이 변경되지 않았습니다.",
        ["Veloce.PowerBroker.exe did not start."] = "Veloce.PowerBroker.exe를 시작하지 못했습니다.",
        ["The power broker did not start."] = "권한 브로커를 시작하지 못했습니다.",
        ["Veloce.PowerBroker.exe timed out."] = "Veloce.PowerBroker.exe 응답 시간이 초과되었습니다.",
        ["The power broker did not answer in time. The power plan was not changed."] = "권한 브로커 응답 시간이 초과되어 전원 계획이 변경되지 않았습니다.",
        ["The elevated broker wrote an unreadable result."] = "권한 브로커가 읽을 수 없는 결과를 반환했습니다.",
        ["The power broker reported an unreadable result. The power plan was not changed."] = "권한 브로커 결과가 손상되어 전원 계획이 변경되지 않았습니다.",
        ["The elevated broker refused or failed the registry change."] = "권한 브로커가 레지스트리 변경을 거부했거나 실패했습니다.",
        ["The power broker did not apply the change."] = "권한 브로커가 변경 사항을 적용하지 않았습니다.",
        ["The elevated broker did not apply the DNS change."] = "권한 브로커가 DNS 변경 사항을 적용하지 않았습니다.",
        ["The elevated broker did not confirm the DNS change."] = "권한 브로커가 DNS 변경 결과를 확인하지 못했습니다.",
        ["The request is empty."] = "요청 내용이 비어 있습니다.",
        ["The request id does not match the request file."] = "요청 ID가 요청 파일과 일치하지 않습니다.",
        ["The requester SID is malformed."] = "요청자 SID 형식이 올바르지 않습니다.",
        ["The requester profile could not be resolved."] = "요청자 프로필 경로를 확인할 수 없습니다.",
        ["The request is outside the requester's data store."] = "요청 파일이 요청자의 데이터 저장소 외부에 있습니다.",
        ["Unsupported action type."] = "지원되지 않는 작업 유형입니다.",
        ["The requested HKLM registry target or value is not on the compile-time whitelist."] = "요청한 HKLM 레지스트리 대상 또는 값이 허용 목록에 없습니다.",
        ["The optimizer identifier does not match the whitelisted registry rule."] = "최적화 식별자가 허용된 레지스트리 규칙과 일치하지 않습니다.",
        ["Protected core Windows and security services cannot be modified."] = "보호된 핵심 Windows 및 보안 서비스는 변경할 수 없습니다.",
        ["Protected startup entry cannot be modified."] = "보호된 시작 프로그램 항목은 변경할 수 없습니다.",
        ["Protected or invalid scheduled task path."] = "보호되었거나 잘못된 예약 작업 경로입니다.",
        ["The active power plan changed after approval. No change was made."] = "승인 이후 활성 전원 계획이 변경되어 작업을 중단했습니다.",
        ["The recovery record for this change is missing."] = "이 변경 작업의 복구 스냅샷을 찾을 수 없습니다.",
        ["The recovery record for this change is unreadable."] = "이 변경 작업의 복구 스냅샷을 읽을 수 없습니다.",
        ["The recovery record does not match the request."] = "복구 스냅샷이 요청 내용과 일치하지 않습니다.",
        ["The recovery record has no power plan entry."] = "복구 스냅샷에 전원 계획 항목이 없습니다.",
        ["The recovery record for core parking is missing or unreadable."] = "코어 파킹 복구 스냅샷이 없거나 읽을 수 없습니다.",
        ["The recovery record has no matching core parking entry."] = "복구 스냅샷에 일치하는 코어 파킹 항목이 없습니다.",
        ["The recovery record for this registry change is missing or unreadable."] = "레지스트리 변경의 복구 스냅샷이 없거나 읽을 수 없습니다.",
        ["The recovery record does not contain a matching registry entry."] = "복구 스냅샷에 일치하는 레지스트리 항목이 없습니다.",
        ["The recovery record for DNS change is missing or unreadable."] = "DNS 변경의 복구 스냅샷이 없거나 읽을 수 없습니다.",
        ["The recovery record has no matching network adapter entry."] = "복구 스냅샷에 일치하는 네트워크 어댑터 항목이 없습니다.",
        ["The request is missing a power scheme."] = "요청에 전원 계획 정보가 없습니다.",
        ["The request would not change the active scheme."] = "현재 활성 전원 계획과 동일하여 변경할 내용이 없습니다.",
        ["The target power scheme does not exist."] = "대상 전원 계획이 시스템에 존재하지 않습니다.",
        ["Core parking percentage must be between 0 and 100."] = "코어 파킹 비율은 0~100 사이여야 합니다.",
        ["Invalid service name."] = "잘못된 서비스 이름입니다.",
        ["Unsupported target service status."] = "지원되지 않는 서비스 목표 상태입니다.",
        ["Unsupported target service start type."] = "지원되지 않는 서비스 시작 유형입니다.",
        ["No persisted backup entry matches the requested service."] = "요청한 서비스와 일치하는 백업 항목이 없습니다.",
        ["Invalid scheduled task path."] = "잘못된 예약 작업 경로입니다.",
        ["The scheduled task backup does not match the path."] = "예약 작업 백업이 경로와 일치하지 않습니다.",
        ["The scheduled task request does not change the backed-up state."] = "예약 작업 요청이 백업된 상태와 동일합니다.",
        ["Invalid HKLM startup entry name."] = "잘못된 HKLM 시작 프로그램 이름입니다.",
        ["Invalid network interface GUID."] = "잘못된 네트워크 인터페이스 GUID입니다.",
        ["Invalid network adapter name."] = "잘못된 네트워크 어댑터 이름입니다.",
        ["One or more DNS IP addresses failed safety validation."] = "DNS IP 주소가 안전성 검증에 실패했습니다.",
        ["Apply DNS request must select a verified preset."] = "DNS 적용 요청은 검증된 프리셋을 선택해야 합니다.",
        ["The DNS servers or DoH template do not match an approved preset."] = "DNS 서버 또는 DoH 템플릿이 허용된 프리셋과 일치하지 않습니다.",
        ["One or more restore DNS IP addresses are invalid."] = "복원할 DNS IP 주소가 올바르지 않습니다.",
        ["Invalid DoH template URI."] = "잘못된 DoH 템플릿 URI입니다.",
        ["The original DNS snapshot state is unreadable."] = "원래 DNS 스냅샷 상태를 읽을 수 없습니다.",
        ["The original DNS snapshot state is empty."] = "원래 DNS 스냅샷 상태가 비어 있습니다.",
        ["The restore DNS payload does not match the original snapshot state."] = "복원할 DNS 정보가 원래 스냅샷 상태와 일치하지 않습니다.",
        ["The snapshot id is malformed."] = "스냅샷 ID 형식이 올바르지 않습니다.",

        // Individual optimizers & Restore guards
        ["Could not verify registry change."] = "레지스트리 변경 결과를 확인하지 못했습니다.",
        ["Could not verify registry restoration."] = "레지스트리 복원 결과를 확인하지 못했습니다.",
        ["Registry key is unavailable."] = "레지스트리 키에 접근할 수 없습니다.",
        ["The original registry value in the snapshot is invalid."] = "스냅샷에 저장된 원래 레지스트리 값이 유효하지 않습니다.",
        ["The setting changed outside Veloce. Review the conflict before restoring it."] = "Veloce 외부에서 설정이 변경되었습니다. 복원 전에 충돌 내용을 확인하세요.",
        ["The setting changed after the value was shown. Review it again."] = "표시된 이후 설정 값이 다시 변경되었습니다. 내용을 다시 확인하세요.",
        ["Failed to query current power scheme"] = "현재 전원 계획을 조회하지 못했습니다.",
        ["Could not locate a valid high performance scheme on this system."] = "이 시스템에서 유효한 고성능 전원 계획을 찾지 못했습니다.",
        ["Failed to set power scheme"] = "전원 계획을 변경하지 못했습니다.",
        ["Failed to restore original power plan"] = "원래 전원 계획을 복원하지 못했습니다.",
        ["Could not verify the active power plan."] = "활성 전원 계획을 확인하지 못했습니다.",
        ["Could not verify the active Windows power plan."] = "활성 Windows 전원 계획을 확인하지 못했습니다.",
        ["The approved power plans changed. Review the preview again."] = "승인한 전원 계획이 변경되었습니다. 미리보기를 다시 확인하세요.",
        ["The game profile has an invalid power plan GUID."] = "게임 프로필의 전원 계획 GUID가 올바르지 않습니다.",
        ["The selected game power plan is unavailable."] = "선택한 게임 전원 계획을 사용할 수 없습니다.",
        ["Cannot determine active scheme GUID for restore"] = "복원할 활성 전원 계획 GUID를 확인할 수 없습니다.",
        ["Snapshot does not contain valid scheme GUID"] = "스냅샷에 유효한 전원 계획 GUID가 없습니다.",
        ["Invalid scheme GUID."] = "잘못된 전원 계획 GUID입니다.",
        ["Could not read the original timer resolution."] = "원래 타이머 해상도를 읽지 못했습니다.",
        ["Could not open process with required permissions."] = "필요한 권한으로 프로세스를 열지 못했습니다.",
        ["Failed to restore priority."] = "프로세스 우선순위를 복원하지 못했습니다.",
        ["Restored priority mismatch."] = "복원된 프로세스 우선순위가 원래 값과 일치하지 않습니다.",
        ["Process start time mismatch."] = "프로세스 시작 시간이 스냅샷과 일치하지 않습니다.",
        ["Process executable path mismatch."] = "프로세스 실행 파일 경로가 스냅샷과 일치하지 않습니다.",
        ["The opened process no longer matches the snapshot."] = "열린 프로세스가 스냅샷 정보와 일치하지 않습니다.",
        ["The snapshot does not contain a supported original priority."] = "스냅샷에 지원되는 원래 우선순위 값이 없습니다.",
        ["Could not verify a supported current process priority."] = "현재 프로세스 우선순위를 확인하지 못했습니다.",
        ["Missing target start time for verification."] = "검증에 필요한 대상 프로세스 시작 시간이 없습니다.",
        ["No target process ID."] = "대상 프로세스 ID가 없습니다.",
        ["Missing target process identity metadata for EcoQoS restoration."] = "EcoQoS 복원에 필요한 대상 프로세스 식별 정보가 없습니다.",
        ["SystemParametersInfo(SPI_GETMOUSE) failed."] = "마우스 설정(SPI_GETMOUSE) 조회에 실패했습니다.",
        ["Stored mouse parameters in snapshot are invalid."] = "스냅샷에 저장된 마우스 설정 값이 유효하지 않습니다.",
        ["Corrupt NvTelemetryContainer snapshot value."] = "손상된 NvTelemetryContainer 스냅샷 값입니다.",
        ["Snapshot does not contain a valid adapter DNS backup."] = "스냅샷에 유효한 네트워크 어댑터 DNS 백업이 없습니다.",
        ["Failed to update one or more network adapters."] = "하나 이상의 네트워크 어댑터를 업데이트하지 못했습니다.",
        ["Access is denied."] = "액세스가 거부되었습니다. 관리자 권한을 확인하세요.",
        ["Access is denied"] = "액세스가 거부되었습니다. 관리자 권한을 확인하세요.",
        ["UnauthorizedAccess"] = "권한이 없어 작업에 실패했습니다.",

        // Common non-error status messages
        ["The setting already has the selected value."] = "이미 선택한 값이 적용되어 있습니다.",
        ["Verified registry change."] = "레지스트리 변경을 확인했습니다.",
        ["Verified registry restoration."] = "레지스트리 복원을 확인했습니다.",
        ["No registry change requires restoration."] = "복원할 레지스트리 변경 사항이 없습니다.",
        ["The original registry value is already present."] = "원래 레지스트리 값이 이미 적용되어 있습니다.",
        ["Power plan is already optimal"] = "전원 계획이 이미 최적화 상태입니다.",
        ["Original power plan is already active"] = "원래 전원 계획이 이미 활성화되어 있습니다.",
        ["Core parking is already at target value"] = "코어 파킹이 이미 목표 값입니다.",
        ["Active scheme inaccessible"] = "활성 전원 계획에 접근할 수 없습니다.",
        ["No core parking snapshot"] = "코어 파킹 스냅샷이 없습니다.",
        ["Core parking was not mutated"] = "코어 파킹 설정은 변경되지 않았습니다.",
        ["No power plan snapshot"] = "전원 계획 스냅샷이 없습니다.",
        ["Optimization was not successfully applied previously, skipping restore."] = "이전에 적용되지 않은 항목이라 복원을 건너뜁니다.",
        ["No active game process target found"] = "실행 중인 게임 프로세스가 없습니다.",
        ["No active game process target found."] = "실행 중인 게임 프로세스가 없습니다.",
        ["Game DVR background recording is already disabled."] = "Game DVR 백그라운드 녹화가 이미 꺼져 있습니다.",
        ["Disabled Xbox Game DVR background capture safely."] = "Xbox Game DVR 백그라운드 캡처를 안전하게 껐습니다.",
        ["Windowed game flip-model optimization is already enabled."] = "창 모드 게임 최적화(DirectX Flip)가 이미 켜져 있습니다.",
        ["Windowed game optimization requires Windows 11 22H2 (Build 22621) or later."] = "창 모드 게임 최적화는 Windows 11 22H2(빌드 22621) 이상이 필요합니다.",
        ["No windowed game preference change requires restoration."] = "복원할 창 모드 게임 설정 변경이 없습니다.",
        ["Original DirectX GPU preferences are already present."] = "원래 DirectX GPU 설정이 이미 적용되어 있습니다.",
        ["Mouse acceleration adjustment requires Windows."] = "마우스 가속 조정은 Windows에서만 지원됩니다.",
        ["Mouse acceleration (Enhance pointer precision) is already disabled."] = "마우스 가속(포인터 정확도 향상)이 이미 꺼져 있습니다.",
        ["No mouse acceleration change requires restoration."] = "복원할 마우스 가속 변경이 없습니다.",
        ["Original mouse acceleration parameters are already active."] = "원래 마우스 가속 설정이 이미 적용되어 있습니다.",
        ["No restorable EcoQoS modification found."] = "복원할 EcoQoS 변경 사항이 없습니다.",
        ["No restorable priority modification found"] = "복원할 우선순위 변경 사항이 없습니다.",
        ["Process has already exited naturally."] = "프로세스가 이미 정상 종료되었습니다.",
        ["Process ID not found, it naturally exited."] = "프로세스 ID를 찾을 수 없어 이미 종료된 것으로 간주합니다.",
        ["Original process priority is already active."] = "원래 프로세스 우선순위가 이미 적용되어 있습니다.",
        ["No timer modification found in snapshot"] = "스냅샷에 타이머 해상도 변경 기록이 없습니다.",
        ["Windows released the timer request when the original Veloce process exited."] = "이전 Veloce 프로세스 종료 시 Windows가 타이머 요청을 자동으로 해제했습니다.",
        ["No active timer resolution request is held by this process."] = "이 프로세스가 유지 중인 타이머 해상도 요청이 없습니다.",
        ["Released shared timer resolution reference; another active session still holds it."] = "공유 타이머 해상도 참조를 해제했습니다(다른 활성 세션이 유지 중).",
        ["AllowTelemetry is already set to 0 (Security); preserved."] = "AllowTelemetry가 이미 0(보안)으로 설정되어 있어 그대로 유지합니다.",
        ["NVIDIA Telemetry service and scheduled tasks were not found."] = "NVIDIA 텔레메트리 서비스 및 예약 작업을 찾지 못했습니다.",
        ["No NVIDIA telemetry change requires restoration."] = "복원할 NVIDIA 텔레메트리 변경 사항이 없습니다.",
        ["NvTelemetryContainer service is no longer present."] = "NvTelemetryContainer 서비스가 더 이상 존재하지 않습니다.",
        ["NvTelemetryContainer is already at its original state."] = "NvTelemetryContainer가 이미 원래 상태입니다.",
        ["Active network adapters already use the selected DNS preset."] = "활성 네트워크 어댑터가 이미 선택한 DNS 프리셋을 사용 중입니다.",
        ["Active physical adapters already use the selected DNS preset."] = "활성 물리 어댑터가 이미 선택한 DNS 프리셋을 사용 중입니다.",
        ["No network DNS change requires restoration."] = "복원할 네트워크 DNS 변경 사항이 없습니다.",
        ["No network DNS changes require restoration."] = "복원할 네트워크 DNS 변경 사항이 없습니다.",
        ["Restored original DNS configuration."] = "원래 DNS 구성을 복원했습니다.",
        ["Original DNS configuration already active."] = "원래 DNS 구성이 이미 적용되어 있습니다.",
    };

    [GeneratedRegex(@"^Could not save the original value of (?<name>.+) before applying changes\.$", RegexOptions.IgnoreCase)]
    private static partial Regex SaveOriginalFailedRegex();

    [GeneratedRegex(@"^The (?:elevated )?broker exited \((?<code>-?\d+)\) without (?:writing|reporting) a result\.(?: The power plan was not changed\.)?$", RegexOptions.IgnoreCase)]
    private static partial Regex BrokerExitRegex();

    [GeneratedRegex(@"^Registry key '(?<path>.+)' is unavailable\.$", RegexOptions.IgnoreCase)]
    private static partial Regex RegistryKeyUnavailableRegex();

    [GeneratedRegex(@"^NtSetTimerResolution(?: call)? failed with NTSTATUS (?<code>0x[0-9A-Fa-f]+)$", RegexOptions.IgnoreCase)]
    private static partial Regex TimerNtStatusRegex();

    [GeneratedRegex(@"^Unknown (?<scope>.+) snapshot (?:item|target) '(?<target>.+)'\.$", RegexOptions.IgnoreCase)]
    private static partial Regex UnknownSnapshotTargetRegex();

    [GeneratedRegex(@"^Adapter '(?<name>.+)' is not currently connected\. Reconnect it and retry restore\.$", RegexOptions.IgnoreCase)]
    private static partial Regex AdapterDisconnectedRegex();

    [GeneratedRegex(@"^Task '(?<name>.+)' is no longer present\.$", RegexOptions.IgnoreCase)]
    private static partial Regex TaskMissingRegex();

    [GeneratedRegex(@"^Task '(?<name>.+)' is already at its original state\.$", RegexOptions.IgnoreCase)]
    private static partial Regex TaskAlreadyOriginalRegex();

    [GeneratedRegex(@"^Power plan set to (?<plan>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex PowerPlanSetRegex();

    [GeneratedRegex(@"^Restored power plan to (?<plan>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex PowerPlanRestoredRegex();

    [GeneratedRegex(@"^Restored DNS configuration on '(?<name>.+)'\.$", RegexOptions.IgnoreCase)]
    private static partial Regex DnsRestoredRegex();

    [GeneratedRegex(@"^Applied (?<name>.+) DNS and DoH settings\.$", RegexOptions.IgnoreCase)]
    private static partial Regex DnsAppliedRegex();

    [GeneratedRegex(@"^Core parking is already at original value \((?<pct>\d+%)\)$", RegexOptions.IgnoreCase)]
    private static partial Regex CoreParkingAlreadyOriginalRegex();

    [GeneratedRegex(@"^Restored priority to (?<val>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex PriorityRestoredRegex();

    [GeneratedRegex(@"^Timer resolution adjusted to (?<val>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex TimerAdjustedRegex();

    [GeneratedRegex(@"^Revoked timer resolution request\. Current active resolution: (?<val>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex TimerRevokedRegex();

    [GeneratedRegex(@"^Adapter '(?<name>.+)' already has its original DNS configuration\.$", RegexOptions.IgnoreCase)]
    private static partial Regex AdapterAlreadyOriginalRegex();

    [GeneratedRegex(@"^Updated DNS configuration on '(?<name>.+)'\.$", RegexOptions.IgnoreCase)]
    private static partial Regex DnsUpdatedRegex();

    public static string Localize(string? rawMessage, string? messageKey = null, string[]? messageArgs = null)
    {
        var loc = LocalizationManager.Instance;
        if (!string.IsNullOrWhiteSpace(messageKey))
        {
            string localized = loc[messageKey];
            if (!string.Equals(localized, messageKey, StringComparison.Ordinal))
            {
                if (messageArgs is { Length: > 0 })
                {
                    try { return string.Format(localized, messageArgs); }
                    catch (FormatException) { return localized; }
                }
                return localized;
            }
        }

        if (string.IsNullOrWhiteSpace(rawMessage))
            return string.Empty;

        string trimmed = rawMessage.Trim();
        bool isKorean = loc.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
        if (!isKorean)
            return rawMessage;

        if (ExactKoreanTranslations.TryGetValue(trimmed, out string? exact))
            return exact;

        if (SaveOriginalFailedRegex().Match(trimmed) is { Success: true } m1)
            return $"변경 적용 전에 '{m1.Groups["name"].Value}'의 원래 값을 저장하지 못했습니다.";

        if (BrokerExitRegex().Match(trimmed) is { Success: true } m2)
            return $"권한 브로커가 결과를 기록하지 못하고 종료되었습니다 (코드 {m2.Groups["code"].Value}).";

        if (RegistryKeyUnavailableRegex().Match(trimmed) is { Success: true } m3)
            return $"레지스트리 키 '{m3.Groups["path"].Value}'에 접근할 수 없습니다.";

        if (TimerNtStatusRegex().Match(trimmed) is { Success: true } m4)
            return $"NtSetTimerResolution 호출에 실패했습니다 (NTSTATUS {m4.Groups["code"].Value}).";

        if (UnknownSnapshotTargetRegex().Match(trimmed) is { Success: true } m5)
            return $"알 수 없는 {m5.Groups["scope"].Value} 스냅샷 항목('{m5.Groups["target"].Value}')입니다.";

        if (AdapterDisconnectedRegex().Match(trimmed) is { Success: true } m6)
            return $"네트워크 어댑터 '{m6.Groups["name"].Value}'가 현재 연결되어 있지 않습니다. 다시 연결한 뒤 복원하세요.";

        if (TaskMissingRegex().Match(trimmed) is { Success: true } m7)
            return $"예약 작업 '{m7.Groups["name"].Value}'이(가) 더 이상 존재하지 않습니다.";

        if (TaskAlreadyOriginalRegex().Match(trimmed) is { Success: true } m8)
            return $"예약 작업 '{m8.Groups["name"].Value}'이(가) 이미 원래 상태입니다.";

        if (PowerPlanSetRegex().Match(trimmed) is { Success: true } m9)
            return $"전원 계획을 '{m9.Groups["plan"].Value}'(으)로 변경했습니다.";

        if (PowerPlanRestoredRegex().Match(trimmed) is { Success: true } m10)
            return $"전원 계획을 '{m10.Groups["plan"].Value}'(으)로 복원했습니다.";

        if (DnsRestoredRegex().Match(trimmed) is { Success: true } m11)
            return $"'{m11.Groups["name"].Value}' 어댑터의 DNS 구성을 복원했습니다.";

        if (DnsAppliedRegex().Match(trimmed) is { Success: true } m12)
            return $"{m12.Groups["name"].Value} DNS 및 DoH 설정을 적용했습니다.";

        if (CoreParkingAlreadyOriginalRegex().Match(trimmed) is { Success: true } m13)
            return $"코어 파킹이 이미 원래 값({m13.Groups["pct"].Value})입니다.";

        if (PriorityRestoredRegex().Match(trimmed) is { Success: true } m14)
            return $"프로세스 우선순위를 '{m14.Groups["val"].Value}'(으)로 복원했습니다.";

        if (TimerAdjustedRegex().Match(trimmed) is { Success: true } m15)
            return $"타이머 해상도를 {m15.Groups["val"].Value}(으)로 조정했습니다.";

        if (TimerRevokedRegex().Match(trimmed) is { Success: true } m16)
            return $"타이머 해상도 요청을 해제했습니다. 현재 활성 해상도: {m16.Groups["val"].Value}";

        if (AdapterAlreadyOriginalRegex().Match(trimmed) is { Success: true } m17)
            return $"'{m17.Groups["name"].Value}' 어댑터는 이미 원래 DNS 구성입니다.";

        if (DnsUpdatedRegex().Match(trimmed) is { Success: true } m18)
            return $"'{m18.Groups["name"].Value}' 어댑터의 DNS 구성을 업데이트했습니다.";

        if (trimmed.Contains("access is denied", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("unauthorized access", StringComparison.OrdinalIgnoreCase))
            return $"권한 부족으로 작업에 실패했습니다: {trimmed}";

        return rawMessage;
    }
}
