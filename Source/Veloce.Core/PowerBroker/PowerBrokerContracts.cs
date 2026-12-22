using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using Microsoft.Win32;

namespace Veloce.Core.PowerBroker;

public enum PowerBrokerOutcome { Applied = 0, Refused = 1, Failed = 2 }

public enum PowerBrokerActionType
{
    SetPowerScheme = 0, SetWhitelistedRegistryValue = 1, SetServiceStateAndStartType = 2,
    SetScheduledTaskState = 3, ToggleHklmStartup = 4, CreateSystemRestorePoint = 5, SetNetworkAdapterDns = 6
}

public sealed class PowerBrokerActionItem
{
    public PowerBrokerActionType ActionType { get; set; }
    public string SnapshotId { get; set; } = string.Empty;
    public string OptimizerId { get; set; } = string.Empty;
    public Guid TargetSchemeGuid { get; set; }
    public Guid ExpectedActiveSchemeGuid { get; set; }
    public int? CoreParkingMinCoresPercent { get; set; }
    public int? ExpectedCoreParkingPercent { get; set; }
    public string SubKeyPath { get; set; } = string.Empty;
    public string ValueName { get; set; } = string.Empty;
    public RegistryValueKind ValueKind { get; set; } = RegistryValueKind.DWord;
    public string ValueData { get; set; } = string.Empty;
    public bool DeleteValue { get; set; }
    public string ExpectedCurrentValue { get; set; } = string.Empty;
    public string ServiceName { get; set; } = string.Empty;
    public string TargetStartType { get; set; } = string.Empty;
    public string TargetStatus { get; set; } = string.Empty;
    public string ExpectedCurrentStartType { get; set; } = string.Empty;
    public string ExpectedCurrentStatus { get; set; } = string.Empty;
    public string TaskPath { get; set; } = string.Empty;
    public bool TargetEnabled { get; set; }
    public string EntryName { get; set; } = string.Empty;
    public bool Use32BitView { get; set; }
    public string RestorePointDescription { get; set; } = string.Empty;
    public string AdapterName { get; set; } = string.Empty;
    public string InterfaceGuid { get; set; } = string.Empty;
    public string DnsPresetId { get; set; } = string.Empty;
    public bool UseDhcp { get; set; }
    public List<string> Ipv4Servers { get; set; } = [];
    public List<string> Ipv6Servers { get; set; } = [];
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
    public List<PowerBrokerActionItem> Actions { get; set; } = [];
}

public sealed class PowerBrokerResult
{
    public int Version { get; set; } = PowerBrokerProtocol.CurrentVersion;
    public string RequestId { get; set; } = string.Empty;
    public PowerBrokerOutcome Outcome { get; set; } = PowerBrokerOutcome.Refused;
    public Guid ObservedActiveSchemeGuid { get; set; }
    public string BrokerSid { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public DateTime CompletedUtc { get; set; }
    public List<PowerBrokerActionResult> ActionResults { get; set; } = [];
}

public static class PowerBrokerProtocol
{
    public const int CurrentVersion = 1, BatchVersion = 2, MaxRequestFileBytes = 64 * 1024, MaxSnapshotFileBytes = 2 * 1024 * 1024, MaxBatchActions = 32;
    public const string SetActiveSchemeOperation = "SetActivePowerScheme", ExecuteBatchOperation = "ExecuteBatch", BrokerDirectoryName = "PowerBroker";
    public static readonly TimeSpan MaxRequestAge = TimeSpan.FromMinutes(5), MaxClockSkew = TimeSpan.FromMinutes(1);
    private static readonly JsonSerializerOptions SerializerOptions = new() { Converters = { new JsonStringEnumConverter() } };

    public static string GetBrokerDirectory(string dataDirectory) => Path.Combine(dataDirectory, BrokerDirectoryName);
    public static string GetRequestPath(string dataDirectory, string requestId) => Path.Combine(GetBrokerDirectory(dataDirectory), requestId + ".request.json");
    public static string GetResultPath(string dataDirectory, string requestId) => Path.Combine(GetBrokerDirectory(dataDirectory), requestId + ".result.json");
    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, SerializerOptions);
    public static T? Deserialize<T>(string json) where T : class => JsonSerializer.Deserialize<T>(json, SerializerOptions);

    public static bool IsSafeLocalFilePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.IndexOf('\0') >= 0) return false;
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal) ||
            path.StartsWith(@"\/", StringComparison.Ordinal) || path.StartsWith(@"/\", StringComparison.Ordinal) ||
            path.StartsWith(@"\?\", StringComparison.Ordinal) || path.StartsWith(@"\??\", StringComparison.Ordinal))
            return false;
        try
        {
            if (!Path.IsPathFullyQualified(path)) return false;
            string full = Path.GetFullPath(path);
            return full.Length >= 3 && char.IsAsciiLetter(full[0]) && full[1] == ':' && full[2] == '\\';
        }
        catch { return false; }
    }

    public static bool HasReparsePointInPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;
        string full = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root)) return true;
        string current = root;
        if (Directory.Exists(current) && File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint)) return true;
        foreach (string seg in full[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, seg);
            if ((Directory.Exists(current) || File.Exists(current)) && File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint)) return true;
        }
        return false;
    }

    public static void WriteFileAtomic(string path, string content)
    {
        if (!IsSafeLocalFilePath(path)) throw new InvalidOperationException("Refusing to write to a non-local path.");
        string dir = Path.GetDirectoryName(path) ?? throw new InvalidOperationException("Missing directory.");
        if (HasReparsePointInPath(dir)) throw new InvalidOperationException("Refusing to traverse a reparse point.");
        Directory.CreateDirectory(dir);
        if (HasReparsePointInPath(dir) || HasReparsePointInPath(path)) throw new InvalidOperationException("Refusing to write to a reparse point.");
        string temp = $"{path}.{Guid.NewGuid():N}.tmp";
        byte[] bytes = Encoding.UTF8.GetBytes(content);
        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough)) { fs.Write(bytes, 0, bytes.Length); fs.Flush(true); }
            for (int attempt = 0; ; attempt++)
            {
                if (HasReparsePointInPath(dir) || HasReparsePointInPath(path)) throw new InvalidOperationException("Refusing to write to a reparse point.");
                try { File.Move(temp, path, overwrite: true); return; }
                catch (Exception ex) when (attempt < 4 && ex is IOException or UnauthorizedAccessException) { Thread.Sleep(20 << attempt); }
            }
        }
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch { } }
    }
}
