using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Witnix.App.ViewModels;

namespace Witnix.App.Views;

/// "New folder". It stays open while the folder cannot be made.
public sealed partial class NewFolderWindow : Window
{
    // for the XAML loader
    public NewFolderWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        Opened += (_, _) => this.FindControl<TextBox>("NewFolderName")?.Focus();
    }

    public NewFolderWindow(NewFolderViewModel vm) : this() => DataContext = vm;

    void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
        else if (e.Key == Key.Enter && e.Source is TextBox) _ = CreateAsync();
        else return; // Enter on a button is the button's
        e.Handled = true;
    }

    void OnCancel(object? sender, RoutedEventArgs e) => Close();

    void OnCreate(object? sender, RoutedEventArgs e) => _ = CreateAsync();

    async Task CreateAsync()
    {
        if (DataContext is NewFolderViewModel vm && await vm.CreateAsync()) Close();
    }
}
