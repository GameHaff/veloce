using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace Veloce.Core.PowerBroker
{
    public enum PowerBrokerOutcome
    {
        Applied = 0,
        Refused = 1,
        Failed = 2
    }

    /// <summary>
    /// A single-use request from the unelevated app to the elevated power broker.
    /// The request is written into the requesting user's own data store after the
    /// recovery record for the change has already been persisted.
    /// </summary>
    public sealed class PowerBrokerRequest
    {
        public int Version { get; set; } = PowerBrokerProtocol.CurrentVersion;
        public string RequestId { get; set; } = string.Empty;
        public string Operation { get; set; } = string.Empty;
        public Guid TargetSchemeGuid { get; set; }
        public Guid ExpectedActiveSchemeGuid { get; set; }
        /// <summary>Core-parking write only: percent to write into TargetSchemeGuid.</summary>
        public int? TargetCoreParkingPercent { get; set; }
        /// <summary>Core-parking write only: percent the user approved replacing.</summary>
        public int? ExpectedCoreParkingPercent { get; set; }
        /// <summary>Create-restore-point only: sanitized description (max 64 chars).</summary>
        public string RestorePointDescription { get; set; } = string.Empty;
        // Network DNS write only. The payload must match an approved preset
        // exactly (servers and DoH template) for apply, or the snapshot's
        // recorded original state exactly for restore.
        public string DnsInterfaceGuid { get; set; } = string.Empty;
        public string DnsPresetId { get; set; } = string.Empty;
        public bool DnsUseDhcp { get; set; }
        public System.Collections.Generic.List<string> DnsIpv4Servers { get; set; } = new();
        public System.Collections.Generic.List<string> DnsIpv6Servers { get; set; } = new();
        public string DnsDohTemplate { get; set; } = string.Empty;
        public string DnsExpectedCurrentValue { get; set; } = string.Empty;
        public bool DnsIsRestore { get; set; }
        public string SnapshotId { get; set; } = string.Empty;
        public string RequesterSid { get; set; } = string.Empty;
        public DateTime CreatedUtc { get; set; }
    }

    /// <summary>The broker's report, written back into the requesting user's own data store.</summary>
    public sealed class PowerBrokerResult
    {
        public int Version { get; set; } = PowerBrokerProtocol.CurrentVersion;
        public string RequestId { get; set; } = string.Empty;
        public PowerBrokerOutcome Outcome { get; set; } = PowerBrokerOutcome.Refused;
        public Guid ObservedActiveSchemeGuid { get; set; }
        public int? ObservedCoreParkingPercent { get; set; }
        public string BrokerSid { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public DateTime CompletedUtc { get; set; }
    }

    public static class PowerBrokerProtocol
    {
        public const int CurrentVersion = 1;
        public const string SetActiveSchemeOperation = "SetActivePowerScheme";
        public const string SetCoreParkingOperation = "SetCoreParkingMinCores";
        public const string CreateRestorePointOperation = "CreateSystemRestorePoint";
        public const string SetNetworkAdapterDnsOperation = "SetNetworkAdapterDns";
        public const string BrokerDirectoryName = "PowerBroker";
        public const int MaxRequestFileBytes = 64 * 1024;
        public const int MaxSnapshotFileBytes = 2 * 1024 * 1024;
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
