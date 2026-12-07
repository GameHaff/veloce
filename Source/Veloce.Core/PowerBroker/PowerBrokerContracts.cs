using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using Microsoft.Win32;

namespace Veloce.Core.PowerBroker
{
    public enum PowerBrokerOutcome
    {
        Applied = 0,
        Refused = 1,
        Failed = 2
    }

    public enum PowerBrokerActionType
    {
        SetPowerScheme = 0,
        SetWhitelistedRegistryValue = 1,
        SetServiceStateAndStartType = 2,
        SetScheduledTaskState = 3,
        ToggleHklmStartup = 4,
        CreateSystemRestorePoint = 5,
        SetNetworkAdapterDns = 6
    }

    public sealed class PowerBrokerActionItem
    {
        public PowerBrokerActionType ActionType { get; set; }
        public string SnapshotId { get; set; } = string.Empty;
        public string OptimizerId { get; set; } = string.Empty;

        // 1. SetPowerScheme / CoreParking
        public Guid TargetSchemeGuid { get; set; }
        public Guid ExpectedActiveSchemeGuid { get; set; }
        public int? CoreParkingMinCoresPercent { get; set; }
        public int? ExpectedCoreParkingPercent { get; set; }

        // 2. SetWhitelistedRegistryValue
        public string SubKeyPath { get; set; } = string.Empty;
        public string ValueName { get; set; } = string.Empty;
        public RegistryValueKind ValueKind { get; set; } = RegistryValueKind.DWord;
        public string ValueData { get; set; } = string.Empty;
        public bool DeleteValue { get; set; }
        public string ExpectedCurrentValue { get; set; } = string.Empty;

        // 3. SetServiceStateAndStartType
        public string ServiceName { get; set; } = string.Empty;
        public string TargetStartType { get; set; } = string.Empty;
        public string TargetStatus { get; set; } = string.Empty;
        public string ExpectedCurrentStartType { get; set; } = string.Empty;
        public string ExpectedCurrentStatus { get; set; } = string.Empty;

        // 4. SetScheduledTaskState
        public string TaskPath { get; set; } = string.Empty;
        public bool TargetEnabled { get; set; }

        // 5. ToggleHklmStartup
        public string EntryName { get; set; } = string.Empty;
        public bool Use32BitView { get; set; }

        // 6. CreateSystemRestorePoint
        public string RestorePointDescription { get; set; } = string.Empty;

        // 7. SetNetworkAdapterDns
        public string AdapterName { get; set; } = string.Empty;
        public string InterfaceGuid { get; set; } = string.Empty;
        public string DnsPresetId { get; set; } = string.Empty;
        public bool UseDhcp { get; set; }
        public List<string> Ipv4Servers { get; set; } = new();
        public List<string> Ipv6Servers { get; set; } = new();
        public string DohTemplate { get; set; } = string.Empty;

        public bool IsRestore { get; set; }
    }

    public sealed class PowerBrokerActionResult
    {
        public int Index { get; set; }
        public PowerBrokerActionType ActionType { get; set; }
        public PowerBrokerOutcome Outcome { get; set; }
        public string ObservedValue { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
    }

    /// <summary>
    /// A single-use request from the unelevated app to the elevated power broker.
    /// Supports both legacy v1 single power-scheme requests and v2 whitelisted batch requests.
    /// </summary>
    public sealed class PowerBrokerRequest
    {
        public int Version { get; set; } = PowerBrokerProtocol.CurrentVersion;
        public string RequestId { get; set; } = string.Empty;
        public string Operation { get; set; } = string.Empty;
        public Guid TargetSchemeGuid { get; set; }
        public Guid ExpectedActiveSchemeGuid { get; set; }
        public string SnapshotId { get; set; } = string.Empty;
        public string RequesterSid { get; set; } = string.Empty;
        public DateTime CreatedUtc { get; set; }
        public List<PowerBrokerActionItem> Actions { get; set; } = new();
    }

    /// <summary>The broker's report, written back into the requesting user's own data store.</summary>
    public sealed class PowerBrokerResult
    {
        public int Version { get; set; } = PowerBrokerProtocol.CurrentVersion;
        public string RequestId { get; set; } = string.Empty;
        public PowerBrokerOutcome Outcome { get; set; } = PowerBrokerOutcome.Refused;
        public Guid ObservedActiveSchemeGuid { get; set; }
        public string BrokerSid { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public DateTime CompletedUtc { get; set; }
        public List<PowerBrokerActionResult> ActionResults { get; set; } = new();
    }

    public static class PowerBrokerProtocol
    {
        public const int CurrentVersion = 1;
        public const int BatchVersion = 2;
        public const string SetActiveSchemeOperation = "SetActivePowerScheme";
        public const string ExecuteBatchOperation = "ExecuteBatch";
        public const string BrokerDirectoryName = "PowerBroker";
        public const int MaxRequestFileBytes = 64 * 1024;
        public const int MaxSnapshotFileBytes = 2 * 1024 * 1024;
        public const int MaxBatchActions = 32;
        public static readonly TimeSpan MaxRequestAge = TimeSpan.FromMinutes(5);
        public static readonly TimeSpan MaxClockSkew = TimeSpan.FromMinutes(1);

        public static string GetBrokerDirectory(string dataDirectory) =>
            Path.Combine(dataDirectory, BrokerDirectoryName);

        public static string GetRequestPath(string dataDirectory, string requestId) =>
            Path.Combine(GetBrokerDirectory(dataDirectory), requestId + ".request.json");

        public static string GetResultPath(string dataDirectory, string requestId) =>
            Path.Combine(GetBrokerDirectory(dataDirectory), requestId + ".result.json");

        public static bool IsSafeLocalFilePath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || path.IndexOf('\0') >= 0) return false;
            if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
                return false;
            return Path.IsPathFullyQualified(path);
        }

        public static bool HasReparsePointInPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return true;
            string fullPath = Path.GetFullPath(path);
            string? root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(root)) return true;

            string current = root;
            if (Directory.Exists(current) && File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                return true;

            string remainder = fullPath[root.Length..];
            foreach (string segment in remainder.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, segment);
                if (Directory.Exists(current) || File.Exists(current))
                {
                    if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                        return true;
                }
            }
            return false;
        }

        public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, SerializerOptions);

        public static T? Deserialize<T>(string json) where T : class =>
            JsonSerializer.Deserialize<T>(json, SerializerOptions);

        private static readonly JsonSerializerOptions SerializerOptions = new()
        {
            Converters = { new JsonStringEnumConverter() }
        };

        /// <summary>Writes a small file atomically (temp file, flush to disk, move over), rejecting reparse points.</summary>
        public static void WriteFileAtomic(string path, string content)
        {
            if (!IsSafeLocalFilePath(path))
                throw new InvalidOperationException("Refusing to write to a non-local path.");
            string directory = Path.GetDirectoryName(path) ?? throw new InvalidOperationException("Missing directory.");
            if (HasReparsePointInPath(directory))
                throw new InvalidOperationException("Refusing to traverse a reparse point.");
            Directory.CreateDirectory(directory);
            if (HasReparsePointInPath(directory) || HasReparsePointInPath(path))
                throw new InvalidOperationException("Refusing to write to a reparse point.");

            string tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
            byte[] bytes = Encoding.UTF8.GetBytes(content);
            try
            {
                using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        File.Move(tempPath, path, overwrite: true);
                        return;
                    }
                    catch (Exception ex) when (attempt < 4 && ex is IOException or UnauthorizedAccessException)
                    {
                        Thread.Sleep(20 << attempt);
                    }
                }
            }
            finally
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); }
                catch { }
            }
        }
    }
}
