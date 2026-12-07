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

    public static bool CanManageWithBroker() =>
        IsElevated() || PowerBrokerClient.IsBrokerAvailable();

    public static Task SetEnabledAsync(string path, bool enabled)
    {
        if (IsElevated())
        {
            return ChangeAsync(path, (task, backupPath) =>
            {
                if ((bool)task.Enabled == enabled) return;
                if (File.Exists(backupPath))
                    throw new InvalidOperationException("Restore the existing task backup before making another change.");

                var backup = new TaskBackupRecord(path, (bool)task.Enabled, (string)task.Xml);
                AtomicFileStore.WriteJsonAtomic(backupPath, backup);
                try
                {
                    task.Enabled = enabled;
                    if ((bool)task.Enabled != enabled)
                        throw new InvalidOperationException("Task Scheduler did not confirm the selected state.");
                }
                catch
                {
                    try { if (File.Exists(backupPath)) File.Delete(backupPath); } catch { }
                    throw;
                }
            });
        }

        return SetEnabledViaBrokerAsync(path, enabled);
    }

    public static Task RestoreAsync(string path)
    {
        if (IsElevated())
        {
            return ChangeAsync(path, (task, backupPath) =>
            {
                var backup = JsonSerializer.Deserialize<TaskBackupRecord>(File.ReadAllText(backupPath))
                    ?? throw new InvalidDataException("The task backup is missing its original definition.");
                if (!string.Equals(backup.Path, path, StringComparison.OrdinalIgnoreCase) ||
                    !XNode.DeepEquals(WithoutEnabled(backup.Xml), WithoutEnabled((string)task.Xml)))
                    throw new InvalidOperationException("The task definition changed outside Veloce. Its current state was preserved.");

                if ((bool)task.Enabled != backup.Enabled) task.Enabled = backup.Enabled;
                if ((bool)task.Enabled != backup.Enabled)
                    throw new InvalidOperationException("Task Scheduler did not confirm the original state.");
                File.Delete(backupPath);
            });
        }

        return RestoreViaBrokerAsync(path);
    }

    private static async Task SetEnabledViaBrokerAsync(string path, bool enabled)
    {
        ValidateTaskPath(path);
        string backupPath = BackupPath(path);
        if (File.Exists(backupPath))
            throw new InvalidOperationException("Restore the existing task backup before making another change.");

        TaskBackupRecord? createdBackup = null;
        await ChangeAsync(path, (task, bp) =>
        {
            if ((bool)task.Enabled == enabled) return;
            createdBackup = new TaskBackupRecord(path, (bool)task.Enabled, (string)task.Xml);
            AtomicFileStore.WriteJsonAtomic(bp, createdBackup);
        }).ConfigureAwait(false);

        if (createdBackup == null) return;

        string intentPath = VeloceDataPaths.GetManagementBackupPath("task-intents.json");
        var intents = AtomicFileStore.ReadJsonOrDefault<List<TaskIntentRecord>>(intentPath) ?? new List<TaskIntentRecord>();
        intents.RemoveAll(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase));
        intents.Add(new TaskIntentRecord { Path = path, TargetEnabled = enabled, IsRestore = false, RequestedAtUtc = DateTime.UtcNow });
        AtomicFileStore.WriteJsonAtomic(intentPath, intents);

        try
        {
            var client = new PowerBrokerClient();
            var action = new PowerBrokerActionItem
            {
                ActionType = PowerBrokerActionType.SetScheduledTaskState,
                TaskPath = path,
                TargetEnabled = enabled,
                IsRestore = false
            };
            var result = await client.ExecuteBatchAsync(new[] { action }).ConfigureAwait(false);
            if (result.Outcome != PowerBrokerOutcome.Applied)
                throw new InvalidOperationException(result.ActionResults.FirstOrDefault()?.Message ?? result.Message);
        }
        catch
        {
            try { if (File.Exists(backupPath)) File.Delete(backupPath); } catch { }
            throw;
        }
        finally
        {
            try
            {
                var remaining = AtomicFileStore.ReadJsonOrDefault<List<TaskIntentRecord>>(intentPath) ?? new List<TaskIntentRecord>();
                remaining.RemoveAll(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase));
                AtomicFileStore.WriteJsonAtomic(intentPath, remaining);
            }
            catch { }
        }
    }

    private static async Task RestoreViaBrokerAsync(string path)
    {
        ValidateTaskPath(path);
        string backupPath = BackupPath(path);
        if (!File.Exists(backupPath))
            throw new InvalidOperationException("The scheduled task backup is missing.");

        var backup = JsonSerializer.Deserialize<TaskBackupRecord>(File.ReadAllText(backupPath))
            ?? throw new InvalidDataException("The task backup is missing its original definition.");

        var client = new PowerBrokerClient();
        var action = new PowerBrokerActionItem
        {
            ActionType = PowerBrokerActionType.SetScheduledTaskState,
            TaskPath = path,
            TargetEnabled = backup.Enabled,
            IsRestore = true
        };
        var result = await client.ExecuteBatchAsync(new[] { action }).ConfigureAwait(false);
        if (result.Outcome != PowerBrokerOutcome.Applied)
            throw new InvalidOperationException(result.ActionResults.FirstOrDefault()?.Message ?? result.Message);

        if (File.Exists(backupPath))
            File.Delete(backupPath);
    }

    private static XDocument WithoutEnabled(string xml)
    {
        var definition = XDocument.Parse(xml);
        var root = definition.Root!;
        root.Element(root.Name.Namespace + "Settings")?.Element(root.Name.Namespace + "Enabled")?.Remove();
        return definition;
    }

    private static void ValidateTaskPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) ||
            !path.StartsWith(@"\", StringComparison.Ordinal) ||
            path.Contains("..", StringComparison.Ordinal) ||
            path.Any(char.IsControl) ||
            path.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Protected or invalid scheduled task path.");
        int boundary = path.LastIndexOf('\\');
        if (boundary == path.Length - 1) throw new ArgumentException("Missing scheduled task name.", nameof(path));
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
                        string? resolvedPath = task.Path as string;
                        if (string.IsNullOrWhiteSpace(resolvedPath) ||
                            !resolvedPath.StartsWith(@"\", StringComparison.Ordinal) ||
                            resolvedPath.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase) ||
                            !string.Equals(resolvedPath, path, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("Resolved scheduled task path does not match the requested task.");
                        operation(task, BackupPath(resolvedPath));
                    }
                    finally { Release(task); }
                }
                finally { Release(folder); }
            }
            finally { Release(service); }
        }
    });

    internal static string BackupPath(string path) => Path.Combine(
        VeloceDataPaths.TaskBackupsDirectory,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant()))) + ".json");

    private static dynamic OpenScheduler()
    {
        Type serviceType = Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!;
        dynamic service = Activator.CreateInstance(serviceType)!;
        try
        {
            service.Connect();
            return service;
        }
        catch
        {
            Release(service);
            throw;
        }
    }

    public static Task<IReadOnlyList<ScheduledTaskInfo>> ReadAsync() =>
        Task.Run<IReadOnlyList<ScheduledTaskInfo>>(() =>
        {
            var tasks = new List<ScheduledTaskInfo>();
            dynamic service = OpenScheduler();
            try
            {
                ReadFolder(service.GetFolder("\\"), tasks);
                return tasks.OrderBy(task => task.Path, StringComparer.OrdinalIgnoreCase).ToArray();
            }
            finally { Release(service); }
        });

    private static void ReadFolder(dynamic folder, List<ScheduledTaskInfo> result)
    {
        try
        {
            dynamic tasks = folder.GetTasks(0);
            try
            {
                for (int index = 1; index <= (int)tasks.Count; index++)
                {
                    dynamic task = tasks.Item(index);
                    try
                    {
                        string? state = (int)task.State switch
                        {
                            1 => "Task_Disabled",
                            2 => "Task_Queued",
                            3 => "Task_Ready",
                            4 => "Task_Running",
                            _ => null
                        };
                        string path = task.Path;
                        var metadata = new ScheduledTaskInfo(path, (bool)task.Enabled, state, File.Exists(BackupPath(path)));
                        try
                        {
                            DateTime last = task.LastRunTime;
                            DateTime next = task.NextRunTime;
                            metadata = metadata with
                            {
                                LastRun = last.Year > 1900 ? last : null,
                                NextRun = next.Year > 1900 ? next : null,
                                LastResult = last.Year > 1900 ? (int)task.LastTaskResult : null
                            };
                        }
                        catch (COMException) { }
                        result.Add(metadata);
                    }
                    finally { Release(task); }
                }
            }
            finally { Release(tasks); }

            dynamic folders = folder.GetFolders(0);
            try
            {
                for (int index = 1; index <= (int)folders.Count; index++)
                    ReadFolder(folders.Item(index), result);
            }
            finally { Release(folders); }
        }
        finally { Release(folder); }
    }

    private static void Release(object value) => Marshal.ReleaseComObject(value);
}
