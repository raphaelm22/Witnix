using System.Runtime.InteropServices;
using static Witnix.Inference.OpenVino.OpenVinoRuntime;

namespace Witnix.Inference.OpenVino;

/// The devices OpenVINO can run on here ("CPU", "GPU.0", "NPU"...). Its GPU plugin also lists
/// other vendors' GPUs through OpenCL (an NVIDIA dGPU shows up as "GPU.1"), which this app does
/// not run OpenVINO on: "GPU" in this app means an Intel GPU.
public static unsafe partial class OvDevices
{
    public const string IntelVendor = "vendor=0x8086";

    public static List<string> Available()
    {
        EnsureLoaded();
        Check(CoreCreate(out var core), "core_create");
        try
        {
            Check(GetAvailableDevices(core, out var devices), "get_available_devices");
            try
            {
                var names = new List<string>();
                for (nuint i = 0; i < devices.Size; i++) names.Add(Marshal.PtrToStringUTF8(devices.Devices[i]) ?? "");
                return names;
            }
            finally
            {
                AvailableDevicesFree(ref devices);
            }
        }
        finally
        {
            CoreFree(core);
        }
    }

    public sealed record GpuInfo(string Id, string Name);

    static readonly Lazy<List<GpuInfo>> Intel = new(QueryIntelGpus);

    /// The Intel GPUs, in OpenVINO's order ("GPU.0" first); queried once per process.
    public static IReadOnlyList<GpuInfo> IntelGpus() => Intel.Value;

    /// The OpenVINO device to compile for: "GPU" becomes the first Intel GPU, so that OpenVINO
    /// never picks another vendor's GPU; without one, the GPU fails like any other GPU error
    /// and the caller goes on on the CPU.
    public static string Target(string device)
    {
        if (device != "GPU") return device;
        return IntelGpus().FirstOrDefault()?.Id ?? throw new OpenVinoException("no Intel GPU", -1);
    }

    static List<GpuInfo> QueryIntelGpus()
    {
        var gpus = new List<GpuInfo>();
        EnsureLoaded();
        Check(CoreCreate(out var core), "core_create");
        try
        {
            foreach (var id in Available().Where(d => d.StartsWith("GPU", StringComparison.Ordinal)))
            {
                // "GPU: vendor=0x8086 arch=v12.70.4"
                if (Property(core, id, "DEVICE_ARCHITECTURE") is not { } arch || !arch.Contains(IntelVendor, StringComparison.OrdinalIgnoreCase)) continue;
                gpus.Add(new GpuInfo(id, Property(core, id, "FULL_DEVICE_NAME") ?? id));
            }
        }
        finally
        {
            CoreFree(core);
        }
        return gpus;
    }

    static string? Property(IntPtr core, string device, string key)
    {
        if (GetProperty(core, device, key, out var value) != 0) return null;
        try
        {
            return Marshal.PtrToStringUTF8(value);
        }
        finally
        {
            Free(value);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct AvailableDevices
    {
        public IntPtr* Devices;
        public nuint Size;
    }

    [LibraryImport(CLib, EntryPoint = "ov_core_create")]
    private static partial int CoreCreate(out IntPtr core);
    [LibraryImport(CLib, EntryPoint = "ov_core_free")]
    private static partial void CoreFree(IntPtr core);
    [LibraryImport(CLib, EntryPoint = "ov_core_get_available_devices")]
    private static partial int GetAvailableDevices(IntPtr core, out AvailableDevices devices);
    [LibraryImport(CLib, EntryPoint = "ov_available_devices_free")]
    private static partial void AvailableDevicesFree(ref AvailableDevices devices);
    [LibraryImport(CLib, EntryPoint = "ov_core_get_property", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int GetProperty(IntPtr core, string device, string key, out IntPtr value);
    [LibraryImport(CLib, EntryPoint = "ov_free")]
    private static partial void Free(IntPtr value);
}
