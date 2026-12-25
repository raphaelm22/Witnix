using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Witnix.App.Localization;
using Witnix.App.Theming;
using Witnix.App.ViewModels;

namespace Witnix.App.Views;

/// Beside a turn's paragraph: a mark on the line of each sentence the notes point to, which goes
/// to where they say it. Over the same area as the paragraph (Text), with its right edge free.
public sealed class NoteMarks : Panel
{
    const double Side = 24;

    public static readonly StyledProperty<TurnText?> TextProperty = AvaloniaProperty.Register<NoteMarks, TurnText?>(nameof(Text));

    public TurnText? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != TextProperty) return;
        if (change.OldValue is TurnText old) old.Refreshed -= Refresh;
        if (change.NewValue is TurnText text) text.Refreshed += Refresh;
        Refresh();
    }

    void Refresh()
    {
        var noted = Text?.Turn?.Segments.Where(s => s.IsNoted).ToList() ?? [];
        InvalidateArrange(); // the words may take other lines
        if (noted.SequenceEqual(Children.Select(c => (SegmentViewModel)c.Tag!))) return;
        Children.Clear();
        foreach (var segment in noted)
        {
            var mark = new Button
            {
                Classes = { "tool", "mark" }, Width = Side, Height = Side, Tag = segment,
                Content = new IconView { Data = Themes.Icon("note-mark") },
            };
            ToolTip.SetTip(mark, Tr.Get("notes.see"));
            AutomationProperties.SetName(mark, Tr.Get("notes.see"));
            mark.Click += (_, _) => Text?.Turn?.ShowInNotes(segment);
            Children.Add(mark);
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var mark in Children) mark.Measure(new Size(Side, Side));
        return default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var free = 0.0;
        foreach (var mark in Children)
        {
            // two on the same line: one under the other
            var y = Math.Max(free, Text?.LineOf((SegmentViewModel)mark.Tag!) ?? 0);
            mark.Arrange(new Rect(finalSize.Width - Side, y, Side, Side));
            free = y + Side;
        }
        return finalSize;
    }
}
