using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Witnix.App.ViewModels;

namespace Witnix.App.Views;

/// The magnifier's panel. It opens ready to be typed in.
public sealed partial class ListFilterPanel : UserControl
{
    public ListFilterPanel()
    {
        InitializeComponent();
        // only the people in sight have a row, so the Tab order cannot come from the rows
        AddHandler(KeyDownEvent, OnTab, RoutingStrategies.Tunnel);
    }

    void OnTab(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Tab || (e.KeyModifiers & ~KeyModifiers.Shift) != 0 || DataContext is not MainViewModel vm || vm.PeopleShown.Count == 0) return;
        var back = e.KeyModifiers == KeyModifiers.Shift;
        var source = e.Source as Control;
        // what follows the list: a tag, or the foot when there are none
        Control after = TagsScroll.IsEffectivelyVisible && TagsScroll.GetVisualDescendants().OfType<Button>().FirstOrDefault() is { } tag ? tag : PanelClear;
        int to;
        if (source == PersonQueryBox && !back) to = 0;
        else if (source == after && back) to = vm.PeopleShown.Count - 1;
        else if (source is CheckBox { DataContext: PersonFilter person }) to = vm.PeopleShown.IndexOf(person) + (back ? -1 : 1);
        else return;
        e.Handled = true;
        if (to < 0) PersonQueryBox.Focus(NavigationMethod.Tab, e.KeyModifiers);
        else if (to >= vm.PeopleShown.Count) after.Focus(NavigationMethod.Tab, e.KeyModifiers);
        else
        {
            People.ScrollIntoView(to);
            People.UpdateLayout();
            People.ContainerFromIndex(to)?.GetVisualDescendants().OfType<CheckBox>().FirstOrDefault()?.Focus(NavigationMethod.Tab, e.KeyModifiers);
        }
    }

    /// Its X or "Done": it asks to be closed, what was chosen staying.
    public event EventHandler? Done;

    void OnDone(object? sender, RoutedEventArgs e) => Done?.Invoke(this, EventArgs.Empty);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Dispatcher.UIThread.Post(() => FilterTextBox.Focus(), DispatcherPriority.Background);
    }
}
