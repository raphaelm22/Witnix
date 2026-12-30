using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using Witnix.App.Localization;
using Witnix.App.Theming;

namespace Witnix.App.Views;

/// A list of small things kept to one row, however many they are: "+3" at the end opens the rows
/// under it. All of them stay in the tree, for the keyboard and for who reads the screen aloud:
/// the focus on one that does not show opens them too.
public sealed class OverflowRow : Panel
{
    const double RowHeight = 28, Space = 8, MoreWidth = 44, MostHeight = 100;

    public static readonly StyledProperty<bool> ExpandedProperty = AvaloniaProperty.Register<OverflowRow, bool>(nameof(Expanded));

    readonly ScrollViewer scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
    readonly ToggleButton more = new() { Classes = { "ghost", "chipmore" }, Height = RowHeight, IsVisible = false };
    ItemsControl? list;
    int hidden;

    static OverflowRow() => AffectsMeasure<OverflowRow>(ExpandedProperty);

    public OverflowRow()
    {
        Children.Add(scroll);
        Children.Add(more);
        more.IsCheckedChanged += (_, _) => Expanded = more.IsChecked == true;
        scroll.AddHandler(GotFocusEvent, (_, e) =>
        {
            if (!Expanded && e.NavigationMethod != NavigationMethod.Pointer && e.Source is Visual at && at.TranslatePoint(default, scroll) is { } place && place.Y >= RowHeight)
                Expanded = true;
        });
    }

    /// What it shows; its items go in a WrapPanel of its own.
    [Avalonia.Metadata.Content]
    public ItemsControl? List
    {
        get => list;
        set
        {
            list = value;
            if (list is not null)
                list.ItemsPanel = new Avalonia.Controls.Templates.FuncTemplate<Panel?>(() => new WrapPanel { ItemSpacing = Space, LineSpacing = Space });
            scroll.Content = list;
        }
    }

    public bool Expanded { get => GetValue(ExpandedProperty); set => SetValue(ExpandedProperty, value); }

    /// How many do not show, for tests.
    internal int Hidden => hidden;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != ExpandedProperty) return;
        more.IsChecked = Expanded;
        scroll.VerticalScrollBarVisibility = Expanded ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        if (!Expanded) scroll.Offset = default;
        Say();
        if (Expanded && list is not null) Motion.Cascade(list);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (list is null) return default;
        // unconstrained, to know how many rows they take
        scroll.Measure(availableSize.WithHeight(double.PositiveInfinity));
        var fits = scroll.DesiredSize.Height <= RowHeight;
        more.IsVisible = !fits;
        more.Measure(new Size(MoreWidth, RowHeight));
        var width = fits ? availableSize.Width : Math.Max(0, availableSize.Width - MoreWidth - Space);
        scroll.Measure(new Size(width, Expanded ? MostHeight : RowHeight));
        return new Size(Math.Min(availableSize.Width, scroll.DesiredSize.Width + (fits ? 0 : MoreWidth + Space)), Expanded ? scroll.DesiredSize.Height : RowHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var room = more.IsVisible ? MoreWidth + Space : 0;
        scroll.Arrange(new Rect(0, 0, Math.Max(0, finalSize.Width - room), finalSize.Height));
        more.Arrange(new Rect(Math.Max(0, finalSize.Width - MoreWidth), 0, MoreWidth, RowHeight));
        var now = list?.GetRealizedContainers().Count(c => c.Bounds.Y >= RowHeight) ?? 0;
        if (now != hidden)
        {
            hidden = now;
            Say();
        }
        return finalSize;
    }

    void Say()
    {
        more.Content = Expanded ? new IconView { Data = Themes.Icon("chevron-down"), Turn = 180 } : "+" + hidden;
        var tip = Expanded ? Tr.Get("speaker.fewer") : Tr.Plural("speaker.more", hidden);
        ToolTip.SetTip(more, tip);
        AutomationProperties.SetName(more, tip);
    }
}
