#if MACOS
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Witnix.App.Localization;

namespace Witnix.App.Views;

/// The menu bar of macOS: the app's menu (Avalonia adds Hide and Quit to it) and, for the windows
/// that have one, "Window" with the shortcuts every Mac app answers to.
static class MacMenu
{
    /// The app's window, set once it exists.
    public static MainWindow? Main { get; set; }

    public static void ForApp(Application app)
    {
        var about = new NativeMenuItem();
        about.Click += (_, _) => Native.TitleBar.ShowAbout();
        var settings = new NativeMenuItem { Gesture = new KeyGesture(Key.OemComma, KeyModifiers.Meta) };
        settings.Click += (_, _) => Main?.ShowSettings();
        void Texts()
        {
            about.Header = Tr.Get("mac_menu.about");
            settings.Header = Tr.Get("mac_menu.settings");
        }
        Texts();
        Tr.Instance.Changed += Texts;
        NativeMenu.SetMenu(app, new NativeMenu { Items = { about, new NativeMenuItemSeparator(), settings } });
    }

    public static void ForWindow(Window window)
    {
        var minimize = new NativeMenuItem { Gesture = new KeyGesture(Key.M, KeyModifiers.Meta) };
        minimize.Click += (_, _) => window.WindowState = WindowState.Minimized;
        var zoom = new NativeMenuItem();
        zoom.Click += (_, _) => window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        var close = new NativeMenuItem { Gesture = new KeyGesture(Key.W, KeyModifiers.Meta) };
        close.Click += (_, _) => window.Close();
        var menu = new NativeMenuItem { Menu = new NativeMenu { Items = { minimize, zoom, new NativeMenuItemSeparator(), close } } };
        void Texts()
        {
            menu.Header = Tr.Get("mac_menu.window");
            minimize.Header = Tr.Get("mac_menu.minimize");
            zoom.Header = Tr.Get("mac_menu.zoom");
            close.Header = Tr.Get("mac_menu.close");
        }
        Texts();
        Tr.Instance.Changed += Texts;
        window.Closed += (_, _) => Tr.Instance.Changed -= Texts;
        NativeMenu.SetMenu(window, new NativeMenu { Items = { menu } });
    }
}
#endif
