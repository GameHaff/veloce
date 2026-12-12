using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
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
            int? currentCoreParkingPercent = null)
        {
            if (request == null) return PowerBrokerValidation.Fail("The request is empty.");
            if (request.Version != PowerBrokerProtocol.CurrentVersion)
                return PowerBrokerValidation.Fail("Unsupported request version.");
            bool isSchemeChange = string.Equals(request.Operation, PowerBrokerProtocol.SetActiveSchemeOperation, StringComparison.Ordinal);
            bool isCoreParkingWrite = string.Equals(request.Operation, PowerBrokerProtocol.SetCoreParkingOperation, StringComparison.Ordinal);
            if (!isSchemeChange && !isCoreParkingWrite)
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

    }
}
