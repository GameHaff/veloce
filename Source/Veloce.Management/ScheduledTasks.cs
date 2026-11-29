using System.Runtime.InteropServices;

namespace Veloce.Management;

public sealed record ScheduledTaskInfo(string Path, bool Enabled, string? StateKey);

public static class ScheduledTasks
{
    public static Task<IReadOnlyList<ScheduledTaskInfo>> ReadAsync() =>
        Task.Run<IReadOnlyList<ScheduledTaskInfo>>(() =>
        {
            var tasks = new List<ScheduledTaskInfo>();
            Type serviceType = Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!;
            dynamic service = Activator.CreateInstance(serviceType)!;
            try
            {
                service.Connect();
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
                        result.Add(new((string)task.Path, (bool)task.Enabled, state));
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
