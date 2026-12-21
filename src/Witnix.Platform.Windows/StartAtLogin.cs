using Microsoft.Win32;
using Witnix.Core.Settings;

namespace Witnix.Platform.Windows;

/// Starting the app when the user signs in to Windows: a value in the user's Run key
/// (HKCU\...\CurrentVersion\Run), no admin rights needed. Windows itself is the record, not the
/// settings file, so the box always says what will happen: Task Manager's "Startup apps" can turn
/// the entry off (StartupApproved\Run), and that reads as off here too. For the Velopack install
/// only: the Store build's registry is the package's own, and Windows would not read it there.
public sealed class StartAtLogin(RegistryKey root, string command) : IStartAtLogin
{
    public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    public const string Name = "Witnix";

    /// For this user, starting this executable with the given arguments.
    public static StartAtLogin ForCurrentUser(string exe, string arguments) => new(Registry.CurrentUser, $"\"{exe}\" {arguments}");

    /// Takes the entry away, whatever it points at (uninstalling).
    public static void Remove() => new StartAtLogin(Registry.CurrentUser, "").Set(false);

    /// The entry is there and not turned off in Task Manager. An unreadable registry reads as off.
    public bool IsOn
    {
        get
        {
            try
            {
                using var run = root.OpenSubKey(RunKey);
                if (run?.GetValue(Name) is not string) return false;
                using var approved = root.OpenSubKey(ApprovedKey);
                // 12 bytes; the first is even when on (02, 06) and odd when turned off (03, 07)
                return approved?.GetValue(Name) is not byte[] { Length: > 0 } state || (state[0] & 1) == 0;
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                return false;
            }
        }
    }

    /// Adds the entry (on again if Task Manager turned it off, and pointing at this executable,
    /// wherever it was before) or removes it.
    public void Set(bool on)
    {
        using (var run = root.CreateSubKey(RunKey))
        {
            if (on) run.SetValue(Name, command, RegistryValueKind.String);
            else run.DeleteValue(Name, throwOnMissingValue: false);
        }
        // Task Manager's mark, left alone it would keep a new entry off
        using var approved = root.OpenSubKey(ApprovedKey, writable: true);
        approved?.DeleteValue(Name, throwOnMissingValue: false);
    }
}
