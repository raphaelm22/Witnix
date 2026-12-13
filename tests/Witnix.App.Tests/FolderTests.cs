using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Witnix.App.Localization;
using Witnix.App.ViewModels;
using Witnix.App.Views;
using Witnix.Core.Recordings;

namespace Witnix.App.Tests;

/// "Move to…": virtual folders from the row's menu and the header, with a notice to undo.
public class FolderTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("tt-folder-ui-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static Task Ui(Func<Task> body) => UiSession.Instance.Dispatch(async () =>
    {
        await body();
        return true;
    }, TestContext.Current.CancellationToken);

    string Make(string name, DateTime started, string title, string? folder = null)
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, name)).FullName);
        var meta = RecordingMetadata.Start(rec, started);
        meta.Stop(started.AddMinutes(30), 1800, new Dictionary<string, string>());
        meta.Name = title;
        if (folder is not null) meta.Node["folder"] = folder;
        rec.WriteMetadata(meta);
        return rec.Directory;
    }

    async Task<(MainWindow Window, MainViewModel Vm, FakeHost Host)> OpenAsync()
    {
        Make("recording_20261021_090000", new DateTime(2026, 10, 21, 9, 0, 0), "Alinhamento", "Clientes/Acme");
        Make("recording_20261023_100000", new DateTime(2026, 10, 23, 10, 0, 0), "Daily do time");
        Tr.Instance.Use("pt-BR");
        var host = new FakeHost(root);
        var vm = new MainViewModel(host, a => Dispatcher.UIThread.Post(a), null);
        await vm.LoadAsync();
        var window = new MainWindow(vm) { Width = 1240, Height = 800 };
        window.Show();
        Run();
        return (window, vm, host);
    }

    static void Run()
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    static T Named<T>(Visual root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        button.Command?.Execute(button.CommandParameter);
        Run();
    }

    static void Press(Window window, Key key, PhysicalKey physical)
    {
        window.KeyPress(key, RawInputModifiers.None, physical, null);
        if (window.IsVisible) window.KeyRelease(key, RawInputModifiers.None, physical, null); // Enter and Escape close it
        Run();
    }

    static FolderPath Folder(string text) => FolderPath.TryCreate(text)!;

    [Fact]
    public Task The_header_says_the_folder_and_follows_a_change() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        var button = Named<Button>(window, "FolderButton");
        Assert.Equal("Sem pasta", vm.SelectedItem!.FolderText);
        Assert.True(button.IsEffectivelyVisible);

        await host.MoveToFolderAsync([vm.SelectedItem.Directory], "Produto/Roadmap", TestContext.Current.CancellationToken);
        Run();

        Assert.Equal("Produto › Roadmap", vm.SelectedItem.FolderText);
        Assert.Contains(button.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Produto › Roadmap");
        window.Close();
    });

    [Fact]
    public Task A_recording_whose_metadata_was_never_read_is_not_said_to_have_no_folder() => Ui(async () =>
    {
        var held = Make("recording_20261024_100000", new DateTime(2026, 10, 24, 10, 0, 0), "Presa", "Clientes");
        using var hold = new FileStream(Path.Combine(held, RecordingFolder.MetadataFile), FileMode.Open, FileAccess.Read, FileShare.None);
        var (window, vm, _) = await OpenAsync();
        vm.SelectedItem = vm.Recordings.Single(r => r.Directory == held);
        Run();

        Assert.Equal("", vm.SelectedItem.FolderText);
        Assert.False(Named<Button>(window, "FolderButton").IsEffectivelyVisible);
        window.Close();
    });

    [Fact]
    public Task The_folders_are_the_listed_ones_and_the_ones_in_use_and_a_held_list_keeps_what_was_read() => Ui(async () =>
    {
        var list = Path.Combine(root, FolderList.FileName);
        File.WriteAllText(list, """{"folders":["Vazia"]}""");
        var (window, vm, _) = await OpenAsync();
        Assert.Equal(["Clientes", "Clientes/Acme", "Vazia"], vm.Folders().Select(f => f.ToString()));

        using (new FileStream(list, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal(["Clientes", "Clientes/Acme", "Vazia"], vm.Folders().Select(f => f.ToString()));

        File.Delete(list);
        Assert.Equal(["Clientes", "Clientes/Acme"], vm.Folders().Select(f => f.ToString()));
        window.Close();
    });

    [Fact]
    public Task A_move_shows_a_notice_that_undoes_it() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        var item = vm.SelectedItem!;

        await vm.MoveAsync([item], Folder("Clientes/Acme"));
        Run();

        Assert.Contains("move Clientes/Acme recording_20261023_100000", host.Calls);
        Assert.Equal("1 gravação movida para Acme", vm.MoveNotice);
        Click(Named<Button>(window, "UndoMoveButton"));
        Assert.Contains("undo Clientes/Acme", host.Calls);
        Assert.Null(vm.MoveNotice);
        Assert.Equal("Sem pasta", item.FolderText);
        window.Close();
    });

    [Fact]
    public Task Several_recordings_move_together_and_what_could_not_is_said() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        await vm.MoveAsync([.. vm.Recordings], null);
        Run();
        Assert.Equal("2 gravações movidas para Sem pasta", vm.MoveNotice);
        Assert.Null(vm.Error);

        host.MoveFails = 1;
        await vm.MoveAsync([.. vm.Recordings], Folder("Um"));
        Run();
        Assert.Equal("1 gravação movida para Um", vm.MoveNotice);
        Assert.StartsWith("1 gravação não pôde ser movida", vm.Error);

        host.MoveError = new IOException("boom");
        await vm.MoveAsync([.. vm.Recordings], Folder("Dois"));
        Assert.Contains("boom", vm.Error);
        window.Close();
    });

    [Fact]
    public Task The_header_opens_move_to_and_a_typed_name_makes_the_folder() => Ui(async () =>
    {
        var (window, _, host) = await OpenAsync();
        Click(Named<Button>(window, "FolderButton"));
        var dialog = Assert.IsType<MoveWindow>(Assert.Single(window.OwnedWindows));
        var box = Named<TextBox>(dialog, "FolderQuery");
        Assert.True(box.IsFocused);

        dialog.KeyTextInput("Produto/Novo");
        Run();
        Press(dialog, Key.Enter, PhysicalKey.Enter);

        Assert.Empty(window.OwnedWindows);
        Assert.Contains("move Produto/Novo recording_20261023_100000", host.Calls);
        window.Close();
    });

    [Fact]
    public Task Escape_leaves_move_to_without_moving() => Ui(async () =>
    {
        var (window, _, host) = await OpenAsync();
        Click(Named<Button>(window, "FolderButton"));
        Press((Window)window.OwnedWindows.Single(), Key.Escape, PhysicalKey.Escape);

        Assert.Empty(window.OwnedWindows);
        Assert.DoesNotContain(host.Calls, c => c.StartsWith("move", StringComparison.Ordinal));
        window.Close();
    });

    [Fact]
    public Task The_arrows_choose_a_folder_and_a_click_does_too() => Ui(async () =>
    {
        var (window, _, host) = await OpenAsync();
        Click(Named<Button>(window, "FolderButton"));
        var dialog = (Window)window.OwnedWindows.Single();
        // Sem pasta, Clientes, Acme
        Press(dialog, Key.Down, PhysicalKey.ArrowDown);
        Press(dialog, Key.Down, PhysicalKey.ArrowDown);
        Press(dialog, Key.Down, PhysicalKey.ArrowDown);
        Press(dialog, Key.Up, PhysicalKey.ArrowUp);
        Press(dialog, Key.Enter, PhysicalKey.Enter);

        Assert.Contains("move Clientes recording_20261023_100000", host.Calls);
        window.Close();
    });

    [Fact]
    public Task The_row_menu_moves_every_selected_recording() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        var list = Named<ListBox>(window, "RecordingsList");
        list.SelectedItems!.Clear();
        foreach (var r in vm.Recordings) list.SelectedItems.Add(r);
        Run();
        var row = list.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("row"));
        row.ContextMenu!.Open(row);
        Run();
        var move = row.ContextMenu.Items.OfType<MenuItem>().Single(i => (string?)i.Header == "Mover para…");
        Assert.True(move.IsEnabled);

        move.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        row.ContextMenu.Close();
        Run();
        var dialog = (Window)window.OwnedWindows.Single();
        Assert.Equal("Mover 2 gravações para", Named<TextBlock>(dialog, "MoveTitle").Text);
        Press(dialog, Key.Enter, PhysicalKey.Enter); // "Sem pasta", the first

        Assert.Contains(host.Calls, c => c.StartsWith("move - ", StringComparison.Ordinal) && c.Contains(',', StringComparison.Ordinal));
        window.Close();
    });

    static string[] Labels(MoveViewModel vm) => vm.Options.Select(o => o.Label).ToArray();

    static MoveViewModel Dialog()
    {
        Tr.Instance.Use("pt-BR");
        return new MoveViewModel(FolderPath.Union([Folder("Clientes/Ágil"), Folder("Produto")], []), 1);
    }

    [Fact]
    public Task Move_to_lists_no_folder_and_the_tree_and_filters_ignoring_case_and_accents() => Ui(() =>
    {
        var vm = Dialog();
        Assert.Equal("Mover 1 gravação para", vm.Title);
        Assert.Equal(["Sem pasta", "Clientes", "Ágil", "Produto"], Labels(vm));
        Assert.Equal(1, vm.Options[2].Depth);

        vm.Query = "agil";
        Assert.Equal(["Ágil", "Criar pasta “agil” e mover"], Labels(vm));
        Assert.Equal("Clientes", vm.Options[0].Context);
        Assert.Equal("Clientes/Ágil", vm.Selected!.Destination!.ToString());
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData("pt-BR", "Pasta")]
    [InlineData("pt-BR", "a")]
    [InlineData("pt-BR", "Sem")]
    [InlineData("pt-BR", "Sem pasta")]
    [InlineData("en", "folder")]
    public Task Typed_text_never_leaves_no_folder_as_what_Enter_takes(string language, string typed) => Ui(() =>
    {
        Tr.Instance.Use(language);
        try
        {
            var vm = new MoveViewModel([Folder("Zeta")], 1) { Query = typed };
            Assert.True(vm.Options[0].IsNone); // still there to be chosen
            Assert.NotNull(vm.Selected?.Destination);
        }
        finally
        {
            Tr.Instance.Use("pt-BR");
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_time_of_an_older_notice_does_not_dismiss_a_newer_one() => Ui(async () =>
    {
        Make("recording_20261023_100000", new DateTime(2026, 10, 23, 10, 0, 0), "Daily");
        Tr.Instance.Use("pt-BR");
        var posted = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        var vm = new MainViewModel(new FakeHost(root), posted.Enqueue, null);
        await vm.LoadAsync();

        vm.NoticeTime = TimeSpan.FromMilliseconds(10);
        await vm.MoveAsync([.. vm.Recordings], Folder("Um"));
        await Task.Delay(500, TestContext.Current.CancellationToken); // its time is up, not yet run on the UI thread
        vm.NoticeTime = TimeSpan.FromMinutes(1);
        await vm.MoveAsync([.. vm.Recordings], Folder("Dois"));
        while (posted.TryDequeue(out var run)) run();

        Assert.Equal("1 gravação movida para Dois", vm.MoveNotice);
    });

    [Fact]
    public Task A_name_that_is_there_is_reused_and_a_wrong_one_is_explained_and_kept() => Ui(() =>
    {
        var vm = Dialog();
        vm.Query = "clientes/ágil";
        Assert.Equal(["Ágil"], Labels(vm));
        Assert.Null(vm.Hint);

        vm.Query = "clientes/Nova";
        Assert.Equal("Clientes/Nova", vm.Selected!.Destination!.ToString());
        Assert.True(vm.Selected.IsCreate);

        foreach (var wrong in new[] { @"a\b", "a/b/c/d" })
        {
            vm.Query = wrong;
            Assert.Empty(vm.Options);
            Assert.Null(vm.Selected);
            Assert.NotNull(vm.Hint);
            Assert.Equal(wrong, vm.Query);
        }
        return Task.CompletedTask;
    });
}
