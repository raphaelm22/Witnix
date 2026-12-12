using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Witnix.Core.Settings;

namespace Witnix.App.Theming;

/// Two themes: Dracula (dark, draculatheme.com) and Hero (light). "System" follows Windows'
/// light/dark mode, and switches when it changes.
public static class Themes
{
    public static readonly ThemeVariant Dracula = new("Dracula", ThemeVariant.Dark);
    public static readonly ThemeVariant Hero = new("Hero", ThemeVariant.Light);

    /// Avatar colors per speaker; the theme dictionaries define Speaker0…Speaker{Count-1}.
    public const int SpeakerColors = 8;

    static ThemeChoice choice = ThemeChoice.System;
    static bool watching;

    /// Raised after the theme changes (the colors view models hold are then refreshed).
    public static event Action? Changed;

    public static void Apply(ThemeChoice value)
    {
        choice = value;
        if (Application.Current is not { } app) return;
        if (!watching && app.PlatformSettings is { } platform)
        {
            watching = true;
            platform.ColorValuesChanged += (_, _) =>
            {
                if (choice == ThemeChoice.System) Apply(ThemeChoice.System);
            };
        }
        var variant = value switch
        {
            ThemeChoice.Dracula => Dracula,
            ThemeChoice.Hero => Hero,
            _ => app.PlatformSettings?.GetColorValues().ThemeVariant == PlatformThemeVariant.Light ? Hero : Dracula,
        };
        if (app.RequestedThemeVariant == variant) return;
        app.RequestedThemeVariant = variant;
        Changed?.Invoke();
    }

    /// The color of the i-th speaker in the current theme: the name and the avatar's initials.
    public static IBrush SpeakerBrush(int index) => Brush("Speaker" + Slot(index));

    /// The faint tint of that color, behind the initials.
    public static IBrush SpeakerAvatarBrush(int index) => Brush("SpeakerSoft" + Slot(index));

    static int Slot(int index) => ((index % SpeakerColors) + SpeakerColors) % SpeakerColors;

    /// One of the app's icons (Theming/Icons.axaml, generated from design/icons), by name.
    public static Geometry? Icon(string name) =>
        Application.Current is { } app && app.TryGetResource("Icon." + name, app.ActualThemeVariant, out var v) && v is Geometry g ? g : null;

    public static IBrush Brush(string key) =>
        Application.Current is { } app && app.TryGetResource(key, app.ActualThemeVariant, out var v) && v is IBrush b ? b : Brushes.Gray;
}
