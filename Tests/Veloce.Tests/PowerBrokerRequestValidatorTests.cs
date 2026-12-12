using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;
using Xunit;

namespace Veloce.Tests
{
    public class PowerBrokerRequestValidatorTests
    {
        private const string RequesterSid = "S-1-5-21-1004336348-1177238915-682003330-1001";
        private static readonly string ProfileRoot = Path.Combine(Path.GetTempPath(), "veloce-broker-test-profile");
        private static readonly string DataDirectory = Path.Combine(ProfileRoot, "AppData", "Local", "Veloce");
        private static readonly Guid Before = Guid.Parse("381b4222-f694-41f0-9685-ff5bb260df2e");
        private static readonly Guid Target = Guid.Parse("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
        private static readonly Guid Unknown = Guid.Parse("11111111-2222-3333-4444-555555555555");
        private static readonly string SnapshotId = Guid.NewGuid().ToString("N");
        private static readonly DateTime Now = new(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc);
        private static readonly IReadOnlyCollection<Guid> Schemes = new[] { Before, Target };

        private static PowerBrokerRequest Request(Guid? target = null, Guid? expected = null, DateTime? created = null, string? sid = null)
        {
            return new PowerBrokerRequest
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Operation = PowerBrokerProtocol.SetActiveSchemeOperation,
                TargetSchemeGuid = target ?? Target,
                ExpectedActiveSchemeGuid = expected ?? Before,
                SnapshotId = SnapshotId,
                RequesterSid = sid ?? RequesterSid,
                CreatedUtc = created ?? Now
            };
        }

        private static string RequestPath(PowerBrokerRequest request) =>
            PowerBrokerProtocol.GetRequestPath(DataDirectory, request.RequestId);

        private static string JournalJson(Guid before, Guid target, OptimizerStatus status, string? after = null,
            SnapshotConflictDecision? conflictDecision = null)
        {
            var snapshot = new SnapshotRecord { Id = SnapshotId, GameName = "Fixture", ProcessName = "fixture" };
            snapshot.Items.Add(new SnapshotItem
            {
                Category = "PowerPlan",
                TargetName = "ActivePowerScheme",
                BeforeValue = before.ToString(),
                TargetValue = target.ToString(),
                AfterActualValue = after,
                Status = status,
                IsMutated = true,
                IsRestorable = true,
                LastConflictDecision = conflictDecision
            });
            return JsonSerializer.Serialize(snapshot);
        }

        private static PowerBrokerValidation Validate(
            PowerBrokerRequest request, string? snapshotJson, Guid current = default, string? path = null)
        {
            return PowerBrokerRequestValidator.Validate(
                request,
                path ?? RequestPath(request),
                sid => sid == RequesterSid ? ProfileRoot : null,
                _ => snapshotJson,
                Schemes,
                current == default ? Before : current,
                Now);
        }

        [Fact]
        public void ValidApplyRequest_IsAccepted_WithTheRequestersDataDirectory()
        {
            var result = Validate(Request(), JournalJson(Before, Target, OptimizerStatus.Running));
            Assert.True(result.IsValid, result.Error);
            Assert.Equal(DataDirectory, result.DataDirectory);
        }

        [Fact]
        public void ValidRestoreRequest_IsAccepted()
        {
            var request = Request(target: Before, expected: Target);
            var result = Validate(request, JournalJson(Before, Target, OptimizerStatus.Success, after: Target.ToString()), current: Target);
            Assert.True(result.IsValid, result.Error);
        }

        [Fact]
        public void RequestOutsideTheRequestersStore_IsRefused()
        {
            var request = Request();
            string foreign = Path.Combine(Path.GetTempPath(), "other-user", request.RequestId + ".request.json");
            var result = Validate(request, JournalJson(Before, Target, OptimizerStatus.Running), path: foreign);
            Assert.False(result.IsValid);
            Assert.Null(result.DataDirectory);
        }

        [Fact]
        public void StaleRequest_InsideStore_IsRefusedWithRequesterDataDirectory()
        {
            var result = Validate(Request(created: Now.AddMinutes(-10)), JournalJson(Before, Target, OptimizerStatus.Running));
            Assert.False(result.IsValid);
            Assert.Equal(DataDirectory, result.DataDirectory);
        }

        [Fact]
        public void StaleRequest_IsRefused()
        {
            var result = Validate(Request(created: Now.AddMinutes(-10)), JournalJson(Before, Target, OptimizerStatus.Running));
            Assert.False(result.IsValid);
        }

        [Fact]
        public void UnknownTargetScheme_IsRefused()
        {
            var result = Validate(Request(target: Unknown), JournalJson(Before, Unknown, OptimizerStatus.Running));
            Assert.False(result.IsValid);
        }

        [Fact]
        public void ActiveSchemeChangedAfterApproval_IsRefused()
        {
            var result = Validate(Request(), JournalJson(Before, Target, OptimizerStatus.Running), current: Target);
            Assert.False(result.IsValid);
        }

