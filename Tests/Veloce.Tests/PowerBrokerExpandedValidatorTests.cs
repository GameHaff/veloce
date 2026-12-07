using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;
using Xunit;

namespace Veloce.Tests
{
    public class PowerBrokerExpandedValidatorTests
    {
        private const string RequesterSid = "S-1-5-21-1004336348-1177238915-682003330-1001";
        private static readonly string ProfileRoot = Path.Combine(Path.GetTempPath(), "veloce-broker-v2-profile");
        private static readonly string DataDirectory = Path.Combine(ProfileRoot, "AppData", "Local", "Veloce");
        private static readonly Guid BeforeScheme = Guid.Parse("381b4222-f694-41f0-9685-ff5bb260df2e");
        private static readonly Guid TargetScheme = Guid.Parse("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
        private static readonly string SnapshotId = Guid.NewGuid().ToString("N");
        private static readonly DateTime Now = new(2026, 12, 7, 1, 0, 0, DateTimeKind.Utc);
        private static readonly IReadOnlyCollection<Guid> KnownSchemes = new[] { BeforeScheme, TargetScheme };

        private static PowerBrokerRequest CreateBatchRequest(params PowerBrokerActionItem[] actions)
        {
            return new PowerBrokerRequest
            {
                Version = PowerBrokerProtocol.BatchVersion,
                RequestId = Guid.NewGuid().ToString("N"),
                Operation = PowerBrokerProtocol.ExecuteBatchOperation,
                RequesterSid = RequesterSid,
                CreatedUtc = Now,
                Actions = new List<PowerBrokerActionItem>(actions)
            };
        }

        private static PowerBrokerValidation ValidateBatch(
            PowerBrokerRequest request,
            Func<string, string?>? readSnapshotJson = null,
            Func<string, string?>? readRelativeDataJson = null,
            string? overridePath = null)
        {
            return PowerBrokerRequestValidator.ValidateBatch(
                request,
                overridePath ?? PowerBrokerProtocol.GetRequestPath(DataDirectory, request.RequestId),
                sid => sid == RequesterSid ? ProfileRoot : null,
                readSnapshotJson ?? (_ => null),
                readRelativeDataJson ?? (_ => null),
                KnownSchemes,
                BeforeScheme,
                Now);
        }

        [Fact]
        public void WhitelistedRegistryBatchAction_WithCorroboratingSnapshot_IsAccepted()
        {
            var action = new PowerBrokerActionItem
            {
                ActionType = PowerBrokerActionType.SetWhitelistedRegistryValue,
                SnapshotId = SnapshotId,
                OptimizerId = "OsTelemetryPolicy",
                SubKeyPath = @"SOFTWARE\Policies\Microsoft\Windows\DataCollection",
                ValueName = "AllowTelemetry",
                ValueKind = RegistryValueKind.DWord,
                ValueData = "1",
                ExpectedCurrentValue = "3"
            };

            var snap = new SnapshotRecord { Id = SnapshotId, GameName = "System Tweaks", ProcessName = "System" };
            snap.Items.Add(new SnapshotItem
            {
                Category = "OsTelemetryPolicy",
                TargetName = "AllowTelemetry",
                BeforeValue = "3",
                TargetValue = "1",
                Status = OptimizerStatus.Running
            });

            var req = CreateBatchRequest(action);
            var res = ValidateBatch(req, id => id == SnapshotId ? JsonSerializer.Serialize(snap) : null);
            Assert.True(res.IsValid, res.Error);
            Assert.Equal(DataDirectory, res.DataDirectory);
        }

        [Fact]
        public void AllowTelemetryZero_AndNonWhitelistedRegistryKey_AreRejected()
        {
            var zeroTelemetry = new PowerBrokerActionItem
            {
                ActionType = PowerBrokerActionType.SetWhitelistedRegistryValue,
                SnapshotId = SnapshotId,
                OptimizerId = "OsTelemetryPolicy",
                SubKeyPath = @"SOFTWARE\Policies\Microsoft\Windows\DataCollection",
                ValueName = "AllowTelemetry",
                ValueKind = RegistryValueKind.DWord,
                ValueData = "0",
                ExpectedCurrentValue = "3"
            };

            var arbitraryKey = new PowerBrokerActionItem
            {
                ActionType = PowerBrokerActionType.SetWhitelistedRegistryValue,
                SnapshotId = SnapshotId,
                OptimizerId = "Registry",
                SubKeyPath = @"SOFTWARE\Microsoft\Windows Defender\Real-Time Protection",
                ValueName = "DisableRealtimeMonitoring",
                ValueKind = RegistryValueKind.DWord,
                ValueData = "1",
                ExpectedCurrentValue = "0"
            };

            var snap = new SnapshotRecord { Id = SnapshotId };
            snap.Items.Add(new SnapshotItem
            {
                Category = "OsTelemetryPolicy",
                TargetName = "AllowTelemetry",
                BeforeValue = "3",
                TargetValue = "0",
                Status = OptimizerStatus.Running
            });

            Assert.False(ValidateBatch(CreateBatchRequest(zeroTelemetry), _ => JsonSerializer.Serialize(snap)).IsValid);
            Assert.False(ValidateBatch(CreateBatchRequest(arbitraryKey), _ => JsonSerializer.Serialize(snap)).IsValid);
        }

        [Theory]
        [InlineData("WinDefend")]
        [InlineData("SecurityHealthService")]
        [InlineData("mpssvc")]
        [InlineData("BFE")]
        [InlineData("wuauserv")]
        [InlineData("vgk")]
        [InlineData("vgc")]
        public void ProtectedCoreAndAntiCheatServices_AreHardRejected(string serviceName)
        {
            var action = new PowerBrokerActionItem
            {
                ActionType = PowerBrokerActionType.SetServiceStateAndStartType,
                ServiceName = serviceName,
                TargetStartType = "Manual",
                TargetStatus = "Stopped",
                ExpectedCurrentStartType = "Automatic",
                ExpectedCurrentStatus = "Running"
            };

            var backupJson = JsonSerializer.Serialize(new[]
            {
                new ServiceBackupRecord
                {
                    ServiceName = serviceName,
                    OriginalStartType = "Automatic",
                    OriginalStatus = "Running",
                    TargetStartType = "Manual",
                    TargetStatus = "Stopped",
                    IsPendingOrApplied = true
                }
            });

            var result = ValidateBatch(
                CreateBatchRequest(action),
                readRelativeDataJson: rel => rel == "ManagementBackups/services.json" ? backupJson : null);

            Assert.False(result.IsValid);
        }

        [Fact]
        public void NonProtectedServiceStop_WithBackupIntent_IsAccepted()
        {
            var action = new PowerBrokerActionItem
            {
                ActionType = PowerBrokerActionType.SetServiceStateAndStartType,
                ServiceName = "Spooler",
                TargetStartType = "Manual",
                TargetStatus = "Stopped",
                ExpectedCurrentStartType = "Automatic",
                ExpectedCurrentStatus = "Running"
            };

            var backupJson = JsonSerializer.Serialize(new[]
            {
                new ServiceBackupRecord
                {
                    ServiceName = "Spooler",
                    OriginalStartType = "Automatic",
                    OriginalStatus = "Running",
                    TargetStartType = "Manual",
                    TargetStatus = "Stopped",
                    IsPendingOrApplied = true
                }
            });

            var result = ValidateBatch(
                CreateBatchRequest(action),
                readRelativeDataJson: rel => rel == "ManagementBackups/services.json" ? backupJson : null);

            Assert.True(result.IsValid, result.Error);
        }

        [Fact]
        public void ProtectedMicrosoftScheduledTaskPath_IsHardRejected_WhileNvidiaTaskIsAccepted()
        {
            var protectedTask = new PowerBrokerActionItem
            {
                ActionType = PowerBrokerActionType.SetScheduledTaskState,
                TaskPath = @"\Microsoft\Windows\Defender\Windows Defender Scheduled Scan",
                TargetEnabled = false
            };
            var allowedTask = new PowerBrokerActionItem
            {
                ActionType = PowerBrokerActionType.SetScheduledTaskState,
                TaskPath = @"\NvTmRep_CrashReport1_{B2FE1952-0186-46C3-BAEC-A80AA35AC5B8}",
                TargetEnabled = false
            };

            string intentJson = JsonSerializer.Serialize(new[]
            {
                new TaskIntentRecord { Path = protectedTask.TaskPath, TargetEnabled = false, IsRestore = false },
                new TaskIntentRecord { Path = allowedTask.TaskPath, TargetEnabled = false, IsRestore = false }
            });
            string allowedHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(allowedTask.TaskPath.ToUpperInvariant())));
            string allowedBackupJson = JsonSerializer.Serialize(new TaskBackupRecord(allowedTask.TaskPath, true, "<Task />"));

