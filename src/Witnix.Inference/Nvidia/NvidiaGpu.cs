using System.Runtime.InteropServices;
using System.Text;

namespace Witnix.Inference.Nvidia;

/// NVIDIA GPUs, through NVML (nvml.dll, installed with the driver). Nothing here needs CUDA:
/// it only tells whether the CUDA runtime the app downloads would run here.
public static partial class NvidiaGpu
{
    /// whisper.cpp's CUDA build is built with CUDA 13: a driver for CUDA 13.0 or later, and a
    /// GPU of compute capability 7.5 (Turing) or later, which CUDA 13 still supports.
    public const int MinDriverCuda = 13000;
    public const int MinComputeMajor = 7, MinComputeMinor = 5;

    public sealed record Gpu(string Name, int ComputeMajor, int ComputeMinor);

    public sealed record Info(IReadOnlyList<Gpu> Gpus, int DriverCuda)
    {
        public static readonly Info None = new([], 0);

        /// The GPUs the CUDA runtime can use, best first (the CUDA device order).
        public IReadOnlyList<Gpu> Usable => DriverCuda >= MinDriverCuda
            ? Gpus.Where(g => g.ComputeMajor > MinComputeMajor || (g.ComputeMajor == MinComputeMajor && g.ComputeMinor >= MinComputeMinor)).ToList()
            : [];
    }

    static readonly Lazy<Info> Cached = new(Query);

    /// Queried once per process; no NVIDIA driver means no GPUs.
    public static Info Detect() => Cached.Value;

    public static bool Available => Detect().Usable.Count > 0;

    static Info Query()
    {
        if (!OperatingSystem.IsWindows() || !NativeLibrary.TryLoad("nvml.dll", typeof(NvidiaGpu).Assembly, DllImportSearchPath.System32, out var lib))
            return Info.None;
        try
        {
            if (Init() != 0) return Info.None;
            try
            {
                if (DriverVersion(out var cuda) != 0) cuda = 0;
                if (DeviceCount(out var count) != 0) return Info.None;
                var gpus = new List<Gpu>();
                var name = new byte[96];
                for (uint i = 0; i < count; i++)
                {
                    if (HandleByIndex(i, out var device) != 0) continue;
                    var n = DeviceName(device, name, (uint)name.Length) == 0 ? Encoding.UTF8.GetString(name, 0, Math.Max(0, Array.IndexOf(name, (byte)0))) : "NVIDIA GPU";
                    if (ComputeCapability(device, out var major, out var minor) != 0) (major, minor) = (0, 0);
                    gpus.Add(new Gpu(n, major, minor));
                }
                return new Info(gpus, cuda);
            }
            finally
            {
                Shutdown();
            }
        }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException)
        {
            return Info.None;
        }
        finally
        {
            NativeLibrary.Free(lib);
        }
    }

    // nvml.dll is resolved from System32 only, never from the app folder or the search path
    [LibraryImport("nvml.dll", EntryPoint = "nvmlInit_v2")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int Init();
    [LibraryImport("nvml.dll", EntryPoint = "nvmlShutdown")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int Shutdown();
    [LibraryImport("nvml.dll", EntryPoint = "nvmlSystemGetCudaDriverVersion_v2")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int DriverVersion(out int version);
    [LibraryImport("nvml.dll", EntryPoint = "nvmlDeviceGetCount_v2")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int DeviceCount(out uint count);
    [LibraryImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int HandleByIndex(uint index, out IntPtr device);
    [LibraryImport("nvml.dll", EntryPoint = "nvmlDeviceGetName")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int DeviceName(IntPtr device, byte[] name, uint length);
    [LibraryImport("nvml.dll", EntryPoint = "nvmlDeviceGetCudaComputeCapability")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int ComputeCapability(IntPtr device, out int major, out int minor);
}
