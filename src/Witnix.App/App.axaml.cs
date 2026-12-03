using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Witnix.App.Localization;
using Witnix.App.ViewModels;
using Witnix.App.Views;
using Witnix.Core.Settings;

namespace Witnix.App;

public sealed class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        // theme and language before the first frame: read from the settings file (the Host
        // writes it; reading it here only saves a flash of the wrong theme)
        MainViewModel.ApplyLook(AppSettings.Load(new AppPaths().Settings));
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // the window can hide in the tray: the app ends on "Quit", not when the window closes
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var window = new MainWindow();
            desktop.MainWindow = window;
            AddTrayIcon(window);
            SingleInstance.OnShowRequested(() => Avalonia.Threading.Dispatcher.UIThread.Post(window.ShowFromTray));
        }
        base.OnFrameworkInitializationCompleted();
    }

    static void AddTrayIcon(MainWindow window)
    {
        using var icon = AssetLoader.Open(new Uri("avares://Witnix/Assets/witnix.ico"));
        var show = new NativeMenuItem();
        show.Click += (_, _) => window.ShowFromTray();
        var record = new NativeMenuItem();
        record.Click += async (_, _) => await window.ToggleRecordFromTrayAsync();
        var quit = new NativeMenuItem();
        quit.Click += (_, _) => window.Quit();
        var tray = new TrayIcon
        {
            Icon = new WindowIcon(icon),
            Menu = new NativeMenu { Items = { show, record, new NativeMenuItemSeparator(), quit } },
        };
        var recording = false;
        void Texts()
        {
            show.Header = Tr.Get("tray.open");
            record.Header = Tr.Get(recording ? "tray.stop" : "tray.record");
            quit.Header = Tr.Get("tray.quit");
            tray.ToolTipText = recording ? "Witnix · " + Tr.Get("status.recording") : "Witnix";
        }
        Texts();
        Tr.Instance.Changed += Texts;
        tray.Clicked += (_, _) => window.ShowFromTray();
        window.RecordingChanged += r =>
        {
            recording = r;
            Texts();
        };
        TrayIcon.SetIcons(Current!, [tray]);
    }
}