        [Fact]
        public void MissingRecoveryRecord_IsRefused()
        {
            var result = Validate(Request(), snapshotJson: null);
            Assert.False(result.IsValid);
        }

        [Fact]
        public void RecoveryRecordDescribingAnotherChange_IsRefused()
        {
            var result = Validate(Request(), JournalJson(Before, Unknown, OptimizerStatus.Running));
            Assert.False(result.IsValid);
        }

        [Fact]
        public void MalformedSid_IsRefused()
        {
            var result = Validate(Request(sid: "not-a-sid"), JournalJson(Before, Target, OptimizerStatus.Running));
            Assert.False(result.IsValid);
        }

        [Fact]
        public void NoOpRequest_IsRefused()
        {
            var result = Validate(Request(target: Before, expected: Before), JournalJson(Before, Before, OptimizerStatus.Running));
            Assert.False(result.IsValid);
        }

        [Fact]
        public void RequestIdMismatchWithFileName_IsRefused()
        {
            var request = Request();
            string other = PowerBrokerProtocol.GetRequestPath(DataDirectory, Guid.NewGuid().ToString("N"));
            var result = Validate(request, JournalJson(Before, Target, OptimizerStatus.Running), path: other);
            Assert.False(result.IsValid);
        }

        [Fact]
        public void ValidRestoreWithApprovedConflictDecision_IsAccepted()
        {
            var request = Request(target: Before, expected: Unknown);
            var decision = new SnapshotConflictDecision(Unknown.ToString(), KeepCurrentValue: false, Now);
            string json = JournalJson(Before, Target, OptimizerStatus.Success, after: Target.ToString(), conflictDecision: decision);

            var result = Validate(request, json, current: Unknown);
            Assert.True(result.IsValid, result.Error);
            Assert.Equal(DataDirectory, result.DataDirectory);
        }

        [Fact]
        public void RestoreWithExpiredConflictDecision_IsRefused()
        {
            var request = Request(target: Before, expected: Unknown);
            var decision = new SnapshotConflictDecision(Unknown.ToString(), KeepCurrentValue: false, Now.AddMinutes(-10));
            string json = JournalJson(Before, Target, OptimizerStatus.Success, after: Target.ToString(), conflictDecision: decision);

            var result = Validate(request, json, current: Unknown);
            Assert.False(result.IsValid);
        }

        [Fact]
        public void RestoreWithMismatchedConflictExpectedValue_IsRefused()
        {
            var request = Request(target: Before, expected: Unknown);
            var decision = new SnapshotConflictDecision(Target.ToString(), KeepCurrentValue: false, Now);
            string json = JournalJson(Before, Target, OptimizerStatus.Success, after: Target.ToString(), conflictDecision: decision);

            var result = Validate(request, json, current: Unknown);
            Assert.False(result.IsValid);
        }

        [Fact]
        public void RestoreWithKeepCurrentConflictDecision_IsRefused()
        {
            var request = Request(target: Before, expected: Unknown);
            var decision = new SnapshotConflictDecision(Unknown.ToString(), KeepCurrentValue: true, Now);
            string json = JournalJson(Before, Target, OptimizerStatus.Success, after: Target.ToString(), conflictDecision: decision);

            var result = Validate(request, json, current: Unknown);
            Assert.False(result.IsValid);
        }
        private static PowerBrokerRequest CoreParkingRequest(int targetPercent = 100, int expectedPercent = 50)
        {
            return new PowerBrokerRequest
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Operation = PowerBrokerProtocol.SetCoreParkingOperation,
                TargetSchemeGuid = Target,
                ExpectedActiveSchemeGuid = Target,
                TargetCoreParkingPercent = targetPercent,
                ExpectedCoreParkingPercent = expectedPercent,
                SnapshotId = SnapshotId,
                RequesterSid = RequesterSid,
                CreatedUtc = Now
            };
        }

        private static string CoreParkingJournalJson(string before, string target, OptimizerStatus status, string? after = null)
        {
            var snapshot = new SnapshotRecord { Id = SnapshotId, GameName = "Fixture", ProcessName = "fixture" };
            snapshot.Items.Add(new SnapshotItem
            {
                Category = "CoreParking",
                TargetName = $"MinCores_{Target:D}",
                BeforeValue = before,
                TargetValue = target,
                AfterActualValue = after,
                Status = status,
                IsMutated = true,
                IsRestorable = true
            });
            return JsonSerializer.Serialize(snapshot);
        }

        private static PowerBrokerValidation ValidateCoreParking(
            PowerBrokerRequest request, string? snapshotJson, int? currentPercent)
        {
            return PowerBrokerRequestValidator.Validate(
                request, RequestPath(request),
                sid => sid == RequesterSid ? ProfileRoot : null,
                _ => snapshotJson, Schemes, Target, Now, currentPercent);
        }

        [Fact]
        public void CoreParking_ValidApplyRequest_IsAccepted()
        {
            var result = ValidateCoreParking(CoreParkingRequest(),
                CoreParkingJournalJson("50", "100", OptimizerStatus.Running), currentPercent: 50);
            Assert.True(result.IsValid, result.Error);
        }

