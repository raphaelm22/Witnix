namespace Witnix.Core.Settings;

/// Leaves this app's windows out of screen sharing and captures.
public interface ICaptureExclusion
{
    /// False where the system cannot do it.
    bool IsSupported { get; }

    /// Now for the windows there are and for those shown later. False when the system did not do
    /// what was asked.
    bool Set(bool on);
}
