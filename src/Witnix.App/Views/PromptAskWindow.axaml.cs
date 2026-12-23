using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Witnix.App.ViewModels;
using Witnix.Core.Settings;

namespace Witnix.App.Views;

/// The question in the corner above the tray: it stays until answered or closed, without taking
/// the focus. Closing it is "not now".
public sealed partial class PromptAskWindow : Window
{
    readonly UiSettings ui = new();

    public PromptAskWindow() => InitializeComponent();

    public PromptAskWindow(PromptAskViewModel vm, UiSettings ui) : this()
    {
        this.ui = ui;
        DataContext = vm;
        Opened += (_, _) =>
        {
            Place();
            Dispatcher.UIThread.Post(Place, DispatcherPriority.Background);
        };
        ScalingChanged += (_, _) => Place();
        SizeChanged += (_, _) => Place();
        Closing += async (_, e) =>
        {
            // the app going away is not an answer: the question is still there when it comes back
            if (e.CloseReason is not (WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown)) await AnswerAsync(vm.NotNowCommand);
        };
    }

    static async Task AnswerAsync(CommunityToolkit.Mvvm.Input.IAsyncRelayCommand command)
    {
        try
        {
            await command.ExecuteAsync(null);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            AppLog.Write("the prompt question was not answered: " + e.Message);
        }
    }

    void Place()
    {
        if (NoticePlacement.ScreenFor(Screens.All, Screens.Primary, ui.NoticeScreen, null) is not { } screen) return;
        var scale = screen.Scaling;
        var height = Bounds.Height > 0 ? Bounds.Height : DesiredSize.Height;
        var size = new PixelSize((int)Math.Ceiling(Width * scale), (int)Math.Ceiling(height * scale));
        Position = NoticePlacement.Corner(screen.WorkingArea, size, (int)(12 * scale), ui.NoticeCorner);
    }

    void OnClose(object? sender, RoutedEventArgs e) => Close();

    async void OnRun(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PromptAskViewModel vm) return;
        await AnswerAsync(vm.RunCommand);
        if (vm.Answered) Close();
    }
}
