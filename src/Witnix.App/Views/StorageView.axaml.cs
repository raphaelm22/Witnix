using Avalonia.Controls;
using Witnix.App.ViewModels;

namespace Witnix.App.Views;

public sealed partial class StorageView : UserControl
{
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
    }
}
