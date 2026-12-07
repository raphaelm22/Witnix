using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Witnix.App.ViewModels;

namespace Witnix.App.Views;

/// The first-run guide. Closing the window counts as skipping it.
public sealed partial class SetupWindow : Window
{
    bool finished, closing;

    public SetupWindow() => AvaloniaXamlLoader.Load(this);

    public SetupWindow(SetupViewModel vm) : this()
    {
        DataContext = vm;
        vm.Finished += () =>
        {
            finished = true;
            if (!closing) Close();
        };
        Closing += (_, _) =>
        {
            closing = true;
            if (!finished) _ = vm.FinishAsync();
        };
    }
}
