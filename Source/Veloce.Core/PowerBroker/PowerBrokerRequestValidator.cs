using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Veloce.Core.Management;
using Veloce.Core.Metadata;
using Veloce.Core.Models;

namespace Veloce.Core.PowerBroker;

public sealed record PowerBrokerValidation(bool IsValid, string? Error, string? DataDirectory) { public static PowerBrokerValidation Fail(string error) => new(false, error, null); }

public static class PowerBrokerRequestValidator
{
    private static readonly Regex SidPattern = new(@"^S-1-\d+(-\d+)+$", RegexOptions.Compiled);
    private static readonly Regex SafeServiceNamePattern = new(@"^[A-Za-z0-9_.\-\$ ]{1,256}$", RegexOptions.Compiled);
    private static readonly HashSet<string> AllowedApplyStartTypes = new(StringComparer.OrdinalIgnoreCase) { "Manual", "Automatic", "AutomaticDelayedStart" };
    private static readonly HashSet<string> AllowedRestoreStartTypes = new(StringComparer.OrdinalIgnoreCase) { "Manual", "Automatic", "Disabled", "AutomaticDelayedStart" };

    public static PowerBrokerValidation Validate(PowerBrokerRequest? request, string requestFilePath, Func<string, string?> profilePathForSid, Func<string, string?> readSnapshotJson, IReadOnlyCollection<Guid> knownSchemes, Guid currentActiveScheme, DateTime utcNow) =>
        ValidateInternal(request, requestFilePath, profilePathForSid, readSnapshotJson, _ => null, knownSchemes, currentActiveScheme, utcNow);

    public static PowerBrokerValidation ValidateBatch(PowerBrokerRequest? request, string requestFilePath, Func<string, string?> profilePathForSid, Func<string, string?> readSnapshotJson, Func<string, string?> readRelativeDataJson, IReadOnlyCollection<Guid> knownSchemes, Guid currentActiveScheme, DateTime utcNow) =>
        ValidateInternal(request, requestFilePath, profilePathForSid, readSnapshotJson, readRelativeDataJson, knownSchemes, currentActiveScheme, utcNow);

