using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Witnix.Worker;

/// The Worker's standing with the OS. It runs beside a meeting app and the Host's capture,
/// which must not stutter, and holds the models (gigabytes): so it gets the CPU after everyone
/// else and, when RAM is short, its pages are the first to be paged out, not theirs.
static partial class ProcessPriority
{
    public static void Lower()
    {
        using (var self = Process.GetCurrentProcess()) self.PriorityClass = ProcessPriorityClass.BelowNormal;
        if (!OperatingSystem.IsWindows()) return;
        // memory priority (Task Manager > Details > right-click): Normal is 5; Low (2) is what the
        // Windows search indexer and other background work run at
        var info = new MEMORY_PRIORITY_INFORMATION { MemoryPriority = MEMORY_PRIORITY_LOW };
        SetProcessInformation(GetCurrentProcess(), ProcessMemoryPriority, ref info, (uint)Marshal.SizeOf<MEMORY_PRIORITY_INFORMATION>());
    }

    const int ProcessMemoryPriority = 0;
    const uint MEMORY_PRIORITY_LOW = 2;

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORY_PRIORITY_INFORMATION
    {
        public uint MemoryPriority;
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessInformation(nint hProcess, int ProcessInformationClass, ref MEMORY_PRIORITY_INFORMATION ProcessInformation, uint ProcessInformationSize);
}
