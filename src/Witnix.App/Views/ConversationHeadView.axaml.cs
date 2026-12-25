using Avalonia.Controls;
using Avalonia.Input;

namespace Witnix.App.Views;

/// Over the conversation: the filter by words, and the people in it, or what is being done
/// while there is no text yet.
public sealed partial class ConversationHeadView : UserControl
{
    public ConversationHeadView() => InitializeComponent();

    void OnFilterKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || DataContext is not ViewModels.RecordingViewModel { HasFilter: true } rec) return;
        rec.ClearFilterCommand.Execute(null);
        e.Handled = true;
    }
}
