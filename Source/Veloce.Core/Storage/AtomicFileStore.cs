using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using Veloce.Core.PowerBroker;

namespace Veloce.Core.Storage;

/// <summary>Crash-safe atomic persistence using WriteThrough, flush, reparse-point rejection, and atomic replacement.</summary>
public static class AtomicFileStore
{
    private static readonly JsonSerializerOptions DefaultJsonOptions = new() { WriteIndented = true };

    public static void WriteTextAtomic(string path, string content) => PowerBrokerProtocol.WriteFileAtomic(path, content);
    public static void WriteJsonAtomic<T>(string path, T value, JsonSerializerOptions? options = null) =>
        WriteTextAtomic(path, JsonSerializer.Serialize(value, options ?? DefaultJsonOptions));

    public static T? ReadJsonOrDefault<T>(string path, JsonSerializerOptions? options = null) where T : class =>
        PowerBrokerProtocol.IsSafeLocalFilePath(path) && File.Exists(path) && !PowerBrokerProtocol.HasReparsePointInPath(path)
            ? JsonSerializer.Deserialize<T>(File.ReadAllText(path, Encoding.UTF8), options ?? DefaultJsonOptions) : null;

    public static void AppendLineSafe(string path, string line)
    {
        if (!PowerBrokerProtocol.IsSafeLocalFilePath(path)) throw new InvalidOperationException("Refusing to write to a non-local path.");
        string dir = Path.GetDirectoryName(path) ?? throw new InvalidOperationException("Missing directory.");
        if (PowerBrokerProtocol.HasReparsePointInPath(dir)) throw new InvalidOperationException("Refusing to traverse a reparse point.");
        Directory.CreateDirectory(dir);
        if (PowerBrokerProtocol.HasReparsePointInPath(dir) || PowerBrokerProtocol.HasReparsePointInPath(path))
            throw new InvalidOperationException("Refusing to write to a reparse point.");

        byte[] bytes = Encoding.UTF8.GetBytes(line + Environment.NewLine);
        using var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough);
        fs.Write(bytes, 0, bytes.Length);
        fs.Flush(true);
    }

    public static string BackupCorruptFile(string path)
    {
        string backupPath = Path.Combine(Path.GetDirectoryName(path)!, $"{Path.GetFileName(path)}.corrupt-{DateTime.UtcNow:yyyyMMddHHmmssfff}");
        for (int attempt = 0; ; attempt++)
        {
            try { File.Move(path, backupPath, overwrite: true); return backupPath; }
            catch (Exception ex) when (attempt < 4 && ex is IOException or UnauthorizedAccessException) { Thread.Sleep(20 << attempt); }
        }
    }
}
