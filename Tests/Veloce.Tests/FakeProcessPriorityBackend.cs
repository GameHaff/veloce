using Veloce.Native;
using Veloce.Optimization.Optimizers;

namespace Veloce.Tests;

public sealed class FakeProcessPriorityBackend : IProcessPriorityBackend
{
    public sealed class ProcessTarget : IProcessPriorityTarget
    {
        public int Id => 42;
        public bool HasExited { get; set; }
        public DateTime? StartTime => new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        public string ExecutablePath => @"C:\Fixture\game.exe";
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }
    public ProcessTarget Target { get; } = new();
    public uint Priority { get; set; } = NativeMethods.HIGH_PRIORITY_CLASS;
    public int SetCalls { get; private set; }
    public bool ProcessExists { get; set; } = true;
    public IProcessPriorityTarget FindProcess(int processId) => ProcessExists && processId == Target.Id
        ? Target : throw new ArgumentException("Process not found");
    public IntPtr OpenProcess(uint access, bool inherit, int processId) => new(1);
    public uint GetPriorityClass(IntPtr handle) => Priority;
    public bool SetPriorityClass(IntPtr handle, uint priority) { SetCalls++; Priority = priority; return true; }
    public bool CloseHandle(IntPtr handle) => true;
}
