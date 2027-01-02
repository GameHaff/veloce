using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Xml.Linq;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;
using Veloce.Core.Storage;

namespace Veloce.Management;

public sealed record ScheduledTaskInfo(string Path, bool Enabled, string? StateKey, bool HasBackup)
{
    public bool IsProtected => Path.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase);
    public bool RequiresElevation => true;
    public DateTime? LastRun { get; init; }
    public DateTime? NextRun { get; init; }
    public int? LastResult { get; init; }
}

public static class ScheduledTasks
{
    private static readonly object MutationLock = new();

    public static bool IsElevated()
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static bool CanManageWithBroker() => IsElevated() || PowerBrokerClient.IsBrokerAvailable();

    public static Task SetEnabledAsync(string path, bool enabled) => IsElevated()
        ? ChangeAsync(path, (task, backupPath) =>
        {
            if ((bool)task.Enabled == enabled) return;
            if (File.Exists(backupPath)) throw new InvalidOperationException("Restore the existing task backup before making another change.");
            AtomicFileStore.WriteJsonAtomic(backupPath, new TaskBackupRecord(path, (bool)task.Enabled, (string)task.Xml));
            try
            {
                task.Enabled = enabled;
                if ((bool)task.Enabled != enabled) throw new InvalidOperationException("Task Scheduler did not confirm the selected state.");
            }
            catch { try { if (File.Exists(backupPath)) File.Delete(backupPath); } catch { } throw; }
        })
        : SetEnabledViaBrokerAsync(path, enabled);

    public static Task RestoreAsync(string path) => IsElevated()
        ? ChangeAsync(path, (task, backupPath) =>
        {
            var backup = ReadBackup(backupPath);
            if (!string.Equals(backup.Path, path, StringComparison.OrdinalIgnoreCase) || !XNode.DeepEquals(WithoutEnabled(backup.Xml), WithoutEnabled((string)task.Xml)))
                throw new InvalidOperationException("The task definition changed outside Veloce. Its current state was preserved.");
            if ((bool)task.Enabled != backup.Enabled) task.Enabled = backup.Enabled;
            if ((bool)task.Enabled != backup.Enabled) throw new InvalidOperationException("Task Scheduler did not confirm the original state.");
            File.Delete(backupPath);
        })
        : RestoreViaBrokerAsync(path);

    private static TaskBackupRecord ReadBackup(string backupPath) =>
        AtomicFileStore.ReadJsonOrDefault<TaskBackupRecord>(backupPath)
        ?? throw new InvalidDataException("The task backup is missing its original definition.");

