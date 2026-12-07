using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using Veloce.Core.PowerBroker;

namespace Veloce.Core.Storage
{
    /// <summary>
    /// Provides crash-safe atomic persistence using WriteThrough, disk flush,
    /// reparse-point rejection, and atomic temporary-file replacement.
    /// </summary>
    public static class AtomicFileStore
    {
        private static readonly JsonSerializerOptions DefaultJsonOptions = new()
        {
            WriteIndented = true
        };

        public static void WriteTextAtomic(string path, string content)
        {
            PowerBrokerProtocol.WriteFileAtomic(path, content);
        }

        public static void WriteJsonAtomic<T>(string path, T value, JsonSerializerOptions? options = null)
        {
            string json = JsonSerializer.Serialize(value, options ?? DefaultJsonOptions);
            WriteTextAtomic(path, json);
        }

        public static T? ReadJsonOrDefault<T>(string path, JsonSerializerOptions? options = null) where T : class
        {
            if (!PowerBrokerProtocol.IsSafeLocalFilePath(path)) return null;
            if (!File.Exists(path) || PowerBrokerProtocol.HasReparsePointInPath(path)) return null;
            string json = File.ReadAllText(path, Encoding.UTF8);
            return JsonSerializer.Deserialize<T>(json, options ?? DefaultJsonOptions);
        }

        public static void AppendLineSafe(string path, string line)
        {
            if (!PowerBrokerProtocol.IsSafeLocalFilePath(path))
                throw new InvalidOperationException("Refusing to write to a non-local path.");
            string directory = Path.GetDirectoryName(path) ?? throw new InvalidOperationException("Missing directory.");
            if (PowerBrokerProtocol.HasReparsePointInPath(directory))
                throw new InvalidOperationException("Refusing to traverse a reparse point.");
            Directory.CreateDirectory(directory);
            if (PowerBrokerProtocol.HasReparsePointInPath(directory) || PowerBrokerProtocol.HasReparsePointInPath(path))
                throw new InvalidOperationException("Refusing to write to a reparse point.");

            byte[] bytes = Encoding.UTF8.GetBytes(line + Environment.NewLine);
            using var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough);
            fs.Write(bytes, 0, bytes.Length);
            fs.Flush(true);
        }

        public static string BackupCorruptFile(string path)
        {
            string dir = Path.GetDirectoryName(path)!;
            string name = Path.GetFileName(path);
            string backupPath = Path.Combine(dir, $"{name}.corrupt-{DateTime.UtcNow:yyyyMMddHHmmssfff}");
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(path, backupPath, overwrite: true);
                    return backupPath;
                }
                catch (Exception ex) when (attempt < 4 && ex is IOException or UnauthorizedAccessException)
                {
                    Thread.Sleep(20 << attempt);
                }
            }
        }
    }
}
