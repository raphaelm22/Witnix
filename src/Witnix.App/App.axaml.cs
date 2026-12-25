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
    public override void Initialize()
    {
#if MACOS
        // before the platform builds the menu bar, which it does once
        MacMenu.ForApp(this);
#endif
        AvaloniaXamlLoader.Load(this);
        // a click while the Host is away: its banner says why nothing happened, and the app stays up
        Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            if (e.Exception is HostUnavailableException) e.Handled = true;
        };
        Tr.Instance.Changed += () =>
        {
            if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) TranslateTextMenus();
            else Avalonia.Threading.Dispatcher.UIThread.Post(TranslateTextMenus);
        };
        TranslateTextMenus();
    }

    // the text boxes' menu is FluentTheme's, in English only: its texts are resources, and the
    // app's win over the theme's
    void TranslateTextMenus()
    {
        Resources["StringTextFlyoutCutText"] = Tr.Get("text.cut");
        Resources["StringTextFlyoutCopyText"] = Tr.Get("text.copy");
        Resources["StringTextFlyoutPasteText"] = Tr.Get("text.paste");
    }

    /// Start in the tray, the window hidden.
    public const string TrayArgument = "--tray";

    public override void OnFrameworkInitializationCompleted()
    {
        Program.EnableCaptureExclusion();
        // theme and language before the first frame: read from the settings file (the Host
        // writes it; reading it here only saves a flash of the wrong theme)
        MainViewModel.ApplyLook(AppSettings.TryLoad(new AppPaths().Settings) ?? new AppSettings());
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Theming.Motion.FollowSystem();
            // the window can hide in the tray: the app ends on "Quit", not when the window closes
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var window = new MainWindow();
            window.Activated += (_, _) => Theming.Motion.FollowSystem(); // back from the system's settings
            AddTrayIcon(window);
            // opened by the Host for an automatic recording: only the tray, no window that could
            // show the recordings during a screen share; "Open" shows it
            if (desktop.Args?.Contains(TrayArgument) == true) _ = window.ConnectAsync();
            else desktop.MainWindow = window;
#if MACOS
            MacMenu.Main = window;
            desktop.ShutdownRequested += (_, e) => window.OnShutdownRequested(e);
#endif
            // macOS: the Dock icon, or the app opened again, with its window hidden
            if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
                activatable.Activated += (_, e) =>
                {
                    if (e.Kind == ActivationKind.Reopen) window.ShowFromTray();
                };
            SingleInstance.OnShowRequested(() => Avalonia.Threading.Dispatcher.UIThread.Post(window.ShowFromTray));
        }
        base.OnFrameworkInitializationCompleted();
    }

    static void AddTrayIcon(MainWindow window)
    {
        var idle = TrayIcons.Idle();
        var recordingIcon = TrayIcons.Recording();
        var show = new NativeMenuItem();
        show.Click += (_, _) => window.ShowFromTray();
        var record = new NativeMenuItem();
        record.Click += async (_, _) => await window.ToggleRecordFromTrayAsync();
        var pause = new NativeMenuItem { IsVisible = false };
        pause.Click += async (_, _) => await window.TogglePauseFromTrayAsync();
        var showBar = new NativeMenuItem { IsVisible = false };
        FloatingBarController? bar = null;
        showBar.Click += (_, _) => bar?.ShowAgain();
        var quit = new NativeMenuItem();
        quit.Click += (_, _) => window.Quit();
        var tray = new TrayIcon
        {
            Icon = idle,
            Menu = new NativeMenu { Items = { show, record, pause, showBar, new NativeMenuItemSeparator(), quit } },
        };
        var recording = false;
        var paused = false;
        MainViewModel? vm = null;
        // the menu's icons: drawn in the theme's text color, again when the theme or the state changes
        void Icons()
        {
            var text = Theming.Themes.Brush("Text");
            show.Icon = MenuIcons.Render("recordings", text);
            record.Icon = recording ? MenuIcons.Render("stop", text) : MenuIcons.Render("record", Theming.Themes.Brush("Record"));
            pause.Icon = MenuIcons.Render(paused ? "play" : "pause", text);
            showBar.Icon = MenuIcons.Render("eye", text);
            quit.Icon = MenuIcons.Render("power", text);
        }
        void Texts()
        {
            show.Header = Tr.Get("tray.open");
            record.Header = Tr.Get(recording ? "tray.stop" : "tray.record");
            pause.Header = Tr.Get(paused ? "tray.resume" : "tray.pause");
            pause.IsVisible = recording;
            showBar.Header = Tr.Get("tray.show_bar");
            quit.Header = Tr.Get("tray.quit");
            Icons();
            tray.ToolTipText = recording ? TrayIcons.RecordingTip(Tr.Get(paused ? "tray.paused" : "tray.recording"), vm?.MeetingName, vm?.Elapsed) : "Witnix";
        }
        void SetIcon(bool red)
        {
            tray.Icon = red ? recordingIcon : idle;
            if (OperatingSystem.IsMacOS()) MacOSProperties.SetIsTemplateIcon(tray, !red);
        }
        Texts();
        Tr.Instance.Changed += Texts;
        Theming.Themes.Changed += Icons;
        tray.Clicked += (_, _) => window.ShowFromTray();
        window.RecordingChanged += r =>
        {
            recording = r;
            SetIcon(r);
            Texts();
        };
        window.PausedChanged += p =>
        {
            paused = p;
            SetIcon(recording && !p);
            Texts();
        };
        window.DataContextChanged += (_, _) =>
        {
            if (window.DataContext is not MainViewModel now || now == vm) return;
            vm = now;
            var floating = bar = new FloatingBarController(window, now);
            floating.Changed += () => showBar.IsVisible = floating.CanShowAgain;
            // the tooltip follows the meeting's name and the time
            now.PropertyChanged += (_, e) =>
            {
                if (recording && e.PropertyName is nameof(MainViewModel.Elapsed) or nameof(MainViewModel.MeetingName)) Texts();
            };
            now.AutoRecordingStarted += (app, name) =>
            {
                var notice = new AutoRecordWindow(
                    name is null ? Tr.Format("auto_record.app", app) : Tr.Format("auto_record.named", name),
                    window.ShowFromTray,
                    () => _ = window.ToggleRecordFromTrayAsync(),
                    () => _ = window.TogglePauseFromTrayAsync(),
                    now.Ui,
                    Native.MeetingWindows.MeetingCenter(name));
                MainWindow.CloseIfHostDrops(now, notice);
                floating.Notice(notice); // the bar waits for it
                notice.Show();
            };
        };
        // macOS: one color, which the menu bar turns light or dark; recording keeps its red dot
        if (OperatingSystem.IsMacOS()) MacOSProperties.SetIsTemplateIcon(tray, true);
        TrayIcon.SetIcons(Current!, [tray]);
    }
}