    private static PowerBrokerValidation ValidateInternal(
        PowerBrokerRequest? request, string requestFilePath, Func<string, string?> profilePathForSid,
        Func<string, string?> readSnapshotJson, Func<string, string?> readRelativeDataJson, IReadOnlyCollection<Guid> knownSchemes, Guid currentActiveScheme, DateTime utcNow)
    {
        if (request == null) return PowerBrokerValidation.Fail("The request is empty.");
        if (!Guid.TryParseExact(request.RequestId, "N", out _) || !string.Equals(Path.GetFileName(requestFilePath), request.RequestId + ".request.json", StringComparison.OrdinalIgnoreCase))
            return PowerBrokerValidation.Fail("The request id does not match the request file.");
        if (string.IsNullOrWhiteSpace(request.RequesterSid) || !SidPattern.IsMatch(request.RequesterSid)) return PowerBrokerValidation.Fail("The requester SID is malformed.");
        string? profile = profilePathForSid(request.RequesterSid);
        if (string.IsNullOrWhiteSpace(profile)) return PowerBrokerValidation.Fail("The requester profile could not be resolved.");
        string dataDir = Path.Combine(profile, "AppData", "Local", "Veloce"), brokerDir = PowerBrokerProtocol.GetBrokerDirectory(dataDir);
        if (!PowerBrokerProtocol.IsSafeLocalFilePath(requestFilePath) ||
            !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(Path.GetFullPath(requestFilePath)) ?? string.Empty), Path.TrimEndingDirectorySeparator(Path.GetFullPath(brokerDir)), StringComparison.OrdinalIgnoreCase))
            return PowerBrokerValidation.Fail("The request is outside the requester's data store.");

        PowerBrokerValidation FailHere(string err) => new(false, err, dataDir);
        if (request.CreatedUtc > utcNow + PowerBrokerProtocol.MaxClockSkew || utcNow - request.CreatedUtc > PowerBrokerProtocol.MaxRequestAge)
            return FailHere("The request is stale. Review the change again.");

        if (request.Version == PowerBrokerProtocol.CurrentVersion)
        {
            if (!string.Equals(request.Operation, PowerBrokerProtocol.SetActiveSchemeOperation, StringComparison.Ordinal)) return FailHere("Unsupported operation.");
            string? err = ValidatePowerSchemeParams(request.TargetSchemeGuid, request.ExpectedActiveSchemeGuid, request.SnapshotId, readSnapshotJson, knownSchemes, currentActiveScheme, utcNow);
            return err == null ? new PowerBrokerValidation(true, null, dataDir) : FailHere(err);
        }

        if (request.Version != PowerBrokerProtocol.BatchVersion) return FailHere("Unsupported request version.");
        if (!string.Equals(request.Operation, PowerBrokerProtocol.ExecuteBatchOperation, StringComparison.Ordinal)) return FailHere("Unsupported operation.");
        if (request.Actions == null || request.Actions.Count == 0) return FailHere("The batch request contains no actions.");
        if (request.Actions.Count > PowerBrokerProtocol.MaxBatchActions) return FailHere("The batch request exceeds the maximum action count.");

        var snapshotCache = new Dictionary<string, SnapshotRecord?>(StringComparer.OrdinalIgnoreCase);
        SnapshotRecord? LoadSnapshot(string snapshotId)
        {
            if (!Guid.TryParseExact(snapshotId, "N", out _)) return null;
            if (snapshotCache.TryGetValue(snapshotId, out var cached)) return cached;
            if (readSnapshotJson(snapshotId) is not { } raw) return snapshotCache[snapshotId] = null;
            try
            {
                var parsed = JsonSerializer.Deserialize<SnapshotRecord>(raw);
                if (parsed == null || !string.Equals(parsed.Id, snapshotId, StringComparison.OrdinalIgnoreCase) || parsed.Items == null || parsed.Items.Any(i => i == null))
                    parsed = null;
                return snapshotCache[snapshotId] = parsed;
            }
            catch { return snapshotCache[snapshotId] = null; }
        }

        int restorePointCount = 0;
        for (int i = 0; i < request.Actions.Count; i++)
        {
            var action = request.Actions[i];
            if (action == null) return FailHere($"Batch action {i} is null.");
            string? err = action.ActionType switch
            {
                PowerBrokerActionType.SetPowerScheme => ValidatePowerSchemeOrCoreParking(action, LoadSnapshot, knownSchemes, currentActiveScheme, utcNow),
                PowerBrokerActionType.SetWhitelistedRegistryValue => ValidateRegistry(action, LoadSnapshot, utcNow),
                PowerBrokerActionType.SetServiceStateAndStartType => ValidateService(action, readRelativeDataJson, utcNow),
                PowerBrokerActionType.SetScheduledTaskState => ValidateScheduledTask(action, readRelativeDataJson, utcNow),
                PowerBrokerActionType.ToggleHklmStartup => ValidateHklmStartup(action, readRelativeDataJson),
                PowerBrokerActionType.CreateSystemRestorePoint => ValidateRestorePoint(action, ++restorePointCount),
                PowerBrokerActionType.SetNetworkAdapterDns => ValidateDns(action, LoadSnapshot, utcNow),
                _ => "Unsupported whitelisted broker action."
            };
            if (err != null) return FailHere($"Action {i} ({action.ActionType}) refused: {err}");
        }
        return new PowerBrokerValidation(true, null, dataDir);
    }

    private static string? ValidatePowerSchemeOrCoreParking(PowerBrokerActionItem action, Func<string, SnapshotRecord?> loadSnapshot, IReadOnlyCollection<Guid> knownSchemes, Guid currentActive, DateTime utcNow)
    {
        if (action.CoreParkingMinCoresPercent is { } pct)
        {
            if (pct is < 0 or > 100) return "Core parking percentage must be between 0 and 100.";
            if (action.TargetSchemeGuid == Guid.Empty || !knownSchemes.Contains(action.TargetSchemeGuid)) return "The target power scheme does not exist.";
            var snap = loadSnapshot(action.SnapshotId);
            if (snap == null) return "The recovery record for core parking is missing or unreadable.";
            var item = snap.Items.FirstOrDefault(i => string.Equals(i.Category, "CoreParking", StringComparison.OrdinalIgnoreCase) &&
                (string.Equals(i.TargetName, $"MinCores_{action.TargetSchemeGuid:D}", StringComparison.OrdinalIgnoreCase) || string.Equals(i.TargetName, $"MinCores:{action.TargetSchemeGuid:D}", StringComparison.OrdinalIgnoreCase) || string.Equals(i.TargetName, "MinCores", StringComparison.OrdinalIgnoreCase)));
            if (item == null) return "The recovery record has no matching core parking entry.";
            string target = pct.ToString(), expected = action.ExpectedCoreParkingPercent?.ToString() ?? string.Empty;
            return (!action.IsRestore ? MatchesApply(item, expected, target) : MatchesRestoreApproval(item, target, expected, utcNow))
                ? null : "The recovery record does not match this core parking change.";
        }
        return ValidatePowerSchemeParams(action.TargetSchemeGuid, action.ExpectedActiveSchemeGuid, action.SnapshotId, id => loadSnapshot(id) is { } s ? JsonSerializer.Serialize(s) : null, knownSchemes, currentActive, utcNow);
    }

    private static string? ValidatePowerSchemeParams(Guid targetGuid, Guid expectedGuid, string snapshotId, Func<string, string?> readSnapshotJson, IReadOnlyCollection<Guid> knownSchemes, Guid currentActive, DateTime utcNow)
    {
        if (targetGuid == Guid.Empty || expectedGuid == Guid.Empty) return "The request is missing a power scheme.";
        if (targetGuid == expectedGuid) return "The request would not change the active scheme.";
        if (!knownSchemes.Contains(targetGuid)) return "The target power scheme does not exist.";
        if (currentActive != expectedGuid) return "The active power plan changed after approval. No change was made.";
        if (!Guid.TryParseExact(snapshotId, "N", out _)) return "The snapshot id is malformed.";
        string? raw = readSnapshotJson(snapshotId);
        if (raw == null) return "The recovery record for this change is missing.";
        SnapshotRecord? snap;
        try { snap = JsonSerializer.Deserialize<SnapshotRecord>(raw); } catch { return "The recovery record for this change is unreadable."; }
        if (snap == null || !string.Equals(snap.Id, snapshotId, StringComparison.OrdinalIgnoreCase) || snap.Items == null || snap.Items.Any(i => i == null))
            return "The recovery record does not match the request.";
        var item = snap.Items.Find(i => i.Category == "PowerPlan");
        if (item == null) return "The recovery record has no power plan entry.";
        string target = targetGuid.ToString(), expected = expectedGuid.ToString();
        return (MatchesApply(item, expected, target) || MatchesRestoreApproval(item, target, expected, utcNow)) ? null : "The recovery record does not describe this change.";
    }

    private static string? ValidateRegistry(PowerBrokerActionItem action, Func<string, SnapshotRecord?> loadSnapshot, DateTime utcNow)
    {
        bool allowed = action.IsRestore
            ? PowerBrokerRegistryWhitelist.IsAllowedForRestore(action.SubKeyPath, action.ValueName, action.ValueKind, action.ValueData, action.DeleteValue, out var rule)
            : PowerBrokerRegistryWhitelist.IsAllowed(action.SubKeyPath, action.ValueName, action.ValueKind, action.ValueData, action.DeleteValue, out rule);
        if (!allowed || rule == null)
            return "The requested HKLM registry target or value is not on the compile-time whitelist.";
        if (!string.IsNullOrWhiteSpace(action.OptimizerId) && !string.Equals(action.OptimizerId, rule.OptimizerId, StringComparison.OrdinalIgnoreCase))
            return "The optimizer identifier does not match the whitelisted registry rule.";
        var snap = loadSnapshot(action.SnapshotId);
        if (snap == null) return "The recovery record for this registry change is missing or unreadable.";
        var item = snap.Items.FirstOrDefault(i => string.Equals(i.Category, rule.OptimizerId, StringComparison.OrdinalIgnoreCase) && string.Equals(i.TargetName, rule.ValueName, StringComparison.OrdinalIgnoreCase));
        if (item == null) return "The recovery record does not contain a matching registry entry.";
        string desired = action.DeleteValue ? string.Empty : action.ValueData, expected = action.ExpectedCurrentValue ?? string.Empty;
        return (!action.IsRestore ? MatchesApply(item, expected, desired) : MatchesRestoreApproval(item, desired, expected, utcNow))
            ? null : "The recovery record does not corroborate this registry change.";
    }

    private static string? ValidateService(PowerBrokerActionItem action, Func<string, string?> readRel, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(action.ServiceName) || !SafeServiceNamePattern.IsMatch(action.ServiceName)) return "Invalid service name.";
        if (ProtectedServicesCatalog.IsProtected(action.ServiceName)) return "Protected core Windows and security services cannot be modified.";
        if (!string.Equals(action.TargetStatus, "Stopped", StringComparison.OrdinalIgnoreCase) && !string.Equals(action.TargetStatus, "Running", StringComparison.OrdinalIgnoreCase)) return "Unsupported target service status.";
        if (!(action.IsRestore ? AllowedRestoreStartTypes : AllowedApplyStartTypes).Contains(action.TargetStartType)) return "Unsupported target service start type.";
        if (TryReadJson<List<ServiceBackupRecord>>(readRel, "ManagementBackups/services.json", "service backup record", out var records) is { } err) return err;
        var backup = records?.Where(r => r != null).FirstOrDefault(r => string.Equals(r.ServiceName, action.ServiceName, StringComparison.OrdinalIgnoreCase));
        if (backup == null) return "No persisted backup entry matches the requested service.";
        if (!action.IsRestore)
        {
            bool startMatches = string.Equals(backup.OriginalStartType, action.ExpectedCurrentStartType, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(backup.ObservedStartType ?? backup.TargetStartType, action.ExpectedCurrentStartType, StringComparison.OrdinalIgnoreCase);
            bool statusMatches = string.IsNullOrWhiteSpace(action.ExpectedCurrentStatus) ||
                                 string.Equals(backup.OriginalStatus, action.ExpectedCurrentStatus, StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(backup.ObservedStatus ?? backup.TargetStatus, action.ExpectedCurrentStatus, StringComparison.OrdinalIgnoreCase);
            return backup.IsPendingOrApplied && string.Equals(backup.TargetStartType, action.TargetStartType, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(backup.TargetStatus, action.TargetStatus, StringComparison.OrdinalIgnoreCase) && startMatches && statusMatches
                ? null : "The service backup does not match the apply request.";
        }
        bool expectedMatches = string.Equals(backup.ObservedStartType ?? backup.TargetStartType, action.ExpectedCurrentStartType, StringComparison.OrdinalIgnoreCase);
        return string.Equals(backup.OriginalStartType, action.TargetStartType, StringComparison.OrdinalIgnoreCase) && string.Equals(backup.OriginalStatus, action.TargetStatus, StringComparison.OrdinalIgnoreCase) &&
               (expectedMatches || IsFreshConflictDecision(backup.LastConflictDecision, action.ExpectedCurrentStartType, utcNow)) ? null : "The service backup does not match the restore request.";
    }

    private static string? ValidateScheduledTask(PowerBrokerActionItem action, Func<string, string?> readRel, DateTime utcNow)
    {
        string path = action.TaskPath ?? string.Empty;
        if (string.IsNullOrWhiteSpace(path) || !path.StartsWith(@"\", StringComparison.Ordinal) || path.Contains("..", StringComparison.Ordinal) || path.Any(char.IsControl) || path.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase))
            return "Protected or invalid scheduled task path.";
        int boundary = path.LastIndexOf('\\');
        if (boundary < 0 || boundary == path.Length - 1) return "Invalid scheduled task path.";
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
        if (TryReadJson<TaskBackupRecord>(readRel, $"TaskBackups/{hash}.json", "scheduled task backup", out var backup) is { } bErr) return bErr;
        if (backup == null || !string.Equals(backup.Path, path, StringComparison.OrdinalIgnoreCase)) return "The scheduled task backup does not match the path.";
        if (action.IsRestore) return action.TargetEnabled == backup.Enabled ? null : "The scheduled task restore state does not match the backup.";
        if (action.TargetEnabled == backup.Enabled) return "The scheduled task request does not change the backed-up state.";
        if (TryReadJson<List<TaskIntentRecord>>(readRel, "ManagementBackups/task-intents.json", "scheduled task intent record", out var intents) is { } iErr) return iErr;
        return intents?.Any(i => i != null && string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase) && !i.IsRestore &&
                                 i.TargetEnabled == action.TargetEnabled && i.RequestedAtUtc != default &&
                                 utcNow - i.RequestedAtUtc <= PowerBrokerProtocol.MaxRequestAge) == true
            ? null : "The scheduled task request has no matching fresh persisted intent.";
    }

    private static string? ValidateHklmStartup(PowerBrokerActionItem action, Func<string, string?> readRel)
    {
        if (string.IsNullOrWhiteSpace(action.EntryName) || action.EntryName.Contains('\\', StringComparison.Ordinal) || action.EntryName.Any(char.IsControl)) return "Invalid HKLM startup entry name.";
        if (CatalogRepository.FindStartupEntry(action.EntryName)?.IsProtected == true) return "Protected startup entry cannot be modified.";
        if (TryReadJson<List<StartupBackupRecord>>(readRel, "ManagementBackups/startup.json", "startup backup record", out var records) is { } err) return err;
        var match = records?.Where(r => r != null).FirstOrDefault(r =>
            string.Equals(r.Name, action.EntryName, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(r.Location, "Registry (System)", StringComparison.OrdinalIgnoreCase) &&
            r.Use32BitView == action.Use32BitView && r.IsPendingOrApplied);
        return match == null ? "No startup backup entry matches this HKLM request." : match.TargetEnabled == action.TargetEnabled ? null : "The startup target state does not match the persisted intent.";
    }

    private static string? ValidateRestorePoint(PowerBrokerActionItem action, int count) =>
        count > 1 ? "Only one system restore point may be created per batch request." :
        string.IsNullOrWhiteSpace(action.RestorePointDescription) || action.RestorePointDescription.Length > 64 || action.RestorePointDescription.Any(ch => char.IsControl(ch) || ch is '\\' or '"' or '\'') ? "Invalid restore point description." : null;

    private static string? ValidateDns(PowerBrokerActionItem action, Func<string, SnapshotRecord?> loadSnapshot, DateTime utcNow)
    {
        if (!Guid.TryParse(action.InterfaceGuid, out var ifaceGuid) || ifaceGuid == Guid.Empty) return "Invalid network interface GUID.";
        if (string.IsNullOrWhiteSpace(action.AdapterName) || action.AdapterName.Any(char.IsControl)) return "Invalid network adapter name.";
        var v4 = action.Ipv4Servers ?? [];
        var v6 = action.Ipv6Servers ?? [];
        if (!action.IsRestore)
        {
            if (v4.Any(ip => !NetworkDnsPresets.IsSafeDnsAddress(ip, AddressFamily.InterNetwork)) || v6.Any(ip => !NetworkDnsPresets.IsSafeDnsAddress(ip, AddressFamily.InterNetworkV6)))
                return "One or more DNS IP addresses failed safety validation.";
            if (action.UseDhcp) return "Apply DNS request must select a verified preset.";
            if (!NetworkDnsPresets.IsAllowedPresetPayload(action.DnsPresetId, v4, v6, action.DohTemplate)) return "The DNS servers or DoH template do not match an approved preset.";
        }
        else
        {
            if (v4.Any(ip => !NetworkDnsPresets.IsValidRestoreDnsAddress(ip, AddressFamily.InterNetwork)) || v6.Any(ip => !NetworkDnsPresets.IsValidRestoreDnsAddress(ip, AddressFamily.InterNetworkV6)))
                return "One or more restore DNS IP addresses are invalid.";
            if (!string.IsNullOrEmpty(action.DohTemplate) && (!Uri.TryCreate(action.DohTemplate, UriKind.Absolute, out var dohUri) || !string.Equals(dohUri.Scheme, "https", StringComparison.OrdinalIgnoreCase)))
                return "Invalid DoH template URI.";
        }

        var snap = loadSnapshot(action.SnapshotId);
        if (snap == null) return "The recovery record for DNS change is missing or unreadable.";
        var item = snap.Items.FirstOrDefault(i => string.Equals(i.Category, "NetworkDns", StringComparison.OrdinalIgnoreCase) && string.Equals(i.TargetName, ifaceGuid.ToString("D"), StringComparison.OrdinalIgnoreCase));
        if (item == null) return "The recovery record has no matching network adapter entry.";
        if (!action.IsRestore) return item.Status == OptimizerStatus.Running && string.Equals(item.TargetValue, action.DnsPresetId, StringComparison.OrdinalIgnoreCase) ? null : "The recovery record does not match this DNS preset change.";

        AdapterDnsStateSnapshot? before;
        try { before = JsonSerializer.Deserialize<AdapterDnsStateSnapshot>(item.BeforeValue); } catch { return "The original DNS snapshot state is unreadable."; }
        if (before == null) return "The original DNS snapshot state is empty.";
        var beforeV4 = before.Ipv4Servers ?? [];
        var beforeV6 = before.Ipv6Servers ?? [];
        if (before.UseDhcp != action.UseDhcp || !beforeV4.SequenceEqual(v4, StringComparer.OrdinalIgnoreCase) || !beforeV6.SequenceEqual(v6, StringComparer.OrdinalIgnoreCase) ||
            !string.Equals(before.DohTemplate ?? string.Empty, action.DohTemplate ?? string.Empty, StringComparison.OrdinalIgnoreCase))
            return "The restore DNS payload does not match the original snapshot state.";
        return MatchesRestoreApproval(item, item.BeforeValue, action.ExpectedCurrentValue ?? string.Empty, utcNow) ? null : "The DNS restore change was not corroborated by the recovery record.";
    }

    private static string? TryReadJson<T>(Func<string, string?> readRel, string relPath, string label, out T? value)
    {
        value = default;
        string? raw = readRel(relPath);
        if (string.IsNullOrWhiteSpace(raw)) return $"The {label} is missing.";
        try { value = JsonSerializer.Deserialize<T>(raw); return null; } catch { return $"The {label} is unreadable."; }
    }

    private static bool MatchesApply(SnapshotItem item, string expected, string target) =>
        string.Equals(item.BeforeValue, expected, StringComparison.OrdinalIgnoreCase) && string.Equals(item.TargetValue, target, StringComparison.OrdinalIgnoreCase) && item.Status == OptimizerStatus.Running;

    private static bool MatchesRestoreApproval(SnapshotItem item, string beforeTarget, string expectedCurrent, DateTime utcNow) =>
        string.Equals(item.BeforeValue, beforeTarget, StringComparison.OrdinalIgnoreCase) && item.IsRestorable && item.RestoreStatus != OptimizerStatus.Success &&
        (string.Equals(item.AfterActualValue ?? item.TargetValue, expectedCurrent, StringComparison.OrdinalIgnoreCase) || IsFreshConflictDecision(item.LastConflictDecision, expectedCurrent, utcNow));

    private static bool IsFreshConflictDecision(SnapshotConflictDecision? decision, string? expectedCurrent, DateTime utcNow) =>
        decision is { KeepCurrentValue: false } d && string.Equals(d.ExpectedCurrentValue, expectedCurrent, StringComparison.OrdinalIgnoreCase) &&
        d.RequestedAt <= utcNow + PowerBrokerProtocol.MaxClockSkew && utcNow - d.RequestedAt <= PowerBrokerProtocol.MaxRequestAge;
}
