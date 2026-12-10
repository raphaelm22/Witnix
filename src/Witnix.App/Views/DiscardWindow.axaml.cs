using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Witnix.App.Views;

/// "Discard this recording?" while it records. The answer is true only for the red button:
/// Enter, Escape and closing the window all keep the recording, and the focus starts on keeping.
public sealed partial class DiscardWindow : Window
{
    public DiscardWindow() : this("") { }

    public DiscardWindow(string message)
    {
        InitializeComponent();
        Message.Text = message;
        Opened += (_, _) => KeepButton.Focus();
    }

    public string MessageText => Message.Text ?? "";

    void OnDiscard(object? sender, RoutedEventArgs e) => Close(true);

    void OnKeep(object? sender, RoutedEventArgs e) => Close(false);
}
