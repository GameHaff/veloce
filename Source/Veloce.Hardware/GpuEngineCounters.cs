using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Veloce.Hardware;

internal sealed class GpuEngineCounters : IDisposable
{
    private const uint MoreData = 0x800007D2, FormatDouble = 0x200;
    private static readonly int ItemSize = Marshal.SizeOf<CounterItem>();
    private readonly QueryHandle _query;
    private readonly IntPtr _counter;
    private IntPtr _buffer;
    private uint _capacity;
    private bool _disposed;

    private GpuEngineCounters(QueryHandle query, IntPtr counter) => (_query, _counter) = (query, counter);

    public static GpuEngineCounters? Open()
    {
        if (PdhOpenQuery(null, UIntPtr.Zero, out var query) == 0 &&
            PdhAddEnglishCounter(query, @"\GPU Engine(*)\Utilization Percentage", UIntPtr.Zero, out var counter) == 0)
            return new GpuEngineCounters(query, counter);
        query.Dispose();
        return null;
    }

    public List<(string Instance, double Usage)> Read()
    {
        lock (_query)
        {
            if (_disposed || PdhCollectQueryData(_query) != 0) return [];
            uint bytes = _capacity;
            uint count = 0;
            uint status = PdhGetFormattedCounterArray(_counter, FormatDouble, ref bytes, out count, _buffer);
            for (int attempt = 0; attempt < 3 && status == MoreData && bytes > _capacity; attempt++)
            {
                int allocSize = checked((int)bytes);
                _buffer = _buffer == IntPtr.Zero ? Marshal.AllocHGlobal(allocSize) : Marshal.ReAllocHGlobal(_buffer, allocSize);
                _capacity = bytes;
                status = PdhGetFormattedCounterArray(_counter, FormatDouble, ref bytes, out count, _buffer);
            }
            if (status != 0 || count == 0 || count > _capacity / ItemSize) return [];

            var samples = new List<(string Instance, double Usage)>((int)count);
            for (int i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<CounterItem>(_buffer + i * ItemSize);
                if (item.Value.Status <= 1 && Marshal.PtrToStringUni(item.Name) is { } name) samples.Add((name, item.Value.Data));
            }
            return samples;
        }
    }

    ~GpuEngineCounters() => Dispose(disposing: false);

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    private void Dispose(bool disposing)
    {
        lock (_query)
        {
            if (_disposed) return;
            _disposed = true;
            if (_buffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_buffer);
                _buffer = IntPtr.Zero;
            }
            _capacity = 0;
            if (disposing) _query.Dispose();
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct CounterItem { public IntPtr Name; public CounterValue Value; }
    [StructLayout(LayoutKind.Sequential)] private struct CounterValue { public uint Status; public double Data; }
    private sealed class QueryHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true) { protected override bool ReleaseHandle() => PdhCloseQuery(handle) == 0; }

    [DllImport("pdh.dll", EntryPoint = "PdhOpenQueryW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhOpenQuery(string? source, UIntPtr userData, out QueryHandle query);
    [DllImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhAddEnglishCounter(QueryHandle query, string path, UIntPtr userData, out IntPtr counter);
    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhCollectQueryData(QueryHandle query);
    [DllImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW", ExactSpelling = true)]
    private static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr buffer);
    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhCloseQuery(IntPtr query);
}
