using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using Veloce.Core.Management;
using Veloce.Core.Models;

namespace Veloce.Core.PowerBroker
{
    public sealed record PowerBrokerValidation(bool IsValid, string? Error, string? DataDirectory)
    {
        public static PowerBrokerValidation Fail(string error) => new(false, error, null);
    }

    /// <summary>
    /// Validates elevation requests at the broker boundary. Nothing the caller claims is trusted
    /// on its own: every v1 and v2 batch action must sit in the SID-resolved user store, be fresh
    /// and single-purpose, pass compile-time whitelists and protected-target checks, and match
    /// persisted snapshot or backup records in the requester's data directory.
    /// </summary>
    public static class PowerBrokerRequestValidator
    {
        private static readonly Regex SidPattern = new(@"^S-1-\d+(-\d+)+$", RegexOptions.Compiled);
        private static readonly Regex SafeServiceNamePattern = new(@"^[A-Za-z0-9_.\-\$ ]{1,256}$", RegexOptions.Compiled);

        private static readonly HashSet<string> AllowedApplyServiceStartTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            "Manual", "Automatic"
        };

        private static readonly HashSet<string> AllowedRestoreServiceStartTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            "Manual", "Automatic", "Disabled", "AutomaticDelayedStart"
        };

        public static PowerBrokerValidation Validate(
            PowerBrokerRequest? request,
            string requestFilePath,
            Func<string, string?> profilePathForSid,
            Func<string, string?> readSnapshotJson,
            IReadOnlyCollection<Guid> knownSchemes,
            Guid currentActiveScheme,
            DateTime utcNow)
        {
            return ValidateInternal(
                request,
                requestFilePath,
                profilePathForSid,
                readSnapshotJson,
                _ => null,
                knownSchemes,
                currentActiveScheme,
                utcNow);
        }

        public static PowerBrokerValidation ValidateBatch(
            PowerBrokerRequest? request,
            string requestFilePath,
            Func<string, string?> profilePathForSid,
            Func<string, string?> readSnapshotJson,
            Func<string, string?> readRelativeDataJson,
            IReadOnlyCollection<Guid> knownSchemes,
            Guid currentActiveScheme,
            DateTime utcNow)
        {
            return ValidateInternal(
                request,
                requestFilePath,
                profilePathForSid,
                readSnapshotJson,
                readRelativeDataJson,
                knownSchemes,
                currentActiveScheme,
                utcNow);
        }

        private static PowerBrokerValidation ValidateInternal(
            PowerBrokerRequest? request,
            string requestFilePath,
            Func<string, string?> profilePathForSid,
            Func<string, string?> readSnapshotJson,
            Func<string, string?> readRelativeDataJson,
            IReadOnlyCollection<Guid> knownSchemes,
            Guid currentActiveScheme,
            DateTime utcNow)
        {
            if (request == null) return PowerBrokerValidation.Fail("The request is empty.");
            if (!Guid.TryParseExact(request.RequestId, "N", out _) ||
                !string.Equals(Path.GetFileName(requestFilePath), request.RequestId + ".request.json", StringComparison.OrdinalIgnoreCase))
                return PowerBrokerValidation.Fail("The request id does not match the request file.");
            if (!SidPattern.IsMatch(request.RequesterSid))
                return PowerBrokerValidation.Fail("The requester SID is malformed.");

            string? profile = profilePathForSid(request.RequesterSid);
            if (string.IsNullOrWhiteSpace(profile))
                return PowerBrokerValidation.Fail("The requester profile could not be resolved.");
            string dataDirectory = Path.Combine(profile, "AppData", "Local", "Veloce");
            string brokerDirectory = PowerBrokerProtocol.GetBrokerDirectory(dataDirectory);
            if (!PowerBrokerProtocol.IsSafeLocalFilePath(requestFilePath) ||
                !string.Equals(
                    Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(Path.GetFullPath(requestFilePath)) ?? string.Empty),
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(brokerDirectory)),
                    StringComparison.OrdinalIgnoreCase))
                return PowerBrokerValidation.Fail("The request is outside the requester's data store.");

            PowerBrokerValidation FailHere(string error) => new(false, error, dataDirectory);

            if (request.CreatedUtc > utcNow + PowerBrokerProtocol.MaxClockSkew ||
                utcNow - request.CreatedUtc > PowerBrokerProtocol.MaxRequestAge)
                return FailHere("The request is stale. Review the change again.");

            // Legacy v1 single active power scheme request.
            if (request.Version == PowerBrokerProtocol.CurrentVersion)
            {
                if (!string.Equals(request.Operation, PowerBrokerProtocol.SetActiveSchemeOperation, StringComparison.Ordinal))
                    return FailHere("Unsupported operation.");

                string? error = ValidatePowerSchemeParams(
                    request.TargetSchemeGuid,
                    request.ExpectedActiveSchemeGuid,
                    request.SnapshotId,
                    readSnapshotJson,
                    knownSchemes,
                    currentActiveScheme,
                    utcNow);
                return error == null ? new PowerBrokerValidation(true, null, dataDirectory) : FailHere(error);
            }

            // Extended v2 whitelisted batch request.
            if (request.Version != PowerBrokerProtocol.BatchVersion)
                return FailHere("Unsupported request version.");
            if (!string.Equals(request.Operation, PowerBrokerProtocol.ExecuteBatchOperation, StringComparison.Ordinal))
                return FailHere("Unsupported operation.");
            if (request.Actions == null || request.Actions.Count == 0)
                return FailHere("The batch request contains no actions.");
            if (request.Actions.Count > PowerBrokerProtocol.MaxBatchActions)
                return FailHere("The batch request exceeds the maximum action count.");

            var snapshotCache = new Dictionary<string, SnapshotRecord?>(StringComparer.OrdinalIgnoreCase);
            SnapshotRecord? LoadSnapshot(string snapshotId)
            {
                if (!Guid.TryParseExact(snapshotId, "N", out _)) return null;
                if (snapshotCache.TryGetValue(snapshotId, out var cached)) return cached;
                string? raw = readSnapshotJson(snapshotId);
                if (raw == null)
                {
                    snapshotCache[snapshotId] = null;
                    return null;
                }
                try
                {
                    var parsed = JsonSerializer.Deserialize<SnapshotRecord>(raw);
                    if (parsed != null && !string.Equals(parsed.Id, snapshotId, StringComparison.OrdinalIgnoreCase))
                        parsed = null;
                    snapshotCache[snapshotId] = parsed;
                    return parsed;
                }
                catch
                {
                    snapshotCache[snapshotId] = null;
                    return null;
                }
            }

            int restorePointCount = 0;
            for (int i = 0; i < request.Actions.Count; i++)
            {
                var action = request.Actions[i];
                if (action == null) return FailHere($"Batch action {i} is null.");

                string? actionError = action.ActionType switch
                {
                    PowerBrokerActionType.SetPowerScheme => ValidatePowerSchemeOrCoreParkingAction(
                        action, LoadSnapshot, knownSchemes, currentActiveScheme, utcNow),
                    PowerBrokerActionType.SetWhitelistedRegistryValue => ValidateRegistryAction(
                        action, LoadSnapshot, utcNow),
                    PowerBrokerActionType.SetServiceStateAndStartType => ValidateServiceAction(
                        action, readRelativeDataJson, utcNow),
                    PowerBrokerActionType.SetScheduledTaskState => ValidateScheduledTaskAction(
                        action, readRelativeDataJson),
                    PowerBrokerActionType.ToggleHklmStartup => ValidateHklmStartupAction(
                        action, readRelativeDataJson),
                    PowerBrokerActionType.CreateSystemRestorePoint => ValidateRestorePointAction(
                        action, ++restorePointCount),
                    PowerBrokerActionType.SetNetworkAdapterDns => ValidateDnsAction(
                        action, LoadSnapshot, utcNow),
                    _ => "Unsupported whitelisted broker action."
                };

                if (actionError != null)
                    return FailHere($"Action {i} ({action.ActionType}) refused: {actionError}");
            }

            return new PowerBrokerValidation(true, null, dataDirectory);
        }

        private static string? ValidatePowerSchemeOrCoreParkingAction(
            PowerBrokerActionItem action,
            Func<string, SnapshotRecord?> loadSnapshot,
            IReadOnlyCollection<Guid> knownSchemes,
            Guid currentActiveScheme,
            DateTime utcNow)
        {
            if (action.CoreParkingMinCoresPercent.HasValue)
            {
                int pct = action.CoreParkingMinCoresPercent.Value;
                if (pct < 0 || pct > 100)
                    return "Core parking percentage must be between 0 and 100.";
                if (action.TargetSchemeGuid == Guid.Empty || !knownSchemes.Contains(action.TargetSchemeGuid))
                    return "The target power scheme does not exist.";
                var snapshot = loadSnapshot(action.SnapshotId);
                if (snapshot == null) return "The recovery record for core parking is missing or unreadable.";

                var item = snapshot.Items.FirstOrDefault(i =>
                    string.Equals(i.Category, "CoreParking", StringComparison.OrdinalIgnoreCase) &&
                    (string.Equals(i.TargetName, $"MinCores_{action.TargetSchemeGuid:D}", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(i.TargetName, $"MinCores:{action.TargetSchemeGuid:D}", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(i.TargetName, "MinCores", StringComparison.OrdinalIgnoreCase)));
                if (item == null) return "The recovery record has no matching core parking entry.";

                string target = pct.ToString();
                string expected = action.ExpectedCoreParkingPercent?.ToString() ?? string.Empty;
                bool apply = !action.IsRestore &&
                    string.Equals(item.BeforeValue, expected, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(item.TargetValue, target, StringComparison.OrdinalIgnoreCase) &&
                    item.Status == OptimizerStatus.Running;
                bool restore = action.IsRestore &&
                    MatchesRestoreApproval(item, target, expected, utcNow);
                return (apply || restore) ? null : "The recovery record does not match this core parking change.";
            }

            return ValidatePowerSchemeParams(
                action.TargetSchemeGuid,
                action.ExpectedActiveSchemeGuid,
                action.SnapshotId,
                id =>
                {
                    var snap = loadSnapshot(id);
                    return snap == null ? null : JsonSerializer.Serialize(snap);
                },
                knownSchemes,
                currentActiveScheme,
                utcNow);
        }

        private static string? ValidatePowerSchemeParams(
            Guid targetSchemeGuid,
            Guid expectedActiveSchemeGuid,
            string snapshotId,
            Func<string, string?> readSnapshotJson,
            IReadOnlyCollection<Guid> knownSchemes,
            Guid currentActiveScheme,
            DateTime utcNow)
        {
            if (targetSchemeGuid == Guid.Empty || expectedActiveSchemeGuid == Guid.Empty)
                return "The request is missing a power scheme.";
            if (targetSchemeGuid == expectedActiveSchemeGuid)
                return "The request would not change the active scheme.";
            if (!knownSchemes.Contains(targetSchemeGuid))
                return "The target power scheme does not exist.";
            if (currentActiveScheme != expectedActiveSchemeGuid)
                return "The active power plan changed after approval. No change was made.";

            if (!Guid.TryParseExact(snapshotId, "N", out _))
                return "The snapshot id is malformed.";
            string? snapshotJson = readSnapshotJson(snapshotId);
            if (snapshotJson == null)
                return "The recovery record for this change is missing.";
            SnapshotRecord? snapshot;
            try { snapshot = JsonSerializer.Deserialize<SnapshotRecord>(snapshotJson); }
            catch { return "The recovery record for this change is unreadable."; }
            if (snapshot == null || !string.Equals(snapshot.Id, snapshotId, StringComparison.OrdinalIgnoreCase))
                return "The recovery record does not match the request.";

            var item = snapshot.Items.Find(i => i.Category == "PowerPlan");
            if (item == null)
                return "The recovery record has no power plan entry.";
            string target = targetSchemeGuid.ToString();
            string expected = expectedActiveSchemeGuid.ToString();
            bool apply = string.Equals(item.BeforeValue, expected, StringComparison.OrdinalIgnoreCase) &&
                         string.Equals(item.TargetValue, target, StringComparison.OrdinalIgnoreCase) &&
                         item.Status == OptimizerStatus.Running;
            bool restore = MatchesRestoreApproval(item, target, expected, utcNow);
            if (!apply && !restore)
                return "The recovery record does not describe this change.";
            return null;
        }

        private static string? ValidateRegistryAction(
            PowerBrokerActionItem action,
            Func<string, SnapshotRecord?> loadSnapshot,
            DateTime utcNow)
        {
            if (!PowerBrokerRegistryWhitelist.IsAllowed(
                    action.SubKeyPath, action.ValueName, action.ValueKind, action.ValueData, action.DeleteValue, out var rule) ||
                rule == null)
                return "The requested HKLM registry target or value is not on the compile-time whitelist.";

            if (!string.IsNullOrWhiteSpace(action.OptimizerId) &&
                !string.Equals(action.OptimizerId, rule.OptimizerId, StringComparison.OrdinalIgnoreCase))
                return "The optimizer identifier does not match the whitelisted registry rule.";

            var snapshot = loadSnapshot(action.SnapshotId);
            if (snapshot == null)
                return "The recovery record for this registry change is missing or unreadable.";

            var item = snapshot.Items.FirstOrDefault(i =>
                string.Equals(i.Category, rule.OptimizerId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(i.TargetName, rule.ValueName, StringComparison.OrdinalIgnoreCase));
            if (item == null)
                return "The recovery record does not contain a matching registry entry.";

            string desired = action.DeleteValue ? string.Empty : action.ValueData;
            string expected = action.ExpectedCurrentValue ?? string.Empty;
            bool apply = !action.IsRestore &&
                         string.Equals(item.BeforeValue, expected, StringComparison.OrdinalIgnoreCase) &&
                         string.Equals(item.TargetValue, desired, StringComparison.OrdinalIgnoreCase) &&
                         item.Status == OptimizerStatus.Running;
            bool restore = action.IsRestore && MatchesRestoreApproval(item, desired, expected, utcNow);
            return (apply || restore) ? null : "The recovery record does not corroborate this registry change.";
        }

        private static string? ValidateServiceAction(
            PowerBrokerActionItem action,
            Func<string, string?> readRelativeDataJson,
            DateTime utcNow)
        {
            if (string.IsNullOrWhiteSpace(action.ServiceName) || !SafeServiceNamePattern.IsMatch(action.ServiceName))
                return "Invalid service name.";
            if (ProtectedServicesCatalog.IsProtected(action.ServiceName))
                return "Protected core Windows and security services cannot be modified.";

            if (!string.Equals(action.TargetStatus, "Stopped", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(action.TargetStatus, "Running", StringComparison.OrdinalIgnoreCase))
                return "Unsupported target service status.";

            var allowedStartTypes = action.IsRestore ? AllowedRestoreServiceStartTypes : AllowedApplyServiceStartTypes;
            if (!allowedStartTypes.Contains(action.TargetStartType))
                return "Unsupported target service start type.";

            string? rawBackups = readRelativeDataJson("ManagementBackups/services.json");
            if (string.IsNullOrWhiteSpace(rawBackups))
                return "The service backup record is missing.";

            List<ServiceBackupRecord>? records;
            try { records = JsonSerializer.Deserialize<List<ServiceBackupRecord>>(rawBackups); }
            catch { return "The service backup record is unreadable."; }

            var backup = records?.FirstOrDefault(r =>
                string.Equals(r.ServiceName, action.ServiceName, StringComparison.OrdinalIgnoreCase));
            if (backup == null)
                return "No persisted backup entry matches the requested service.";

            if (!action.IsRestore)
            {
                bool matchesApply = backup.IsPendingOrApplied &&
                    string.Equals(backup.TargetStartType, action.TargetStartType, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(backup.TargetStatus, action.TargetStatus, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(backup.OriginalStartType, action.ExpectedCurrentStartType, StringComparison.OrdinalIgnoreCase);
                return matchesApply ? null : "The service backup does not match the apply request.";
            }

            bool expectedMatchesObserved = string.Equals(
                backup.ObservedStartType ?? backup.TargetStartType,
                action.ExpectedCurrentStartType,
                StringComparison.OrdinalIgnoreCase);
            bool conflictApproved = backup.LastConflictDecision is { KeepCurrentValue: false } decision &&
                string.Equals(decision.ExpectedCurrentValue, action.ExpectedCurrentStartType, StringComparison.OrdinalIgnoreCase) &&
                decision.RequestedAt <= utcNow + PowerBrokerProtocol.MaxClockSkew &&
                utcNow - decision.RequestedAt <= PowerBrokerProtocol.MaxRequestAge;

            bool matchesRestore =
                string.Equals(backup.OriginalStartType, action.TargetStartType, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(backup.OriginalStatus, action.TargetStatus, StringComparison.OrdinalIgnoreCase) &&
                (expectedMatchesObserved || conflictApproved);

            return matchesRestore ? null : "The service backup does not match the restore request.";
        }

        private static string? ValidateScheduledTaskAction(
            PowerBrokerActionItem action,
            Func<string, string?> readRelativeDataJson)
        {
            string path = action.TaskPath ?? string.Empty;
            if (string.IsNullOrWhiteSpace(path) ||
                !path.StartsWith(@"\", StringComparison.Ordinal) ||
                path.Contains("..", StringComparison.Ordinal) ||
                path.Any(char.IsControl) ||
                path.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase))
                return "Protected or invalid scheduled task path.";
            int boundary = path.LastIndexOf('\\');
            if (boundary < 0 || boundary == path.Length - 1)
                return "Invalid scheduled task path.";

            string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
            string? backupRaw = readRelativeDataJson($"TaskBackups/{hash}.json");
            if (string.IsNullOrWhiteSpace(backupRaw))
                return "The scheduled task backup is missing.";

            TaskBackupRecord? backup;
            try { backup = JsonSerializer.Deserialize<TaskBackupRecord>(backupRaw); }
            catch { return "The scheduled task backup is unreadable."; }
            if (backup == null || !string.Equals(backup.Path, path, StringComparison.OrdinalIgnoreCase))
                return "The scheduled task backup does not match the path.";

            if (action.IsRestore)
            {
                return action.TargetEnabled == backup.Enabled
                    ? null
                    : "The scheduled task restore state does not match the backup.";
            }

            if (action.TargetEnabled == backup.Enabled)
                return "The scheduled task request does not change the backed-up state.";

            string? intentRaw = readRelativeDataJson("ManagementBackups/task-intents.json");
            if (string.IsNullOrWhiteSpace(intentRaw))
                return "The scheduled task intent record is missing.";
            try
            {
                var intents = JsonSerializer.Deserialize<List<TaskIntentRecord>>(intentRaw);
                bool hasIntent = intents?.Any(intent =>
                    string.Equals(intent.Path, path, StringComparison.OrdinalIgnoreCase) &&
                    !intent.IsRestore &&
                    intent.TargetEnabled == action.TargetEnabled) == true;
                return hasIntent ? null : "The scheduled task request has no matching persisted intent.";
            }
            catch
            {
                return "The scheduled task intent record is unreadable.";
            }
        }

        private static string? ValidateHklmStartupAction(
            PowerBrokerActionItem action,
            Func<string, string?> readRelativeDataJson)
        {
            if (string.IsNullOrWhiteSpace(action.EntryName) ||
                action.EntryName.Contains('\\', StringComparison.Ordinal) ||
                action.EntryName.Any(char.IsControl))
                return "Invalid HKLM startup entry name.";

            string? raw = readRelativeDataJson("ManagementBackups/startup.json");
            if (string.IsNullOrWhiteSpace(raw))
                return "The startup backup record is missing.";

            try
            {
                var records = JsonSerializer.Deserialize<List<StartupBackupRecord>>(raw);
                var match = records?.FirstOrDefault(r =>
                    string.Equals(r.Name, action.EntryName, StringComparison.OrdinalIgnoreCase) &&
                    r.Use32BitView == action.Use32BitView &&
                    r.IsPendingOrApplied);
                if (match == null)
                    return "No startup backup entry matches this HKLM request.";
                return match.TargetEnabled == action.TargetEnabled
                    ? null
                    : "The startup target state does not match the persisted intent.";
            }
            catch
            {
                return "The startup backup record is unreadable.";
            }
        }

        private static string? ValidateRestorePointAction(PowerBrokerActionItem action, int count)
        {
            if (count > 1)
                return "Only one system restore point may be created per batch request.";
            string desc = action.RestorePointDescription ?? string.Empty;
            if (string.IsNullOrWhiteSpace(desc) || desc.Length > 64 ||
                desc.Any(ch => char.IsControl(ch) || ch == '\\' || ch == '"' || ch == '\''))
                return "Invalid restore point description.";
            return null;
        }

        private static string? ValidateDnsAction(
            PowerBrokerActionItem action,
            Func<string, SnapshotRecord?> loadSnapshot,
            DateTime utcNow)
        {
            if (!Guid.TryParse(action.InterfaceGuid, out var ifaceGuid) || ifaceGuid == Guid.Empty)
                return "Invalid network interface GUID.";
            if (string.IsNullOrWhiteSpace(action.AdapterName) || action.AdapterName.Any(char.IsControl))
                return "Invalid network adapter name.";

            var v4 = action.Ipv4Servers ?? new List<string>();
            var v6 = action.Ipv6Servers ?? new List<string>();
            if (v4.Any(ip => !NetworkDnsPresets.IsSafeDnsAddress(ip, AddressFamily.InterNetwork)) ||
                v6.Any(ip => !NetworkDnsPresets.IsSafeDnsAddress(ip, AddressFamily.InterNetworkV6)))
                return "One or more DNS IP addresses failed safety validation.";

            if (!action.IsRestore)
            {
                if (action.UseDhcp)
                    return "Apply DNS request must select a verified preset.";
                if (!NetworkDnsPresets.IsAllowedPresetPayload(action.DnsPresetId, v4, v6, action.DohTemplate))
                    return "The DNS servers or DoH template do not match an approved preset.";
            }
            else if (!string.IsNullOrEmpty(action.DohTemplate) &&
                     !Uri.TryCreate(action.DohTemplate, UriKind.Absolute, out _))
            {
                return "Invalid DoH template URI.";
            }

            var snapshot = loadSnapshot(action.SnapshotId);
            if (snapshot == null)
                return "The recovery record for DNS change is missing or unreadable.";

            var item = snapshot.Items.FirstOrDefault(i =>
                string.Equals(i.Category, "NetworkDns", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(i.TargetName, ifaceGuid.ToString("D"), StringComparison.OrdinalIgnoreCase));
            if (item == null)
                return "The recovery record has no matching network adapter entry.";

            if (!action.IsRestore)
            {
                bool apply = item.Status == OptimizerStatus.Running &&
                    string.Equals(item.TargetValue, action.DnsPresetId, StringComparison.OrdinalIgnoreCase);
                return apply ? null : "The recovery record does not match this DNS preset change.";
            }

            AdapterDnsStateSnapshot? beforeState;
            try { beforeState = JsonSerializer.Deserialize<AdapterDnsStateSnapshot>(item.BeforeValue); }
            catch { return "The original DNS snapshot state is unreadable."; }
            if (beforeState == null)
                return "The original DNS snapshot state is empty.";

            bool matchesBefore =
                beforeState.UseDhcp == action.UseDhcp &&
                beforeState.Ipv4Servers.SequenceEqual(v4, StringComparer.OrdinalIgnoreCase) &&
                beforeState.Ipv6Servers.SequenceEqual(v6, StringComparer.OrdinalIgnoreCase) &&
                string.Equals(beforeState.DohTemplate ?? string.Empty, action.DohTemplate ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            if (!matchesBefore)
                return "The restore DNS payload does not match the original snapshot state.";

            bool restore = MatchesRestoreApproval(item, item.BeforeValue, action.ExpectedCurrentValue ?? string.Empty, utcNow);
            return restore ? null : "The DNS restore change was not corroborated by the recovery record.";
        }

        private static bool MatchesRestoreApproval(SnapshotItem item, string beforeTarget, string expectedCurrent, DateTime utcNow)
        {
            if (!string.Equals(item.BeforeValue, beforeTarget, StringComparison.OrdinalIgnoreCase))
                return false;
            if (!item.IsRestorable || item.RestoreStatus == OptimizerStatus.Success)
                return false;

            bool restoreExpected = string.Equals(item.AfterActualValue ?? item.TargetValue, expectedCurrent, StringComparison.OrdinalIgnoreCase);
            bool restoreConflictApproved = item.LastConflictDecision is { KeepCurrentValue: false } decision &&
                string.Equals(decision.ExpectedCurrentValue, expectedCurrent, StringComparison.OrdinalIgnoreCase) &&
                decision.RequestedAt <= utcNow + PowerBrokerProtocol.MaxClockSkew &&
                utcNow - decision.RequestedAt <= PowerBrokerProtocol.MaxRequestAge;
            return restoreExpected || restoreConflictApproved;
        }
    }
}
