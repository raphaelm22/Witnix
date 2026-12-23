using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Witnix.App.ViewModels;

namespace Witnix.App.Views;

public sealed partial class StorageView : UserControl
{
    /// Shift was down when the click or the key that ticks a row began.
    bool range;

    public StorageView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is StorageViewModel vm)
                vm.Confirm = (title, message, confirm) => TopLevel.GetTopLevel(this) is Window owner
                    ? new ConfirmWindow(title, message, confirm).ShowDialog<bool>(owner)
                    : Task.FromResult(false);
        };
        List.AddHandler(PointerPressedEvent, (_, e) => range = e.KeyModifiers.HasFlag(KeyModifiers.Shift), RoutingStrategies.Tunnel);
        // on the way down: the list itself takes the arrows, and does nothing with them
        List.AddHandler(KeyDownEvent, OnListKey, RoutingStrategies.Tunnel);
        SizeChanged += (_, e) =>
        {
            Classes.Set("narrow", e.NewSize.Width < 640);
            Classes.Set("short", e.NewSize.Height < 440);
        };
    }

    void OnRowClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is StorageViewModel vm && sender is Control { DataContext: StorageRow row }) vm.Touched(row, range);
    }

    /// Up and down go from row to row, past those in use; Tab leaves the list.
    void OnListKey(object? sender, KeyEventArgs e)
    {
        range = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var step = e.Key switch { Key.Down => 1, Key.Up => -1, _ => 0 };
        if (step == 0 || DataContext is not StorageViewModel vm || (e.Source as Control)?.DataContext is not StorageRow row) return;
        e.Handled = true;
        for (var i = vm.Rows.IndexOf(row) + step; i >= 0 && i < vm.Rows.Count; i += step)
        {
            if (!vm.Rows[i].CanSelect) continue;
            List.ScrollIntoView(i);
            List.UpdateLayout();
            List.ContainerFromIndex(i)?.FindDescendantOfType<CheckBox>()?.Focus(NavigationMethod.Directional);
            return;
        }
    }
}
