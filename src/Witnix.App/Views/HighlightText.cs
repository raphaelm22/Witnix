using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Witnix.App.Theming;
using Witnix.Core.Search;

namespace Witnix.App.Views;

/// A text with what was searched for marked in it.
public sealed class HighlightText : TextBlock
{
    public static readonly StyledProperty<IReadOnlyList<TextPart>?> PartsProperty =
        AvaloniaProperty.Register<HighlightText, IReadOnlyList<TextPart>?>(nameof(Parts));

    public HighlightText() => ActualThemeVariantChanged += (_, _) => Build();

    protected override Type StyleKeyOverride => typeof(TextBlock);

    public IReadOnlyList<TextPart>? Parts { get => GetValue(PartsProperty); set => SetValue(PartsProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PartsProperty) Build();
    }

    void Build()
    {
        var inlines = new InlineCollection();
        foreach (var part in Parts ?? [])
            inlines.Add(new Run(part.Text) { Background = part.Hit ? Themes.Brush("Mark") : null });
        Inlines = inlines;
    }
}