            Func<string, string?> reader = rel => rel switch
            {
                "ManagementBackups/task-intents.json" => intentJson,
                _ when rel == $"TaskBackups/{allowedHash}.json" => allowedBackupJson,
                _ => null
            };

            Assert.False(ValidateBatch(CreateBatchRequest(protectedTask), readRelativeDataJson: reader).IsValid);

            var valid = ValidateBatch(CreateBatchRequest(allowedTask), readRelativeDataJson: reader);
            Assert.True(valid.IsValid, valid.Error);
        }

        [Fact]
        public void MultiActionBatchRequest_IsAcceptedInSingleBatch()
        {
            var copilot = new PowerBrokerActionItem
            {
                ActionType = PowerBrokerActionType.SetWhitelistedRegistryValue,
                SnapshotId = SnapshotId,
                OptimizerId = "WindowsCopilot",
                SubKeyPath = @"SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot",
                ValueName = "TurnOffWindowsCopilot",
                ValueKind = RegistryValueKind.DWord,
                ValueData = "1",
                ExpectedCurrentValue = string.Empty
            };
            var restorePoint = new PowerBrokerActionItem
            {
                ActionType = PowerBrokerActionType.CreateSystemRestorePoint,
                RestorePointDescription = "Veloce Optimization Checkpoint"
            };

            var snap = new SnapshotRecord { Id = SnapshotId, GameName = "Batch" };
            snap.Items.Add(new SnapshotItem
            {
                Category = "WindowsCopilot",
                TargetName = "TurnOffWindowsCopilot",
                BeforeValue = string.Empty,
                TargetValue = "1",
                Status = OptimizerStatus.Running
            });

            var res = ValidateBatch(
                CreateBatchRequest(restorePoint, copilot),
                id => id == SnapshotId ? JsonSerializer.Serialize(snap) : null);

            Assert.True(res.IsValid, res.Error);
        }

