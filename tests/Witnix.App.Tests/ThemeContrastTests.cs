using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Witnix.App.Theming;
using Xunit;

namespace Witnix.App.Tests;

/// WCAG AA over the theme resources themselves: 4.5:1 for text, 3:1 for icons and focus edges.
public class ThemeContrastTests
{
    const double Text = 4.5, Graphic = 3.0;

    static readonly string[] Surfaces = ["TitleBar", "Sidebar", "Canvas", "SurfaceLow", "Surface", "SurfaceHover"];

    static IEnumerable<(string Fore, string Back, double Min)> Pairs()
    {
        foreach (var back in Surfaces.Append("Selection"))
        {
            yield return ("Text", back, Text);
            yield return ("TextMuted", back, Text);
            yield return ("SystemControlFocusVisualPrimaryBrush", back, Graphic);
            yield return ("Accent", back, Graphic);
        }
        foreach (var back in Surfaces) // not on Selection: a selected row switches to TextMuted
        {
            yield return ("TextFaint", back, Text);
            yield return ("Record", back, Text); // the elapsed time
        }
        foreach (var back in new[] { "Canvas", "SurfaceLow", "Surface", "AccentSoft" }) yield return ("Accent", back, Text);
        foreach (var back in new[] { "Canvas", "SurfaceLow", "Surface" }) yield return ("FieldLine", back, Graphic);
        yield return ("Danger", "Surface", Text); // "delete the whole meeting"
        yield return ("OnAccent", "Accent", Text);
        yield return ("OnAccent", "AccentHover", Text);
        yield return ("OnRecord", "Record", Text);
        yield return ("OnRecord", "RecordHover", Text);
        foreach (var back in new[] { "Canvas", "SurfaceLow", "Sidebar" })
        {
            yield return ("Good", back, Text);
            yield return ("Caution", back, Text);
            yield return ("Danger", back, Text);
        }
        yield return ("Good", "GoodSoft", Text);
        yield return ("Caution", "CautionSoft", Text);
        yield return ("Danger", "DangerSoft", Text);
        yield return ("Record", "DangerSoft", Graphic); // the dot and the icons
        yield return ("Text", "Mark", Text);
        yield return ("Text", "AccentSoft", Text);
        yield return ("Text", "DangerSoft", Text);
        yield return ("Text", "CautionSoft", Text);
        yield return ("Wave", "SurfaceLow", Graphic);
        foreach (var placeholder in new[] { "TextControlPlaceholderForeground", "TextControlPlaceholderForegroundPointerOver", "TextControlPlaceholderForegroundFocused" })
            foreach (var back in new[] { "Canvas", "SurfaceLow", "Surface" })
                yield return (placeholder, back, Text);
        // the marks FluentTheme draws on an accent fill
        foreach (var mark in new[] { "CheckBoxCheckGlyphForegroundChecked", "ToggleSwitchKnobFillOn", "RadioButtonCheckGlyphFill" })
            yield return (mark, "Accent", Graphic);
        foreach (var speaker in Enumerable.Range(0, Themes.SpeakerColors).Select(i => i.ToString()).Append("Unknown"))
        {
            foreach (var back in new[] { "Canvas", "SurfaceLow", "SurfaceHover", "AccentSoft" })
                yield return ("Speaker" + speaker, back, Text);
            yield return ("Speaker" + speaker, "SpeakerSoft" + speaker, Text); // the initials in the avatar
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Colors_meet_AA(bool dark) => UiSession.Instance.Dispatch(() =>
    {
        var theme = dark ? Themes.Dracula : Themes.Hero;
        var failures = new List<string>();
        foreach (var (fore, back, min) in Pairs())
        {
            if (ColorOf(fore, theme) is not { } f || ColorOf(back, theme) is not { } b)
            {
                failures.Add($"{fore} on {back}: missing");
                continue;
            }
            var ratio = Ratio(f, b);
            if (ratio < min) failures.Add($"{fore} on {back}: {ratio:0.00} < {min}");
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }, TestContext.Current.CancellationToken);

    static Color? ColorOf(string key, ThemeVariant theme)
    {
        if (!Application.Current!.TryGetResource(key, theme, out var value)) return null;
        var color = Assert.IsAssignableFrom<ISolidColorBrush>(value).Color;
        Assert.True(color.A == 255, key + " is translucent: its contrast depends on what is behind it");
        return color;
    }

    static double Ratio(Color a, Color b)
    {
        double x = Luminance(a), y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    static double Luminance(Color c)
    {
        static double Linear(byte v) => v / 255.0 <= 0.04045 ? v / 255.0 / 12.92 : Math.Pow((v / 255.0 + 0.055) / 1.055, 2.4);
        return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
    }
}
