namespace Witnix.Audio;

/// Which device a recording is to capture.
public static class DeviceChoice
{
    /// The output the user chose while it is active; while it is not, whatever is the default.
    public static string? Output(string chosen, Func<string, bool> isActive, Func<string?> currentDefault) =>
        isActive(chosen) ? chosen : currentDefault();
}
