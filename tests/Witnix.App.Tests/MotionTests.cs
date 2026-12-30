using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Witnix.App.Theming;
using Witnix.App.ViewModels;
using Witnix.App.Views;

namespace Witnix.App.Tests;

/// What motion must not change: what is shown, hidden, chosen or typed in the end, and how soon it
/// can be. Every other test runs without motion (Motion.Level is None until the app starts for real).
[Collection(nameof(ScreenshotCollection))]
public sealed class MotionTests
{
    static Task With(MotionLevel level, Func<Task> test) => UiSession.Instance.Dispatch(async () =>
    {
        Motion.Use(level);
        try { await test(); }
        finally { Motion.Use(MotionLevel.None); }
        return true;
    }, TestContext.Current.CancellationToken);

    /// Frames until it is so; false when it never is.
    static async Task<bool> Until(Func<bool> so)
    {
        for (var i = 0; i < 200; i++)
        {
            Frame();
            if (so()) return true;
            await Task.Delay(10);
        }
        return false;
    }

    static void Frame()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    }

    static Window Show(Control content)
    {
        var window = new Window { Width = 400, Height = 300, Content = content };
        window.Show();
        Frame();
        return window;
    }

    [Fact]
    public Task Without_motion_what_is_put_away_is_gone_at_once() => With(MotionLevel.None, () =>
    {
        var notice = new Border { Width = 50, Height = 50 };
        Show(notice);
        Motion.SetShown(notice, false);
        Assert.False(notice.IsVisible);
        Motion.SetShown(notice, true);
        Assert.True(notice.IsVisible);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(MotionLevel.Reduced)]
    [InlineData(MotionLevel.Full)]
    public Task What_is_put_away_leaves_first_and_is_hidden_after(MotionLevel level) => With(level, async () =>
    {
        var notice = new Border { Width = 50, Height = 50 };
        Motion.SetEnter(notice, Entrance.Rise);
        Show(notice);
        Motion.SetShown(notice, false);
        Assert.True(notice.IsVisible);
        Assert.True(await Until(() => !notice.IsVisible));
    });

    [Fact]
    public Task Called_back_on_its_way_out_it_stays() => With(MotionLevel.Full, async () =>
    {
        var notice = new Border { Width = 50, Height = 50 };
        Show(notice);
        Motion.SetShown(notice, false);
        Motion.SetShown(notice, true);
        await Task.Delay(Motion.Fast * 2, TestContext.Current.CancellationToken);
        Frame();
        Assert.True(notice.IsVisible);
    });

    [Fact]
    public void What_leaves_keeps_its_last_words()
    {
        object? Say(object? words) => Motion.Keep.Convert(words, typeof(string), null, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal("Movida", Say("Movida"));
        Assert.Same(BindingOperations.DoNothing, Say(null));
    }

    [Fact]
    public Task With_reduced_motion_nothing_moves_by_itself() => With(MotionLevel.Reduced, () =>
    {
        Assert.DoesNotContain(Application.Current!.Styles, s => s is MotionStyles);
        Motion.Use(MotionLevel.Full);
        Assert.Single(Application.Current.Styles, s => s is MotionStyles);
        return Task.CompletedTask;
    });

    // IsOpen says no since the menu was told to close
    static bool OnScreen(ContextMenu menu) => menu.IsAttachedToVisualTree();

    [Fact]
    public Task The_app_moves_as_the_system_asks() => With(MotionLevel.None, () =>
    {
        Motion.FollowSystem();
        Assert.Equal(Native.MotionPreference.Reduced ? MotionLevel.Reduced : MotionLevel.Full, Motion.Level);
        return Task.CompletedTask;
    });

    static (Button Owner, ContextMenu Menu, MenuItem Item) WithMenu()
    {
        var item = new MenuItem { Header = "Mover para…" };
        var menu = new ContextMenu { Items = { item } };
        var owner = new Button { Content = "…", ContextMenu = menu };
        Show(owner);
        menu.Open(owner);
        Frame();
        Assert.True(menu.IsOpen);
        return (owner, menu, item);
    }

    [Fact]
    public Task A_menu_put_away_fades_and_closes() => With(MotionLevel.Full, async () =>
    {
        var (owner, menu, _) = WithMenu();
        menu.Close();
        Assert.True(OnScreen(menu));
        Assert.True(await Until(() => !OnScreen(menu)));
        await Task.Delay(Motion.Fast, TestContext.Current.CancellationToken);
        Frame();
        Assert.False(OnScreen(menu));
        menu.Open(owner);
        Frame();
        Assert.True(OnScreen(menu));
    });

    [Fact]
    public Task A_menu_one_chose_from_does_not_wait() => With(MotionLevel.Full, () =>
    {
        var (_, menu, item) = WithMenu();
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
        Assert.False(OnScreen(menu));
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_menu_asked_for_again_while_it_fades_opens() => With(MotionLevel.Full, async () =>
    {
        var (owner, menu, _) = WithMenu();
        menu.Close();
        owner.RaiseEvent(new ContextRequestedEventArgs());
        await Task.Delay(Motion.Fast * 2, TestContext.Current.CancellationToken);
        Frame();
        Assert.True(OnScreen(menu));
    });

    [Fact]
    public Task A_panel_put_away_fades_and_a_second_time_closes_at_once() => With(MotionLevel.Full, async () =>
    {
        var flyout = new Flyout { Content = new TextBlock { Text = "Filtro" } };
        var owner = new Button { Content = "Filtrar", Flyout = flyout };
        Show(owner);
        flyout.ShowAt(owner);
        Frame();
        flyout.Hide();
        Assert.True(flyout.IsOpen);
        Assert.True(await Until(() => !flyout.IsOpen));

        flyout.ShowAt(owner);
        Frame();
        Assert.True(flyout.IsOpen);
        flyout.Hide();
        flyout.Hide();
        Assert.False(flyout.IsOpen);
    });

    static ScrollViewer Tall()
    {
        var scroll = new ScrollViewer { Content = new Border { Height = 2000 } };
        Show(scroll);
        return scroll;
    }

    [Fact]
    public Task Scrolling_there_arrives_and_the_user_wins() => With(MotionLevel.Full, async () =>
    {
        var scroll = Tall();
        Motion.ScrollTo(scroll, 200);
        Assert.Equal(0, scroll.Offset.Y);
        Assert.True(await Until(() => scroll.Offset.Y == 200));

        Motion.ScrollTo(scroll, 0);
        Assert.True(await Until(() => scroll.Offset.Y < 199));
        scroll.Offset = new Vector(0, 900); // the wheel, the bar or a key
        await Task.Delay(Motion.Slow * 1.5, TestContext.Current.CancellationToken);
        Frame();
        Assert.Equal(900, scroll.Offset.Y);
    });

    [Theory]
    [InlineData(MotionLevel.Reduced, 200)]
    [InlineData(MotionLevel.Full, 1500)] // too far for the way there to say anything
    public Task Some_scrolls_are_simply_there(MotionLevel level, double to) => With(level, () =>
    {
        var scroll = Tall();
        Motion.ScrollTo(scroll, to);
        Assert.Equal(to, scroll.Offset.Y);
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_thumb_goes_to_the_chosen_button() => With(MotionLevel.Full, async () =>
    {
        var one = new Button { Classes = { "active" }, Width = 80, Height = 30 };
        var other = new Button { Width = 120, Height = 30 };
        var options = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Children = { one, other } };
        var thumb = new SlidingThumb { Of = options };
        Show(new Panel { HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, Children = { thumb, options } });
        Assert.Equal((0, 80), (thumb.Target.X, thumb.Target.Width));
        one.Classes.Remove("active");
        Assert.Equal(80, thumb.Target.Width); // between two choices it waits
        other.Classes.Add("active");
        Assert.True(await Until(() => thumb.Target.X == 80 && thumb.Target.Width == 120));
    });

    [Fact]
    public Task The_sidebar_folds_and_comes_back_in_its_place() => With(MotionLevel.Full, async () =>
    {
        var root = Directory.CreateTempSubdirectory("witnix-motion-").FullName;
        ScreenshotData.Write(root, "pt-BR");
        var vm = new MainViewModel(new FakeHost(root), a => Dispatcher.UIThread.Post(a), new FakePlayer());
        await vm.LoadAsync();
        var window = new MainWindow(vm) { Width = 1280, Height = 800 };
        window.Show();
        var main = window.FindDescendant<Grid>("MainColumn")!;
        Assert.True(await Until(() => main.Bounds.X > 200));
        var open = main.Bounds;
        vm.ToggleSidebarCommand.Execute(null);
        Assert.True(await Until(() => main.Bounds.X < 60)); // the layout is there from the start
        vm.ToggleSidebarCommand.Execute(null);
        Assert.True(await Until(() => main.Bounds == open));
    });

    /// An animated TranslateTransform or RotateTransform in a style takes RenderTransform over in every
    /// control the style could match: the buttons no longer gave under the finger.
    [Fact]
    public Task A_button_gives_when_pressed_and_comes_back() => With(MotionLevel.Full, async () =>
    {
        var button = new Button { Content = "Gravar", Width = 100, Height = 40 };
        var window = Show(button);
        double Scale() => button.RenderTransform?.Value.M11 ?? 1;
        Assert.Equal(1, Scale());
        var middle = button.TranslatePoint(new Point(50, 20), window)!.Value;
        window.MouseDown(middle, MouseButton.Left);
        Assert.True(await Until(() => Scale() < 0.98));
        window.MouseUp(middle, MouseButton.Left);
        Assert.True(await Until(() => Scale() == 1));
    });
}
