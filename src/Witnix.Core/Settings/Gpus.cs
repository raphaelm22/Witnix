namespace Witnix.Core.Settings;

/// The GPUs Whisper can run on, by name; null for the kind a computer does not have. Apple is
/// the Mac's.
public sealed record Gpus(string? Nvidia, string? Intel, string? Apple = null)
{
    /// The one "Process on" would use; null when Whisper would run on the CPU. An NVIDIA GPU
    /// asked for and not there goes the Automatic way; the Mac has one GPU, whatever the
    /// settings brought from Windows say.
    public string? For(ComputeDevice device) => device switch
    {
        ComputeDevice.Cpu => null,
        _ when Apple is not null => Apple,
        ComputeDevice.Gpu => Intel,
        _ => Nvidia ?? Intel,
    };
}
