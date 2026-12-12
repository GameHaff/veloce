using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Veloce.Core.Models;

namespace Veloce.Core.PowerBroker
{
    public sealed record PowerBrokerValidation(bool IsValid, string? Error, string? DataDirectory)
    {
        public static PowerBrokerValidation Fail(string error) => new(false, error, null);
    }

    /// <summary>
    /// Validates one elevation request at the broker boundary. Nothing the caller
    /// claims is trusted on its own: the request must sit in the data store of the
    /// user identified by its SID, it must be fresh and single-purpose, the target
    /// scheme must exist, the live active scheme must still match the value the user
    /// approved, and the recovery record persisted before the change must describe
    /// exactly this change. Any failed check refuses the request with no change made.
    /// </summary>
    public static class PowerBrokerRequestValidator
    {
        private static readonly Regex SidPattern = new(@"^S-1-\d+(-\d+)+$", RegexOptions.Compiled);

        public static PowerBrokerValidation Validate(
            PowerBrokerRequest? request,
            string requestFilePath,
            Func<string, string?> profilePathForSid,
            Func<string, string?> readSnapshotJson,
            IReadOnlyCollection<Guid> knownSchemes,
            Guid currentActiveScheme,
            DateTime utcNow,
            int? currentCoreParkingPercent = null,
            string? currentDnsDisplay = null)
        {
            if (request == null) return PowerBrokerValidation.Fail("The request is empty.");
            if (request.Version != PowerBrokerProtocol.CurrentVersion)
                return PowerBrokerValidation.Fail("Unsupported request version.");
            bool isSchemeChange = string.Equals(request.Operation, PowerBrokerProtocol.SetActiveSchemeOperation, StringComparison.Ordinal);
            bool isCoreParkingWrite = string.Equals(request.Operation, PowerBrokerProtocol.SetCoreParkingOperation, StringComparison.Ordinal);
            bool isRestorePoint = string.Equals(request.Operation, PowerBrokerProtocol.CreateRestorePointOperation, StringComparison.Ordinal);
            bool isDnsWrite = string.Equals(request.Operation, PowerBrokerProtocol.SetNetworkAdapterDnsOperation, StringComparison.Ordinal);
            if (!isSchemeChange && !isCoreParkingWrite && !isRestorePoint && !isDnsWrite)
                return PowerBrokerValidation.Fail("Unsupported operation.");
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
            if (isRestorePoint)
            {
                // Creating a restore point is protective, not destructive, so
                // no recovery record is required; the description is the only
                // caller-controlled input and is tightly bounded.
                string description = request.RestorePointDescription ?? string.Empty;
                if (description.Length == 0 || description.Length > 64 ||
                    description.Any(ch => char.IsControl(ch) || ch is '\\' or '"' or '\''))
                    return FailHere("The restore point description is invalid.");
                return new PowerBrokerValidation(true, null, dataDirectory);
            }
            if (isDnsWrite)
                return ValidateDnsWrite(request, readSnapshotJson, utcNow, dataDirectory, currentDnsDisplay);
            if (request.TargetSchemeGuid == Guid.Empty || request.ExpectedActiveSchemeGuid == Guid.Empty)
                return FailHere("The request is missing a power scheme.");
            if (!knownSchemes.Contains(request.TargetSchemeGuid))
                return FailHere("The target power scheme does not exist.");
            if (isSchemeChange)
            {
                if (request.TargetSchemeGuid == request.ExpectedActiveSchemeGuid)
                    return FailHere("The request would not change the active scheme.");
                if (currentActiveScheme != request.ExpectedActiveSchemeGuid)
                    return FailHere("The active power plan changed after approval. No change was made.");
            }
            else
            {
                // Core-parking write: the only writable setting is the
                // processor min-cores percent of an existing scheme, bounded
                // to 0-100, and the live value must still be the approved one.
                if (request.TargetCoreParkingPercent is not (>= 0 and <= 100) ||
                    request.ExpectedCoreParkingPercent is not (>= 0 and <= 100))
                    return FailHere("The core parking percent is out of range.");
                if (request.TargetCoreParkingPercent == request.ExpectedCoreParkingPercent)
                    return FailHere("The request would not change core parking.");
                if (currentCoreParkingPercent == null ||
                    currentCoreParkingPercent.Value != request.ExpectedCoreParkingPercent.Value)
                    return FailHere("The core parking value changed after approval. No change was made.");
            }

            if (!Guid.TryParseExact(request.SnapshotId, "N", out _))
                return FailHere("The snapshot id is malformed.");
            string? snapshotJson = readSnapshotJson(request.SnapshotId);
            if (snapshotJson == null)
                return FailHere("The recovery record for this change is missing.");
            SnapshotRecord? snapshot;
            try { snapshot = JsonSerializer.Deserialize<SnapshotRecord>(snapshotJson); }
            catch { return FailHere("The recovery record for this change is unreadable."); }
            if (snapshot == null || !string.Equals(snapshot.Id, request.SnapshotId, StringComparison.OrdinalIgnoreCase))
                return FailHere("The recovery record does not match the request.");

            if (isCoreParkingWrite)
                return ValidateCoreParkingRecord(request, snapshot, utcNow, dataDirectory);

            var item = snapshot.Items.Find(i => i.Category == "PowerPlan");
            if (item == null)
                return FailHere("The recovery record has no power plan entry.");
            string target = request.TargetSchemeGuid.ToString();
            string expected = request.ExpectedActiveSchemeGuid.ToString();
            bool apply = string.Equals(item.BeforeValue, expected, StringComparison.OrdinalIgnoreCase) &&
                         string.Equals(item.TargetValue, target, StringComparison.OrdinalIgnoreCase) &&
                         item.Status == OptimizerStatus.Running;
            bool restoreExpected = string.Equals(item.AfterActualValue ?? item.TargetValue, expected, StringComparison.OrdinalIgnoreCase);
            bool restoreConflictApproved = item.LastConflictDecision is { KeepCurrentValue: false } decision &&
                string.Equals(decision.ExpectedCurrentValue, expected, StringComparison.OrdinalIgnoreCase) &&
                decision.RequestedAt <= utcNow + PowerBrokerProtocol.MaxClockSkew &&
                utcNow - decision.RequestedAt <= PowerBrokerProtocol.MaxRequestAge;
            bool restore = string.Equals(item.BeforeValue, target, StringComparison.OrdinalIgnoreCase) &&
                           (restoreExpected || restoreConflictApproved) &&
                           item.IsRestorable && item.RestoreStatus != OptimizerStatus.Success;
            if (!apply && !restore)
                return FailHere("The recovery record does not describe this change.");

            return new PowerBrokerValidation(true, null, dataDirectory);
        }
        private static PowerBrokerValidation ValidateCoreParkingRecord(
            PowerBrokerRequest request, SnapshotRecord snapshot, DateTime utcNow, string dataDirectory)
        {
            PowerBrokerValidation FailHere(string error) => new(false, error, dataDirectory);
            string expectedTargetName = $"MinCores_{request.TargetSchemeGuid:D}";
            var item = snapshot.Items.Find(i => i.Category == "CoreParking" &&
                string.Equals(i.TargetName, expectedTargetName, StringComparison.OrdinalIgnoreCase));
            if (item == null)
                return FailHere("The recovery record has no core parking entry for this scheme.");

            string target = request.TargetCoreParkingPercent!.Value.ToString();
            string expected = request.ExpectedCoreParkingPercent!.Value.ToString();
            bool apply = string.Equals(item.BeforeValue, expected, StringComparison.Ordinal) &&
                         string.Equals(item.TargetValue, target, StringComparison.Ordinal) &&
                         item.Status == OptimizerStatus.Running;
            bool restoreExpected = string.Equals(item.AfterActualValue ?? item.TargetValue, expected, StringComparison.Ordinal);
            bool restoreConflictApproved = item.LastConflictDecision is { KeepCurrentValue: false } decision &&
                string.Equals(decision.ExpectedCurrentValue, expected, StringComparison.Ordinal) &&
                decision.RequestedAt <= utcNow + PowerBrokerProtocol.MaxClockSkew &&
                utcNow - decision.RequestedAt <= PowerBrokerProtocol.MaxRequestAge;
            bool restore = string.Equals(item.BeforeValue, target, StringComparison.Ordinal) &&
                           (restoreExpected || restoreConflictApproved) &&
                           item.IsMutated && item.IsRestorable &&
                           item.RestoreStatus != OptimizerStatus.Success;
            if (!apply && !restore)
                return FailHere("The recovery record does not describe this change.");

            return new PowerBrokerValidation(true, null, dataDirectory);
        }

