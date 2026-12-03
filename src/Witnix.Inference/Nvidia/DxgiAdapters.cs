using System.Runtime.InteropServices;

namespace Witnix.Inference.Nvidia;

/// The display adapters in DXGI's order, which is the device id DirectML takes. On a laptop
/// with two GPUs the Intel iGPU is usually adapter 0, so the NVIDIA one has to be looked up.
public static unsafe partial class DxgiAdapters
{
    public const uint NvidiaVendor = 0x10DE;
    const uint SoftwareAdapter = 2; // DXGI_ADAPTER_FLAG_SOFTWARE

    public sealed record Adapter(int Index, uint VendorId, string Name);

    public static IReadOnlyList<Adapter> List()
    {
        var adapters = new List<Adapter>();
        if (!OperatingSystem.IsWindows()) return adapters;
        var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); // IDXGIFactory1
        if (CreateDXGIFactory1(&iid, out var factory) < 0) return adapters;
        try
        {
            var vtbl = *(void***)factory;
            var enumAdapters1 = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)vtbl[12];
            for (uint i = 0; ; i++)
            {
                IntPtr adapter;
                if (enumAdapters1(factory, i, &adapter) < 0) break; // DXGI_ERROR_NOT_FOUND ends the list
                try
                {
                    var getDesc1 = (delegate* unmanaged[Stdcall]<IntPtr, AdapterDesc1*, int>)(*(void***)adapter)[10];
                    AdapterDesc1 d;
                    if (getDesc1(adapter, &d) < 0 || (d.Flags & SoftwareAdapter) != 0) continue;
                    adapters.Add(new Adapter((int)i, d.VendorId, new string(d.Description).TrimEnd('\0')));
                }
                finally
                {
                    Marshal.Release(adapter);
                }
            }
        }
        finally
        {
            Marshal.Release(factory);
        }
        return adapters;
    }

    /// The DXGI index of the first NVIDIA adapter, or null.
    public static int? Nvidia() => List().FirstOrDefault(a => a.VendorId == NvidiaVendor)?.Index;

    [StructLayout(LayoutKind.Sequential)]
    struct AdapterDesc1
    {
        public fixed char Description[128];
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public long AdapterLuid;
        public uint Flags;
    }

    [LibraryImport("dxgi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CreateDXGIFactory1(Guid* riid, out IntPtr factory);
}
