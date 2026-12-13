using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Witnix.App.ViewModels;

namespace Witnix.App.Views;

/// "Move to…". Its result is the destination chosen, or null when it was left.
public sealed partial class MoveWindow : Window
{
    // for the XAML loader
    public MoveWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        Opened += (_, _) => this.FindControl<TextBox>("FolderQuery")?.Focus();
    }

    public MoveWindow(MoveViewModel vm) : this() => DataContext = vm;

    void OnKey(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MoveViewModel vm) return;
        switch (e.Key)
        {
            case Key.Escape:
                Close(null);
                break;
            case Key.Enter:
                if (vm.Selected is { } chosen) Close(chosen);
                break;
            // in the box the arrows walk the list under it; in the list the list does
            case Key.Up or Key.Down when e.Source is TextBox:
                vm.Step(e.Key == Key.Down ? 1 : -1);
                if (vm.Selected is { } at) this.FindControl<ListBox>("FolderOptions")?.ScrollIntoView(at);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    void OnOptionTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: FolderOption option }) Close(option);
    }
}
