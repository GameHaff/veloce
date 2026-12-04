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
        public string BrokerSid { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public DateTime CompletedUtc { get; set; }
    }

    public static class PowerBrokerProtocol
    {
        public const int CurrentVersion = 1;
        public const string SetActiveSchemeOperation = "SetActivePowerScheme";
        public const string BrokerDirectoryName = "PowerBroker";
        public static readonly TimeSpan MaxRequestAge = TimeSpan.FromMinutes(5);
        public static readonly TimeSpan MaxClockSkew = TimeSpan.FromMinutes(1);

        public static string GetBrokerDirectory(string dataDirectory) =>
            Path.Combine(dataDirectory, BrokerDirectoryName);

        public static string GetRequestPath(string dataDirectory, string requestId) =>
            Path.Combine(GetBrokerDirectory(dataDirectory), requestId + ".request.json");

        public static string GetResultPath(string dataDirectory, string requestId) =>
            Path.Combine(GetBrokerDirectory(dataDirectory), requestId + ".result.json");

        public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, SerializerOptions);

        public static T? Deserialize<T>(string json) where T : class =>
            JsonSerializer.Deserialize<T>(json, SerializerOptions);

        private static readonly JsonSerializerOptions SerializerOptions = new()
        {
            Converters = { new JsonStringEnumConverter() }
        };

        /// <summary>Writes a small file atomically (temp file, flush to disk, move over), mirroring SnapshotEngine.</summary>
        public static void WriteFileAtomic(string path, string content)
        {
            string directory = Path.GetDirectoryName(path) ?? throw new InvalidOperationException("Missing directory.");
            Directory.CreateDirectory(directory);
            string tempPath = path + ".tmp";
            byte[] bytes = Encoding.UTF8.GetBytes(content);
            using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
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
    }
}
