using System;
using System.Diagnostics;
using Veloce.Native;

namespace Veloce.Optimization.Optimizers
{
    public interface IProcessPriorityTarget : IDisposable
    {
        int Id { get; }
        bool HasExited { get; }
        DateTime? StartTime { get; }
        string? ExecutablePath { get; }
    }

    public interface IProcessPriorityBackend
    {
        IProcessPriorityTarget FindProcess(int processId);
        IntPtr OpenProcess(uint access, bool inherit, int processId);
        uint GetPriorityClass(IntPtr handle);
        bool SetPriorityClass(IntPtr handle, uint priority);
        bool CloseHandle(IntPtr handle);
    }

    internal sealed class WindowsProcessPriorityBackend : IProcessPriorityBackend
    {
        public IProcessPriorityTarget FindProcess(int processId) => new Target(Process.GetProcessById(processId));
        public IntPtr OpenProcess(uint access, bool inherit, int processId) => NativeMethods.OpenProcess(access, inherit, processId);
        public uint GetPriorityClass(IntPtr handle) => NativeMethods.GetPriorityClass(handle);
        public bool SetPriorityClass(IntPtr handle, uint priority) => NativeMethods.SetPriorityClass(handle, priority);
        public bool CloseHandle(IntPtr handle) => NativeMethods.CloseHandle(handle);

        private sealed class Target : IProcessPriorityTarget
        {
            private readonly Process _process;
            public Target(Process process) => _process = process;
            public int Id => _process.Id;
            public bool HasExited => _process.HasExited;
            public DateTime? StartTime
            {
                get { try { return _process.StartTime; } catch { return null; } }
            }
            public string? ExecutablePath => _process.MainModule?.FileName;
            public void Dispose() => _process.Dispose();
        }
    }
}
