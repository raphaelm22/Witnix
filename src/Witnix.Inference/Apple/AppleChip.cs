using System.Runtime.InteropServices;
using System.Text;

namespace Witnix.Inference.Apple;

public static unsafe partial class AppleChip
{
    /// "Apple M3 Pro", for the status page.
    public static string Name()
    {
        var buffer = stackalloc byte[128];
        nint size = 128;
        return SysctlByName("machdep.cpu.brand_string", buffer, ref size, 0, 0) == 0 && size > 1
            ? Encoding.UTF8.GetString(buffer, (int)size - 1) : "Apple GPU";
    }

    [LibraryImport("libSystem.dylib", EntryPoint = "sysctlbyname", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SysctlByName(string name, byte* value, ref nint size, nint newValue, nint newSize);
}