        [Fact]
        public void CoreParking_ValidRestoreRequest_IsAccepted()
        {
            var request = CoreParkingRequest(targetPercent: 50, expectedPercent: 100);
            var result = ValidateCoreParking(request,
                CoreParkingJournalJson("50", "100", OptimizerStatus.Success, after: "100"), currentPercent: 100);
            Assert.True(result.IsValid, result.Error);
        }

        [Fact]
        public void CoreParking_ValueChangedAfterApproval_IsRefused()
        {
            var result = ValidateCoreParking(CoreParkingRequest(),
                CoreParkingJournalJson("50", "100", OptimizerStatus.Running), currentPercent: 75);
            Assert.False(result.IsValid);
        }

        [Fact]
        public void CoreParking_OutOfRangePercent_IsRefused()
        {
            var result = ValidateCoreParking(CoreParkingRequest(targetPercent: 150),
                CoreParkingJournalJson("50", "150", OptimizerStatus.Running), currentPercent: 50);
            Assert.False(result.IsValid);
        }

        [Fact]
        public void CoreParking_RecordDescribingAnotherChange_IsRefused()
        {
            var result = ValidateCoreParking(CoreParkingRequest(),
                CoreParkingJournalJson("10", "100", OptimizerStatus.Running), currentPercent: 50);
            Assert.False(result.IsValid);
        }

        private static readonly Guid AdapterGuid = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

        private static PowerBrokerRequest DnsRequest(bool restore = false, string doh = "https://cloudflare-dns.com/dns-query")
        {
            return new PowerBrokerRequest
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Operation = PowerBrokerProtocol.SetNetworkAdapterDnsOperation,
                SnapshotId = SnapshotId,
                RequesterSid = RequesterSid,
                CreatedUtc = Now,
                DnsInterfaceGuid = AdapterGuid.ToString("D"),
                DnsPresetId = restore ? string.Empty : "Cloudflare",
                DnsUseDhcp = restore,
                DnsIpv4Servers = restore ? new System.Collections.Generic.List<string>() : new System.Collections.Generic.List<string> { "1.1.1.1", "1.0.0.1" },
                DnsIpv6Servers = restore ? new System.Collections.Generic.List<string>() : new System.Collections.Generic.List<string> { "2606:4700:4700::1111", "2606:4700:4700::1001" },
                DnsDohTemplate = restore ? string.Empty : doh,
                DnsExpectedCurrentValue = restore ? "Cloudflare" : "DHCP",
                DnsIsRestore = restore
            };
        }

        private static string DnsJournalJson()
        {
            var snapshot = new SnapshotRecord { Id = SnapshotId, GameName = "Fixture", ProcessName = "fixture" };
            var before = new AdapterDnsStateSnapshot
            {
                InterfaceGuid = AdapterGuid.ToString("D"), AdapterName = "Ethernet", UseDhcp = true
            };
            snapshot.Items.Add(new SnapshotItem
            {
                Category = "NetworkDns",
                TargetName = AdapterGuid.ToString("D"),
                BeforeValue = JsonSerializer.Serialize(before),
                TargetValue = "Cloudflare",
                AfterActualValue = "Cloudflare",
                Status = OptimizerStatus.Success,
                IsMutated = true,
                IsRestorable = true
            });
            return JsonSerializer.Serialize(snapshot);
        }

        private static PowerBrokerValidation ValidateDns(PowerBrokerRequest request, string currentDisplay)
        {
            return PowerBrokerRequestValidator.Validate(
                request, RequestPath(request),
                sid => sid == RequesterSid ? ProfileRoot : null,
                _ => DnsJournalJson(), Schemes, Before, Now, null, currentDisplay);
        }

        [Fact]
        public void Dns_ValidPresetApply_IsAccepted()
        {
            // Apply record must be Running; reuse journal then flip status via restore=false path
            var request = DnsRequest();
            string json = DnsJournalJson().Replace("\"Status\":0", "\"Status\":1");
            var result = PowerBrokerRequestValidator.Validate(
                request, RequestPath(request),
                sid => sid == RequesterSid ? ProfileRoot : null,
                _ => json, Schemes, Before, Now, null, "DHCP");
            Assert.True(result.IsValid, result.Error);
        }

        [Fact]
        public void Dns_PresetWithWrongDohTemplate_IsRefused()
        {
            var result = ValidateDns(DnsRequest(doh: "https://dns.google/dns-query"), "DHCP");
            Assert.False(result.IsValid);
        }

        [Fact]
        public void Dns_LiveStateChangedAfterApproval_IsRefused()
        {
            var result = ValidateDns(DnsRequest(restore: true), "8.8.8.8 (DoH:https://dns.google/dns-query)");
            Assert.False(result.IsValid);
        }

        [Fact]
        public void Dns_ValidRestoreToDhcp_IsAccepted()
        {
            var result = ValidateDns(DnsRequest(restore: true), "Cloudflare");
            Assert.True(result.IsValid, result.Error);
        }

    }
}
