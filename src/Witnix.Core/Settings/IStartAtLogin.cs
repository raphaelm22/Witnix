namespace Witnix.Core.Settings;

/// Starting the app when the user signs in. The system holds whether it is on, not the settings
/// file: the user can turn it off there too, and the box must say what will happen.
public interface IStartAtLogin
{
    /// On, as the system will act on it at the next sign-in.
    bool IsOn { get; }

    /// Turns it on (for this executable) or off. Throws IOException, UnauthorizedAccessException
    /// or SecurityException when the system does not allow it.
    void Set(bool on);
}