    private static async Task SetEnabledViaBrokerAsync(string path, bool enabled)
    {
        ValidateTaskPath(path);
        string backupPath = BackupPath(path);
        TaskBackupRecord? createdBackup = null;
        await ChangeAsync(path, (task, bp) =>
        {
            if ((bool)task.Enabled == enabled) return;
            if (File.Exists(bp)) throw new InvalidOperationException("Restore the existing task backup before making another change.");
            createdBackup = new TaskBackupRecord(path, (bool)task.Enabled, (string)task.Xml);
            AtomicFileStore.WriteJsonAtomic(bp, createdBackup);
        }).ConfigureAwait(false);
        if (createdBackup == null) return;

        string intentPath = VeloceDataPaths.GetManagementBackupPath("task-intents.json");
        static List<TaskIntentRecord> ReadIntents(string p) { try { return AtomicFileStore.ReadJsonOrDefault<List<TaskIntentRecord>>(p) ?? []; } catch { return []; } }
        try
        {
            lock (MutationLock)
            {
                var intents = ReadIntents(intentPath);
                intents.RemoveAll(i => i.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
                intents.Add(new TaskIntentRecord { Path = path, TargetEnabled = enabled, IsRestore = false, RequestedAtUtc = DateTime.UtcNow });
                AtomicFileStore.WriteJsonAtomic(intentPath, intents);
            }
            await ManagementSupport.ExecuteSingleBrokerAsync(new PowerBrokerActionItem
            {
                ActionType = PowerBrokerActionType.SetScheduledTaskState, TaskPath = path, TargetEnabled = enabled, IsRestore = false
            }).ConfigureAwait(false);
        }
        catch
        {
            try
            {
                bool unchanged = true;
                await ChangeAsync(path, (task, _) => unchanged = (bool)task.Enabled == createdBackup.Enabled).ConfigureAwait(false);
                if (unchanged && File.Exists(backupPath)) File.Delete(backupPath);
            }
            catch { }
            throw;
        }
        finally
        {
            try
            {
                lock (MutationLock)
                {
                    var remaining = ReadIntents(intentPath);
                    remaining.RemoveAll(i => i.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
                    AtomicFileStore.WriteJsonAtomic(intentPath, remaining);
                }
            }
            catch { }
        }
    }

    private static async Task RestoreViaBrokerAsync(string path)
    {
        ValidateTaskPath(path);
        string backupPath = BackupPath(path);
        if (!File.Exists(backupPath)) throw new InvalidOperationException("The scheduled task backup is missing.");
        var backup = ReadBackup(backupPath);
        await ManagementSupport.ExecuteSingleBrokerAsync(new PowerBrokerActionItem
        {
            ActionType = PowerBrokerActionType.SetScheduledTaskState, TaskPath = path, TargetEnabled = backup.Enabled, IsRestore = true
        }).ConfigureAwait(false);
        if (File.Exists(backupPath)) File.Delete(backupPath);
    }

    private static XDocument WithoutEnabled(string xml)
    {
        var def = XDocument.Parse(xml);
        var root = def.Root!;
        var settings = root.Element(root.Name.Namespace + "Settings");
        if (settings != null)
        {
            settings.Element(root.Name.Namespace + "Enabled")?.Remove();
            if (!settings.HasElements && !settings.HasAttributes) settings.Remove();
        }
        return def;
    }

    private static void ValidateTaskPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !path.StartsWith(@"\", StringComparison.Ordinal) ||
            path.Contains("..", StringComparison.Ordinal) || path.Any(char.IsControl) || path.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Protected or invalid scheduled task path.");
        if (path.LastIndexOf('\\') == path.Length - 1) throw new ArgumentException("Missing scheduled task name.", nameof(path));
    }

    private static Task ChangeAsync(string path, Action<dynamic, string> operation) => Task.Run(() =>
    {
        ValidateTaskPath(path);
        int boundary = path.LastIndexOf('\\');
        lock (MutationLock)
        {
            dynamic service = OpenScheduler();
            try
            {
                dynamic folder = service.GetFolder(boundary == 0 ? @"\" : path[..boundary]);
                try
                {
                    dynamic task = folder.GetTask(path[(boundary + 1)..]);
                    try
                    {
                        string? resolved = task.Path as string;
                        if (string.IsNullOrWhiteSpace(resolved) || !resolved.StartsWith(@"\", StringComparison.Ordinal) ||
                            resolved.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase) || !string.Equals(resolved, path, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("Resolved scheduled task path does not match the requested task.");
                        operation(task, BackupPath(resolved));
                    }
                    finally { Marshal.ReleaseComObject(task); }
                }
                finally { Marshal.ReleaseComObject(folder); }
            }
            finally { Marshal.ReleaseComObject(service); }
        }
    });

    internal static string BackupPath(string path) => Path.Combine(
        VeloceDataPaths.TaskBackupsDirectory,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant()))) + ".json");

    private static dynamic OpenScheduler()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!)!;
        try { service.Connect(); return service; }
        catch { Marshal.ReleaseComObject(service); throw; }
    }

    public static Task<IReadOnlyList<ScheduledTaskInfo>> ReadAsync() => Task.Run<IReadOnlyList<ScheduledTaskInfo>>(() =>
    {
        var tasks = new List<ScheduledTaskInfo>();
        dynamic service = OpenScheduler();
        try { ReadFolder(service.GetFolder("\\"), tasks); return tasks.OrderBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToArray(); }
        finally { Marshal.ReleaseComObject(service); }
    });

    private static void ReadFolder(dynamic folder, List<ScheduledTaskInfo> result)
    {
        try
        {
            try
            {
                dynamic tasks = folder.GetTasks(0);
                try
                {
                    int count = (int)tasks.Count;
                    for (int i = 1; i <= count; i++)
                    {
                        try
                        {
                            dynamic task = tasks.Item(i);
                            try
                            {
                                string? state = (int)task.State switch { 1 => "Task_Disabled", 2 => "Task_Queued", 3 => "Task_Ready", 4 => "Task_Running", _ => null };
                                string path = task.Path;
                                var metadata = new ScheduledTaskInfo(path, (bool)task.Enabled, state, File.Exists(BackupPath(path)));
                                try
                                {
                                    DateTime last = task.LastRunTime, next = task.NextRunTime;
                                    metadata = metadata with { LastRun = last.Year > 1900 ? last : null, NextRun = next.Year > 1900 ? next : null, LastResult = last.Year > 1900 ? (int)task.LastTaskResult : null };
                                }
                                catch (COMException) { }
                                result.Add(metadata);
                            }
                            finally { Marshal.ReleaseComObject(task); }
                        }
                        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException) { }
                    }
                }
                finally { Marshal.ReleaseComObject(tasks); }
            }
            catch (Exception ex) when (ex is COMException or UnauthorizedAccessException) { }

            try
            {
                dynamic folders = folder.GetFolders(0);
                try
                {
                    int folderCount = (int)folders.Count;
                    for (int i = 1; i <= folderCount; i++)
                    {
                        try { ReadFolder(folders.Item(i), result); }
                        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException) { }
                    }
                }
                finally { Marshal.ReleaseComObject(folders); }
            }
            catch (Exception ex) when (ex is COMException or UnauthorizedAccessException) { }
        }
        finally { Marshal.ReleaseComObject(folder); }
    }
}
