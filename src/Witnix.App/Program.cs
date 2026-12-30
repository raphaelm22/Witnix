using Avalonia;
using Velopack;

namespace Witnix.App;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // must run first: install, update and uninstall hooks exit here; uninstalling also takes
        // the app out of what starts at sign-in
        var velopack = VelopackApp.Build();
#if !MACOS
        velopack.OnBeforeUninstallFastCallback(_ => RemoveStartAtLogin()); // a Windows-only hook
#endif
        velopack.Run();
        if (!SingleInstance.Claim()) return; // the running one shows its window
        AppLog.Hook();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    static void RemoveStartAtLogin()
    {
#if !MACOS
        try
        {
            Native.StartAtLogin.Remove();
        }
        catch (Exception) { /* not allowed: the uninstall goes on */ }
#endif
    }

    /// Starting at sign-in, where the app can (null: the box is not shown). Windows only for now,
    /// and only for the Velopack install: a development build must not leave an entry pointing at
    /// a build folder, and the Store build's registry is not the one Windows reads.
    public static Core.Settings.IStartAtLogin? StartAtLogin(bool velopackInstall) =>
#if MACOS
        null;
#else
        velopackInstall ? Native.StartAtLogin.ForCurrentUser(Environment.ProcessPath!, App.TrayArgument) : null;
#endif

    /// What leaves the app's windows out of screen sharing and captures; set as the app starts
    /// (null in tests, and on macOS, where no such protection is reliable).
    public static Core.Settings.ICaptureExclusion? CaptureExclusion { get; internal set; }

    /// Before the first window: from here on, none is shown without what the settings say.
    public static void EnableCaptureExclusion()
    {
#if !MACOS
        var exclusion = new Native.CaptureExclusion(log: AppLog.Write);
        CaptureExclusion = exclusion;
        // Avalonia's windows before they are on screen (popups and the system's: the hook's)
        Avalonia.Controls.Window.WindowOpenedEvent.AddClassHandler<Avalonia.Controls.Window>((window, _) =>
        {
            if (window.TryGetPlatformHandle() is { } handle) exclusion.Cover(handle.Handle);
        });
#endif
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont();
}
