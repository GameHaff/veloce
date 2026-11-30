using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Veloce.Native;

public sealed record DxgiAdapterInfo(string Name, ulong DedicatedVideoMemoryBytes, bool IsSoftware)
{
    public uint VendorId { get; init; }
    public static IReadOnlyList<DxgiAdapterInfo> Enumerate()
    {
        var id = typeof(IFactory1).GUID;
        Marshal.ThrowExceptionForHR(CreateDXGIFactory1(in id, out var factory));
        var adapters = new List<DxgiAdapterInfo>();
        try
        {
            for (uint index = 0; ; index++)
            {
                int result = factory.EnumAdapters1(index, out var adapter);
                if (result == unchecked((int)0x887A0002)) break; // DXGI_ERROR_NOT_FOUND
                Marshal.ThrowExceptionForHR(result);
                try
                {
                    Marshal.ThrowExceptionForHR(adapter.GetDesc1(out var description));
                    adapters.Add(new(description.Description.TrimEnd('\0'), description.DedicatedVideoMemory,
                        (description.Flags & 2) != 0) { VendorId = description.VendorId });
                }
                finally { Marshal.ReleaseComObject(adapter); }
            }
        }
        finally { Marshal.ReleaseComObject(factory); }
        return adapters;
    }

    [DllImport("dxgi.dll", ExactSpelling = true)]
    private static extern int CreateDXGIFactory1(in Guid riid, [MarshalAs(UnmanagedType.Interface)] out IFactory1 factory);

    // Slots preceding the used methods preserve the IDXGIObject and base interface ABI.
    [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFactory1
    {
        void SetPrivateData();
        void SetPrivateDataInterface();
        void GetPrivateData();
        void GetParent();
        void EnumAdapters();
        void MakeWindowAssociation();
        void GetWindowAssociation();
        void CreateSwapChain();
        void CreateSoftwareAdapter();
        [PreserveSig] int EnumAdapters1(uint index, [MarshalAs(UnmanagedType.Interface)] out IAdapter1 adapter);
    }

    [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAdapter1
    {
        void SetPrivateData();
        void SetPrivateDataInterface();
        void GetPrivateData();
        void GetParent();
        void EnumOutputs();
        void GetDesc();
        void CheckInterfaceSupport();
        [PreserveSig] int GetDesc1(out AdapterDescription description);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AdapterDescription
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
        public uint VendorId;
        public uint DeviceId;
        public uint SubsystemId;
        public uint Revision;
        public nuint DedicatedVideoMemory;
        public nuint DedicatedSystemMemory;
        public nuint SharedSystemMemory;
        public uint LowPart;
        public int HighPart;
        public uint Flags;
    }
}
