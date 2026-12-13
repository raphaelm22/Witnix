using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Witnix.App.Localization;
using Witnix.App.ViewModels;
using Witnix.App.Views;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.App.Tests;

/// The "+" of the folders pane, the grip of the sidebar's dividers and what the counts count.
public class SidebarPolishTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("tt-polish-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static Task Ui(Func<Task> body) => UiSession.Instance.Dispatch(async () =>
    {
        await body();
        return true;
    }, TestContext.Current.CancellationToken);

    void Make(int day, string? folder = null, params string[] tags)
    {
        var started = new DateTime(2026, 9, day, 9, 0, 0);
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, RecordingFolder.NewName(started))).FullName);
        var meta = RecordingMetadata.Start(rec, started);
        meta.Stop(started.AddMinutes(30), 1800, new Dictionary<string, string>());
        meta.Tags = tags;
        if (folder is not null) meta.Node["folder"] = folder;
        rec.WriteMetadata(meta);
    }

    async Task<(MainWindow Window, MainViewModel Vm, FakeHost Host)> OpenAsync(string language = "pt-BR")
    {
        Tr.Instance.Use(language);
        var host = new FakeHost(root);
        host.Settings.Ui.FoldersView = true;
        var vm = new MainViewModel(host, a => Dispatcher.UIThread.Post(a), null);
        await vm.LoadAsync();
        var window = new MainWindow(vm) { Width = 1240, Height = 800 };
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

    static void Press(Window window, Key key, PhysicalKey physical)
    {
        window.KeyPress(key, RawInputModifiers.None, physical, null);
        if (window.IsVisible) window.KeyRelease(key, RawInputModifiers.None, physical, null);
        Run();
    }

    static Point Middle(Window window, Control control) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    static void Click(Window window, Control control)
    {
        var at = Middle(window, control);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Run();
    }

    static Window Ask(MainWindow window)
    {
        Click(window, Named<Button>(window, "NewFolderButton"));
        return Assert.Single(window.OwnedWindows);
    }

    static void Type(Window dialog, string text)
    {
        Named<TextBox>(dialog, "NewFolderName").Text = text;
        Run();
    }

    static IEnumerable<string> Folders(MainViewModel vm) => vm.TreeRows.OfType<FolderRow>().Select(f => f.Path.ToString());

    [Fact]
    public Task The_plus_makes_an_empty_folder_opens_the_way_to_it_and_leaves_the_pane_open() => Ui(async () =>
    {
        Make(1);
        var (window, vm, host) = await OpenAsync();
        var plus = Named<Button>(window, "NewFolderButton");
        Assert.Equal("Nova pasta", ToolTip.GetTip(plus));
        Assert.True(plus.Focusable);
        await vm.ToggleFoldersPaneCommand.ExecuteAsync(null);
        Run();

        var dialog = Ask(window);
        Assert.False(vm.FoldersPaneOpen); // the "+" is not the heading
        Type(dialog, "Clientes/Acme");
        Press(dialog, Key.Enter, PhysicalKey.Enter);

        Assert.Empty(window.OwnedWindows);
        Assert.Contains("create Clientes/Acme", host.Calls);
        Assert.True(vm.FoldersPaneOpen);
        Assert.Equal(["Clientes", "Clientes/Acme"], Folders(vm));
        Assert.Contains(vm.TreeRows, r => r is NoteRow); // the new one is open, and empty
        window.Close();
    });

    [Fact]
    public Task The_keyboard_reaches_the_plus_and_Escape_leaves_without_making_anything() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        Named<Button>(window, "NewFolderButton").Focus(NavigationMethod.Tab);
        Press(window, Key.Space, PhysicalKey.Space);
        var dialog = Assert.Single(window.OwnedWindows);
        Type(dialog, "Nada");

        Press(dialog, Key.Escape, PhysicalKey.Escape);

        Assert.Empty(window.OwnedWindows);
        Assert.DoesNotContain(host.Calls, c => c.StartsWith("create", StringComparison.Ordinal));
        Assert.True(vm.FoldersPaneOpen);
        window.Close();
    });

    [Fact]
    public Task A_folder_that_exists_is_reused_and_shown() => Ui(async () =>
    {
        Make(1, "Clientes/Acme");
        var (window, vm, host) = await OpenAsync();
        vm.ToggleFolderCommand.Execute(vm.TreeRows.OfType<FolderRow>().First()); // closed again
        Run();

        var dialog = Ask(window);
        Type(dialog, "clientes/acme");
        Click(dialog, Named<Button>(dialog, "CreateFolderButton"));

        Assert.Contains("create Clientes/Acme", host.Calls);
        Assert.Equal(["Clientes", "Clientes/Acme"], Folders(vm));
        window.Close();
    });

    [Theory]
    [InlineData("a\\b")]
    [InlineData("a/b/c/d")]
    public Task A_name_that_breaks_a_rule_is_said_and_cannot_be_made(string typed) => Ui(async () =>
    {
        var (window, _, host) = await OpenAsync();
        var dialog = Ask(window);
        Type(dialog, typed);

        Assert.Equal(Tr.Get("folder.invalid"), Named<TextBlock>(dialog, "NewFolderError").Text);
        Assert.False(Named<Button>(dialog, "CreateFolderButton").IsEffectivelyEnabled);
        Press(dialog, Key.Enter, PhysicalKey.Enter);
        Assert.Single(window.OwnedWindows);
        Assert.DoesNotContain(host.Calls, c => c.StartsWith("create", StringComparison.Ordinal));
        dialog.Close();
        window.Close();
    });

    [Fact]
    public Task A_list_that_cannot_be_written_is_said_and_what_was_typed_stays() => Ui(async () =>
    {
        var (window, _, host) = await OpenAsync();
        host.FolderError = new IOException("folders.json is in use");
        var dialog = Ask(window);
        Type(dialog, "Clientes");

        Press(dialog, Key.Enter, PhysicalKey.Enter);

        Assert.Single(window.OwnedWindows);
        Assert.Equal("Clientes", Named<TextBox>(dialog, "NewFolderName").Text);
        Assert.Contains("folders.json is in use", Named<TextBlock>(dialog, "NewFolderError").Text);
        dialog.Close();
        window.Close();
    });

    [Theory]
    [InlineData("pt-BR", "arraste")]
    [InlineData("en", "drag")]
    public Task With_no_folders_the_pane_points_at_the_plus_and_dragging(string language, string drag) => Ui(async () =>
    {
        var (window, _, _) = await OpenAsync(language);
        var text = Tr.Get("folder.hero.text");
        Assert.Contains("+", text);
        Assert.Contains(drag, text);
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == text && t.IsEffectivelyVisible);
        window.Close();
        Tr.Instance.Use("pt-BR");
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Putting_the_sidebar_back_keeps_the_default_also_where_it_does_not_fit(bool doubleClick) => Ui(async () =>
    {
        Make(1, null, "um");
        var (window, vm, host) = await OpenAsync();
        await vm.SaveSidebarWidthAsync(250);
        window.MinWidth = 0;
        window.Width = 760; // room for less than the default
        Run();
        var split = Named<GridSplitter>(window, "SidebarEdge");

        if (doubleClick)
        {
            var at = Middle(window, split);
            for (var i = 0; i < 2; i++)
            {
                window.MouseDown(at, MouseButton.Left);
                window.MouseUp(at, MouseButton.Left);
                Run();
            }
        }
        else
        {
            split.Focus(NavigationMethod.Tab);
            Press(window, Key.Enter, PhysicalKey.Enter);
        }

        Assert.True(window.FindControl<Grid>("Body")!.ColumnDefinitions[0].Width.Value < UiSettings.DefaultSidebarWidth);
        Assert.Equal(UiSettings.DefaultSidebarWidth, host.Settings.Ui.SidebarWidth);
        window.Close();
    });

    [Fact]
    public Task A_click_on_the_sidebar_edge_keeps_the_width_chosen_in_a_bigger_window() => Ui(async () =>
    {
        Make(1, null, "um");
        var (window, vm, host) = await OpenAsync();
        await vm.SaveSidebarWidthAsync(520);
        window.Width = 960;
        Run();
        var at = Middle(window, Named<GridSplitter>(window, "SidebarEdge"));

        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Run();

        Assert.Equal(520, host.Settings.Ui.SidebarWidth);
        window.Close();
    });

    [Fact]
    public Task A_drag_of_the_sidebar_edge_is_kept() => Ui(async () =>
    {
        Make(1, null, "um");
        var (window, _, host) = await OpenAsync();
        var at = Middle(window, Named<GridSplitter>(window, "SidebarEdge"));
        var to = at + new Point(60, 0);

        window.MouseDown(at, MouseButton.Left);
        window.MouseMove(to, RawInputModifiers.LeftMouseButton);
        Run();
        window.MouseUp(to, MouseButton.Left);
        Run();

        Assert.Equal(UiSettings.DefaultSidebarWidth + 60, host.Settings.Ui.SidebarWidth);
        window.Close();
    });

    [Fact]
    public Task The_sidebar_edge_leaves_the_scroll_bar_alone() => Ui(async () =>
    {
        for (var i = 1; i <= 25; i++) Make(i, null, "um");
        var (window, _, _) = await OpenAsync();
        var bar = Named<ListBox>(window, "LooseList").GetVisualDescendants().OfType<ScrollBar>()
            .Single(b => b.Orientation == Avalonia.Layout.Orientation.Vertical);
        var right = bar.TranslatePoint(new Point(bar.Bounds.Width, 0), window)!.Value.X;

        var left = Named<GridSplitter>(window, "SidebarEdge").TranslatePoint(default, window)!.Value.X;

        Assert.True(left >= right, $"edge from {left}, scroll bar to {right}");
        window.Close();
    });

    [Theory]
    [InlineData("PaneSplit", "SizeNorthSouth")]
    [InlineData("SidebarEdge", "SizeWestEast")]
    [InlineData("TagsSplit", "SizeNorthSouth")]
    public Task A_divider_shows_a_grip_under_the_pointer_and_with_the_keyboard(string name, string cursor) => Ui(async () =>
    {
        Make(1, null, "um");
        var (window, _, _) = await OpenAsync();
        var split = Named<GridSplitter>(window, name);
        var grip = Named<Border>(split, "grip");
        Assert.False(grip.IsVisible);
        Assert.NotNull(split.Cursor);
        Assert.Contains(cursor, split.Cursor.ToString());

        window.MouseMove(Middle(window, split));
        Run();
        Assert.True(grip.IsVisible);
        window.MouseMove(new Point(700, 400));
        Run();
        Assert.False(grip.IsVisible);

        split.Focus(NavigationMethod.Tab);
        Run();
        Assert.True(grip.IsVisible);
        window.Close();
    });

    [Fact]
    public Task A_menu_row_keeps_clear_of_both_sides_of_its_menu() => Ui(async () =>
    {
        Make(1, null, "um");
        var (window, _, _) = await OpenAsync();
        var row = window.GetVisualDescendants().OfType<Border>().First(b => b.ContextMenu is not null && b.IsEffectivelyVisible);
        var menu = row.ContextMenu!;
        menu.Open(row);
        Run();
        var item = menu.GetVisualDescendants().OfType<MenuItem>().First(i => i.IsEffectivelyVisible);
        var left = item.TranslatePoint(default, menu)!.Value.X;
        Assert.True(left >= 4, $"left {left}");
        Assert.True(menu.Bounds.Width - left - item.Bounds.Width >= 4, $"right {menu.Bounds.Width - left - item.Bounds.Width}");
        menu.Close();
        window.Close();
    });

    [Fact]
    public Task The_counts_say_what_they_count() => Ui(async () =>
    {
        Make(1, "Clientes/Acme", "um", "dois");
        Make(2, "Clientes");
        Make(3);
        var (window, vm, _) = await OpenAsync();
        object? Tip(string name) => ToolTip.GetTip(Named<TextBlock>(window, name));
        FolderRow Row(string folder) => vm.TreeRows.OfType<FolderRow>().Single(f => f.Name == folder);

        Assert.Equal("2 pastas", Tip("FolderCountText"));
        Assert.Equal("1 gravação sem pasta", Tip("LooseCountText"));
        Assert.Equal("2 tags", Tip("TagCountText"));
        Assert.Equal("2 gravações, incluindo as das subpastas", Row("Clientes").CountTip);
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => Equals(ToolTip.GetTip(t), Row("Clientes").CountTip));
        vm.ToggleFolderCommand.Execute(Row("Clientes"));
        Run();
        Assert.Equal("1 gravação", Row("Acme").CountTip);

        Tr.Instance.Use("en");
        Run();
        Assert.Equal("2 folders", Tip("FolderCountText"));
        Assert.Equal("1 recording without a folder", Tip("LooseCountText"));
        Assert.Equal("2 tags", Tip("TagCountText"));
        Assert.Equal("2 recordings, subfolders included", Row("Clientes").CountTip);
        Assert.Equal("1 recording", Row("Acme").CountTip);
        Tr.Instance.Use("pt-BR");
        window.Close();
    });
}
