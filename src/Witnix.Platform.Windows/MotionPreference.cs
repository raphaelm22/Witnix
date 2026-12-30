using System.Runtime.InteropServices;

namespace Witnix.Platform.Windows;

/// Whether the user asked the system for less motion.
public static partial class MotionPreference
{
    const uint GetClientAreaAnimation = 0x1042;

    /// Settings > Accessibility > Visual effects > "Animation effects" is off.
    public static bool Reduced => SystemParametersInfo(GetClientAreaAnimation, 0, out var animated, 0) && animated == 0;

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SystemParametersInfo(uint action, uint param, out int value, uint flags);
}
