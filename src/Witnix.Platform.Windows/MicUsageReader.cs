using Microsoft.Win32;
using Witnix.Core.Meetings;

namespace Witnix.Platform.Windows;

/// Reads which apps use the microphone from Windows' privacy store
/// (HKCU\...\CapabilityAccessManager\ConsentStore\microphone): Store apps by package family
/// name, desktop apps under NonPackaged by exe path. An unreadable store reads as empty: no data
/// must never cause a stop.
public static class MicUsageReader
{
    const string ConsentStore = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";

    public static List<MicUsage> Read()
    {
        var entries = new List<MicUsage>();
        try
        {
            using var store = Registry.CurrentUser.OpenSubKey(ConsentStore);
            if (store is null) return entries;
            Collect(store, packaged: true, entries);
            using var desktop = store.OpenSubKey("NonPackaged");
            if (desktop is not null) Collect(desktop, packaged: false, entries);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return entries;
    }

    static void Collect(RegistryKey key, bool packaged, List<MicUsage> into)
    {
        foreach (var name in key.GetSubKeyNames())
        {
            if (packaged && name == "NonPackaged") continue;
            try
            {
                using var sub = key.OpenSubKey(name);
                if (sub is null) continue;
                into.Add(new MicUsage(name, packaged, Qword(sub, "LastUsedTimeStart"), Qword(sub, "LastUsedTimeStop")));
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        }
    }

    static long Qword(RegistryKey key, string value) => key.GetValue(value) is long l ? l : 0;
}