        [Fact]
        public void NetworkDnsAction_RejectsPrivateOrArbitraryDnsAndAcceptsWhitelistedPreset()
        {
            Guid nicId = Guid.Parse("7f2f8236-1111-4444-8888-9999aaaa0001");
            var beforeState = new AdapterDnsStateSnapshot
            {
                InterfaceGuid = nicId.ToString("D"),
                AdapterName = "Ethernet",
                UseDhcp = true
            };

            var snap = new SnapshotRecord { Id = SnapshotId };
            snap.Items.Add(new SnapshotItem
            {
                Category = "NetworkDns",
                TargetName = nicId.ToString("D"),
                BeforeValue = JsonSerializer.Serialize(beforeState),
                TargetValue = "Cloudflare",
                Status = OptimizerStatus.Running
            });

            var validDns = new PowerBrokerActionItem
            {
                ActionType = PowerBrokerActionType.SetNetworkAdapterDns,
                SnapshotId = SnapshotId,
                AdapterName = "Ethernet",
                InterfaceGuid = nicId.ToString("D"),
                DnsPresetId = "Cloudflare",
                Ipv4Servers = new List<string> { "1.1.1.1", "1.0.0.1" },
                Ipv6Servers = new List<string> { "2606:4700:4700::1111", "2606:4700:4700::1001" },
                DohTemplate = "https://cloudflare-dns.com/dns-query"
            };

            var rogueDns = new PowerBrokerActionItem
            {
                ActionType = PowerBrokerActionType.SetNetworkAdapterDns,
                SnapshotId = SnapshotId,
                AdapterName = "Ethernet",
                InterfaceGuid = nicId.ToString("D"),
                DnsPresetId = "Cloudflare",
                Ipv4Servers = new List<string> { "10.0.0.53" },
                DohTemplate = "https://evil.example/dns-query"
            };

            Assert.True(ValidateBatch(CreateBatchRequest(validDns), _ => JsonSerializer.Serialize(snap)).IsValid);
            Assert.False(ValidateBatch(CreateBatchRequest(rogueDns), _ => JsonSerializer.Serialize(snap)).IsValid);
        }

        [Fact]
        public void PathTraversal_UncAndNullByte_AndBatchLimit_AreRejected()
        {
            var action = new PowerBrokerActionItem
            {
                ActionType = PowerBrokerActionType.CreateSystemRestorePoint,
                RestorePointDescription = "Test"
            };

            Assert.False(PowerBrokerProtocol.IsSafeLocalFilePath(@"\\server\share\req.json"));
            Assert.False(PowerBrokerProtocol.IsSafeLocalFilePath("C:\\bad\0path\\req.json"));

            var hugeActions = new List<PowerBrokerActionItem>();
            for (int i = 0; i < PowerBrokerProtocol.MaxBatchActions + 1; i++)
                hugeActions.Add(action);

            var req = CreateBatchRequest(hugeActions.ToArray());
            Assert.False(ValidateBatch(req).IsValid);
        }
    }
}
