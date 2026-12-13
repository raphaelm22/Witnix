using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Witnix.App.Localization;
using Witnix.App.ViewModels;
using Witnix.App.Views;
using Witnix.Core.Recordings;

namespace Witnix.App.Tests;

/// The sidebar's tags: two rows, resizable by a divider of their own.
public class TagsAreaTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("tt-tags-area-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static Task Ui(Func<Task> body) => UiSession.Instance.Dispatch(async () =>
    {
        await body();
        return true;
    }, TestContext.Current.CancellationToken);

    /// Enough tags for many more rows than are shown.
    void Library(int tags = 40)
    {
        var started = new DateTime(2026, 9, 1, 9, 0, 0);
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, RecordingFolder.NewName(started))).FullName);
        var meta = RecordingMetadata.Start(rec, started);
        meta.Stop(started.AddMinutes(30), 1800, new Dictionary<string, string>());
        meta.Tags = [.. Enumerable.Range(0, tags).Select(i => $"assunto{i:00}")];
        rec.WriteMetadata(meta);
    }

    async Task<(MainWindow Window, MainViewModel Vm, FakeHost Host)> OpenAsync(FakeHost? host = null, int width = 1240, int height = 800)
    {
        Tr.Instance.Use("pt-BR");
        host ??= new FakeHost(root);
        var vm = new MainViewModel(host, a => Dispatcher.UIThread.Post(a), null);
        await vm.LoadAsync();
        var window = new MainWindow(vm) { Width = width, Height = height };
        window.Show();
        Run();
        return (window, vm, host);
    }

    static void Run()
    {
        for (var i = 0; i < 4; i++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
    }

    static T Named<T>(Visual root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    static double Shown(Window window) => Named<ScrollViewer>(window, "TagsScroll").Bounds.Height;

    static void Press(Window window, Key key, PhysicalKey physical)
    {
        window.KeyPress(key, RawInputModifiers.None, physical, null);
        window.KeyRelease(key, RawInputModifiers.None, physical, null);
        Run();
    }

    static Point Middle(Window window, Control control) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    static void Drag(Window window, double by)
    {
        var at = Middle(window, Named<GridSplitter>(window, "TagsSplit"));
        window.MouseDown(at, MouseButton.Left);
        for (var i = 1; i <= 4; i++)
        {
            window.MouseMove(at + new Point(0, by * i / 4), RawInputModifiers.LeftMouseButton);
            Run();
        }
        window.MouseUp(at + new Point(0, by), MouseButton.Left);
        Run();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Two_rows_at_first_scrolling_the_rest_and_the_keyboard_resizes(bool folders) => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        await vm.SetViewAsync(folders);
        Run();
        var scroll = Named<ScrollViewer>(window, "TagsScroll");
        Assert.Equal(72, Shown(window), 1.0);
        Assert.True(scroll.Extent.Height > scroll.Viewport.Height);

        Named<GridSplitter>(window, "TagsSplit").Focus(NavigationMethod.Tab);
        Press(window, Key.Up, PhysicalKey.ArrowUp);
        Assert.Equal(108, Shown(window), 1.0);
        Assert.Equal(108, host.Settings.Ui.TagsHeight, 1.0);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal(36, Shown(window), 1.0); // never less than a row

        Press(window, Key.Enter, PhysicalKey.Enter);
        Assert.Equal(72, Shown(window), 1.0);
        window.Close();
    });

    [Fact]
    public Task Dragging_is_remembered_and_a_double_click_returns_to_two_rows() => Ui(async () =>
    {
        Library();
        var (window, _, host) = await OpenAsync();

        Drag(window, -100);
        Assert.Equal(172, Shown(window), 2.0);
        Assert.Equal(172, host.Settings.Ui.TagsHeight, 2.0);
        window.Close();

        var (again, _, _) = await OpenAsync(host);
        Assert.Equal(172, Shown(again), 2.0);
        var at = Middle(again, Named<GridSplitter>(again, "TagsSplit"));
        for (var i = 0; i < 2; i++)
        {
            again.MouseDown(at, MouseButton.Left);
            again.MouseUp(at, MouseButton.Left);
        }
        Run();
        Assert.Equal(72, Shown(again), 1.0);
        Assert.Equal(72, host.Settings.Ui.TagsHeight);
        again.Close();
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task The_list_and_the_panes_never_vanish(bool folders) => Ui(async () =>
    {
        Library();
        var host = new FakeHost(root);
        host.Settings.Ui.TagsHeight = 600;
        host.Settings.Ui.FoldersView = folders;
        var (window, _, _) = await OpenAsync(host, 960, 600);
        void Fits()
        {
            var list = Named<Control>(window, folders ? "Panes" : "RecordingsList");
            Assert.True(list.Bounds.Height >= (folders ? 2 * 86 + 9 : 120) - 0.5, list.Bounds.Height.ToString());
            var block = Named<Control>(window, "TagsBlock");
            var bottom = block.TranslatePoint(new Point(0, block.Bounds.Height), window)!.Value.Y;
            Assert.True(bottom <= window.ClientSize.Height + 0.5, bottom.ToString());
            Assert.True(Shown(window) >= 36);
        }
        Fits();
        var cramped = Shown(window);

        // what was chosen comes back with the room
        window.Height = 1100;
        Run();
        Assert.True(Shown(window) > cramped);
        window.Height = 600;
        Run();
        Assert.Equal(cramped, Shown(window), 1.0);

        Drag(window, -400);
        Fits();
        window.Close();
    });

    [Fact]
    public Task Up_at_the_ceiling_keeps_what_was_chosen() => Ui(async () =>
    {
        Library();
        var host = new FakeHost(root);
        host.Settings.Ui.TagsHeight = 600;
        var (window, vm, _) = await OpenAsync(host, 960, 600);
        var shown = Shown(window);
        Assert.True(shown < 600);

        Named<GridSplitter>(window, "TagsSplit").Focus(NavigationMethod.Tab);
        Press(window, Key.Up, PhysicalKey.ArrowUp);

        Assert.Equal(600, vm.TagsHeight);
        Assert.Equal(600, host.Settings.Ui.TagsHeight);
        Assert.Equal(shown, Shown(window), 1.0);
        window.Close();
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task The_heading_folds_the_tags_away_and_gives_the_room_back(bool folders) => Ui(async () =>
    {
        Library();
        var host = new FakeHost(root);
        host.Settings.Ui.TagsHeight = 180;
        host.Settings.Ui.FoldersView = folders;
        var (window, vm, _) = await OpenAsync(host);
        var list = Named<Control>(window, folders ? "Panes" : "RecordingsList");
        var before = list.Bounds.Height;
        var head = Named<Button>(window, "TagsHeader");
        Assert.Contains(head.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "40");

        head.Focus(NavigationMethod.Tab);
        Press(window, Key.Enter, PhysicalKey.Enter);

        Assert.False(Named<ScrollViewer>(window, "TagsScroll").IsEffectivelyVisible);
        Assert.False(Named<GridSplitter>(window, "TagsSplit").IsEffectivelyVisible);
        Assert.True(head.IsEffectivelyVisible);
        Assert.True(list.Bounds.Height > before + 150, $"{before} -> {list.Bounds.Height}");
        Assert.True(host.Settings.Ui.TagsCollapsed);
        Assert.Equal(180, host.Settings.Ui.TagsHeight);
        window.Close();

        var (again, _, _) = await OpenAsync(host);
        Assert.False(Named<ScrollViewer>(again, "TagsScroll").IsEffectivelyVisible);
        var at = Middle(again, Named<Button>(again, "TagsHeader"));
        again.MouseDown(at, MouseButton.Left);
        again.MouseUp(at, MouseButton.Left);
        Run();

        Assert.Equal(180, Shown(again), 1.0);
        Assert.False(host.Settings.Ui.TagsCollapsed);
        Assert.Equal(180, host.Settings.Ui.TagsHeight);
        again.Close();
    });

    [Fact]
    public Task With_no_tags_there_is_neither_area_nor_divider() => Ui(async () =>
    {
        Library(tags: 0);
        var (window, _, _) = await OpenAsync();
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Control>(), c => c.Name is "TagsBlock" or "TagsSplit" && c.IsEffectivelyVisible);
        var list = Named<ListBox>(window, "RecordingsList");
        Assert.True(list.TranslatePoint(new Point(0, list.Bounds.Height), window)!.Value.Y >= window.ClientSize.Height - 1);
        window.Close();
    });
}