        private static PowerBrokerValidation ValidateDnsWrite(
            PowerBrokerRequest request, Func<string, string?> readSnapshotJson,
            DateTime utcNow, string dataDirectory, string? currentDnsDisplay)
        {
            PowerBrokerValidation FailHere(string error) => new(false, error, dataDirectory);
            if (!Guid.TryParse(request.DnsInterfaceGuid, out var interfaceGuid) || interfaceGuid == Guid.Empty)
                return FailHere("The network interface id is invalid.");
            var ipv4 = request.DnsIpv4Servers ?? new System.Collections.Generic.List<string>();
            var ipv6 = request.DnsIpv6Servers ?? new System.Collections.Generic.List<string>();
            if (ipv4.Any(ip => !NetworkDnsPresets.IsSafeDnsAddress(ip, AddressFamily.InterNetwork)) ||
                ipv6.Any(ip => !NetworkDnsPresets.IsSafeDnsAddress(ip, AddressFamily.InterNetworkV6)))
                return FailHere("A DNS server address is not allowed.");
            string doh = DnsStateDisplay.NormalizeDohTemplate(request.DnsDohTemplate);
            if (!request.DnsIsRestore)
            {
                // Apply payloads must match an approved preset exactly,
                // including the DoH template.
                if (request.DnsUseDhcp ||
                    !NetworkDnsPresets.IsAllowedPresetPayload(request.DnsPresetId, ipv4, ipv6, doh))
                    return FailHere("The DNS servers or DoH template do not match an approved preset.");
            }
            else if (doh.Length > 0 &&
                     (!Uri.TryCreate(doh, UriKind.Absolute, out var dohUri) ||
                      dohUri.Scheme != Uri.UriSchemeHttps))
            {
                return FailHere("The DoH template is invalid.");
            }
            // The live adapter state, DoH template included, must still be
            // the value the user approved replacing.
            if (currentDnsDisplay == null ||
                !string.Equals(currentDnsDisplay, request.DnsExpectedCurrentValue, StringComparison.OrdinalIgnoreCase))
                return FailHere("The DNS configuration changed after approval. No change was made.");

            if (!Guid.TryParseExact(request.SnapshotId, "N", out _))
                return FailHere("The snapshot id is malformed.");
            string? snapshotJson = readSnapshotJson(request.SnapshotId);
            if (snapshotJson == null)
                return FailHere("The recovery record for this change is missing.");
            SnapshotRecord? snapshot;
            try { snapshot = JsonSerializer.Deserialize<SnapshotRecord>(snapshotJson); }
            catch { return FailHere("The recovery record for this change is unreadable."); }
            if (snapshot == null || !string.Equals(snapshot.Id, request.SnapshotId, StringComparison.OrdinalIgnoreCase))
                return FailHere("The recovery record does not match the request.");
            var item = snapshot.Items.Find(i => i.Category == "NetworkDns" &&
                string.Equals(i.TargetName, interfaceGuid.ToString("D"), StringComparison.OrdinalIgnoreCase));
            if (item == null)
                return FailHere("The recovery record has no DNS entry for this adapter.");

            if (!request.DnsIsRestore)
            {
                bool apply = item.Status == OptimizerStatus.Running &&
                    string.Equals(item.TargetValue, request.DnsPresetId, StringComparison.OrdinalIgnoreCase);
                return apply
                    ? new PowerBrokerValidation(true, null, dataDirectory)
                    : FailHere("The recovery record does not describe this DNS change.");
            }

            AdapterDnsStateSnapshot? before;
            try { before = JsonSerializer.Deserialize<AdapterDnsStateSnapshot>(item.BeforeValue); }
            catch { return FailHere("The original DNS state in the recovery record is unreadable."); }
            if (before == null ||
                !string.Equals(before.InterfaceGuid, interfaceGuid.ToString("D"), StringComparison.OrdinalIgnoreCase) ||
                before.UseDhcp != request.DnsUseDhcp ||
                !before.Ipv4Servers.SequenceEqual(ipv4, StringComparer.OrdinalIgnoreCase) ||
                !before.Ipv6Servers.SequenceEqual(ipv6, StringComparer.OrdinalIgnoreCase) ||
                !string.Equals(DnsStateDisplay.NormalizeDohTemplate(before.DohTemplate), doh,
                    StringComparison.OrdinalIgnoreCase) ||
                !item.IsMutated || !item.IsRestorable || item.RestoreStatus == OptimizerStatus.Success)
                return FailHere("The recovery record does not describe this DNS restore.");
            return new PowerBrokerValidation(true, null, dataDirectory);
        }

    }
}
