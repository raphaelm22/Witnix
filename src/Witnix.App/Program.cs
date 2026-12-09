using Avalonia;
using Velopack;

namespace Witnix.App;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // must run first: install, update and uninstall hooks exit here
        VelopackApp.Build().Run();
        if (!SingleInstance.Claim()) return; // the running one shows its window
        AppLog.Hook();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont();
}
