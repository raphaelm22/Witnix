using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Witnix.App.Localization;
using Witnix.App.Theming;
using Witnix.App.ViewModels;
using Witnix.App.Views;
using Witnix.Contracts;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.App.Tests;

/// The recordings list: two lines a row, date groups that collapse, the row's menu.
public class SidebarListTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("tt-list-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static Task Ui(Func<Task> body) => UiSession.Instance.Dispatch(async () =>
    {
        await body();
        return true;
    }, TestContext.Current.CancellationToken);

    static void Run() => Dispatcher.UIThread.RunJobs();

    string Make(DateTime at, string? title, string[]? people = null, params string[] tags)
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, RecordingFolder.NewName(at))).FullName);
        var meta = RecordingMetadata.Start(rec, at);
        meta.Stop(at.AddMinutes(42), 42 * 60, new Dictionary<string, string>());
        meta.Name = title;
        meta.Tags = tags;
        rec.WriteMetadata(meta);
        if (people is not null) rec.WriteSpeakerNames(people.Select((p, i) => (p, i)).ToDictionary(x => $"SPEAKER_{x.i:00}", x => x.p));
        var t = Transcript.Create("pt", 60);
        t.Add(0.5, 6.0, "Bom dia.", "SPEAKER_00");
        rec.SaveTranscript(t);
        return rec.Directory;
    }

    static DateTime Today(int hour) => DateTime.Today.AddHours(hour);
    static DateTime LongAgo(int day) => new(2024, 3, day, 9, 30, 0);

    async Task<(MainViewModel Vm, FakeHost Host)> LoadAsync(FakeHost? host = null)
    {
        Tr.Instance.Use("pt-BR");
        host ??= new FakeHost(root);
        var vm = new MainViewModel(host, a => Dispatcher.UIThread.Post(a), new FakePlayer());
        await vm.LoadAsync();
        Run();
        return (vm, host);
    }

    async Task<(MainWindow Window, MainViewModel Vm, FakeHost Host)> OpenAsync()
    {
        var (vm, host) = await LoadAsync();
        var window = new MainWindow(vm);
        window.Show();
        Run();
        return (window, vm, host);
    }

    static string[] Shown(MainViewModel vm) => vm.Entries.Select(e => e is RecordingGroup g ? "# " + g.Title : ((RecordingItem)e).Title).ToArray();
    static RecordingGroup Group(MainViewModel vm, string title) => vm.Entries.OfType<RecordingGroup>().Single(g => g.Title == title);
    static RecordingItem Rec(MainViewModel vm, string title) => vm.Recordings.Single(r => r.Title == title);

    static ListBox List(Window w) => w.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "RecordingsList");
    static Border Row(Window w, RecordingItem item) => w.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("row") && b.DataContext == item);
    static Button Header(Window w, RecordingGroup group) => w.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("group") && b.DataContext == group);
    static object? Focused(Window w) => w.FocusManager?.GetFocusedElement();

    static void Key(Window window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        Run();
    }

    [Fact]
    public Task The_second_line_says_when_how_long_who_and_the_tags() => Ui(async () =>
    {
        Make(Today(0), "Named", ["Ana", "Bruno"], "produto", "clientes");
        Make(LongAgo(5), "Old");
        Make(LongAgo(4), null);
        var (vm, _) = await LoadAsync();

        var named = Rec(vm, "Named");
        Assert.Equal("00:00 · 42 min", named.Meta); // the heading names the day
        Assert.Equal(["Ana", "Bruno"], named.Voices.Select(v => v.Name));
        Assert.Equal([0, 1], named.Voices.Select(v => v.Color)); // the colors of the recording's page
        Assert.Equal("#produto #clientes", named.TagsText);
        foreach (var expected in new[] { "Named", "42 min", "Ana, Bruno", "#produto #clientes" }) Assert.Contains(expected, named.Tip);
        Assert.False(named.HasStatus);

        var old = Rec(vm, "Old");
        Assert.Equal("05/03 · 42 min", old.Meta);
        Assert.Empty(old.Voices);
        Assert.Equal("", old.TagsText);
        Assert.Equal("04/03 · 42 min", vm.Recordings.Single(r => r.Title.StartsWith("Gravação das")).Meta);
    });

    [Theory] // the list knows only the names, the page the whole transcript
    [InlineData("Remote", "You")]
    [InlineData("SPEAKER_00", "SPEAKER_03")]
    public Task A_persons_color_is_the_same_in_the_list_and_on_the_page(string unnamed, string named) => Ui(async () =>
    {
        var rec = new RecordingFolder(Make(Today(0), "A"));
        var t = Transcript.Create("pt", 60);
        t.Add(0.5, 6.0, "Bom dia.", unnamed);
        t.Add(6.5, 12.0, "Bom dia!", named);
        rec.SaveTranscript(t);
        rec.WriteSpeakerNames(new Dictionary<string, string> { [named] = "Ana" });
        var (vm, _) = await LoadAsync();

        var voice = Assert.Single(Rec(vm, "A").Voices);
        var speaker = vm.Selected!.Speakers.Single(s => s.Label == named);
        Assert.Same(Themes.SpeakerBrush(voice.Color), speaker.Color);
        Assert.Same(Themes.SpeakerAvatarBrush(voice.Color), speaker.AvatarColor);
    });

    [Fact]
    public Task A_status_is_shown_only_as_the_exception() => Ui(async () =>
    {
        var queued = Make(Today(0), "Queued");
        var silent = Make(LongAgo(5), "No text");
        File.Delete(new RecordingFolder(silent).PathOf(RecordingFolder.TranscriptFile));
        var (vm, host) = await LoadAsync();
        Assert.True(Rec(vm, "No text").NeedsText);
        Assert.Equal("Sem texto", Rec(vm, "No text").Status);

        host.Raise(host.State with { QueuedJobs = [queued] });
        Run();
        Assert.Equal("Na fila", Rec(vm, "Queued").Status);
        Assert.False(Rec(vm, "Queued").NeedsText);
    });

    [Fact]
    public Task A_date_group_collapses_and_stays_so_but_the_selected_recording_stays_in_sight() => Ui(async () =>
    {
        Make(Today(0), "A", tags: ["x"]);
        Make(LongAgo(5), "B", tags: ["x"]);
        Make(LongAgo(4), "C");
        var (vm, host) = await LoadAsync();
        const string Month = "Março de 2024";

        vm.ToggleGroupCommand.Execute(Group(vm, Month));
        Run();
        Assert.Equal(["# Hoje", "A", "# " + Month], Shown(vm));
        Assert.True(Group(vm, Month).IsCollapsed);
        Assert.Equal(2, Group(vm, Month).Count);

        // selected from elsewhere (a search result): it shows, alone
        vm.SelectedItem = Rec(vm, "C");
        Run();
        Assert.Equal(["# Hoje", "A", "# " + Month, "C"], Shown(vm));
        Assert.Same(Rec(vm, "C"), vm.SelectedItem);
        vm.SelectedItem = Rec(vm, "A");
        Run();
        Assert.Equal(["# Hoje", "A", "# " + Month], Shown(vm));

        // filter, language and reload keep it
        vm.TagFilters.Single(t => t.Name == "x").ToggleCommand.Execute(null);
        Run();
        Assert.Equal(1, Group(vm, Month).Count);
        vm.ShowAllCommand.Execute(null);
        Tr.Instance.Use("en");
        Run();
        Assert.True(Group(vm, "March 2024").IsCollapsed);
        Tr.Instance.Use("pt-BR");
        await vm.ReloadRecordingsAsync();
        Run();
        Assert.Equal(["# Hoje", "A", "# " + Month], Shown(vm));

        // every group collapsed: the selection is kept
        vm.ToggleGroupCommand.Execute(Group(vm, "Hoje"));
        Run();
        Assert.Equal(["# Hoje", "A", "# " + Month], Shown(vm));

        // a new recording in a collapsed group, as the Host starts one
        var at = Today(1);
        var live = Make(at, "New");
        host.Raise(host.State with { Recording = RecordingStatus.Recording, RecordingDirectory = live, RecordingStartedUtc = at.ToUniversalTime() });
        Run();
        Assert.Equal("New", vm.SelectedItem!.Title);
        Assert.Equal(["# Hoje", "New", "# " + Month], Shown(vm));

        vm.ToggleGroupCommand.Execute(Group(vm, Month));
        Run();
        Assert.Equal(["# Hoje", "New", "# " + Month, "B", "C"], Shown(vm));
    });

    [Fact]
    public Task Headings_are_reached_and_toggled_by_keyboard() => Ui(async () =>
    {
        Make(Today(0), "A");
        Make(LongAgo(5), "B");
        var (window, vm, _) = await OpenAsync();
        vm.SelectedItem = Rec(vm, "B");
        Run();
        Assert.True(List(window).ContainerFromItem(Rec(vm, "B"))!.Focus());

        Key(window, PhysicalKey.ArrowUp);
        var month = Group(vm, "Março de 2024");
        Assert.Same(Header(window, month), Focused(window));
        Assert.Equal("B", vm.SelectedItem!.Title);
        Key(window, PhysicalKey.ArrowUp);
        Assert.Equal("A", vm.SelectedItem!.Title);
        Key(window, PhysicalKey.ArrowDown);
        Assert.Same(Header(window, month), Focused(window));
        Key(window, PhysicalKey.Enter);
        Assert.True(month.IsCollapsed);
        Assert.Same(Header(window, month), Focused(window));
        Key(window, PhysicalKey.ArrowLeft);
        Assert.True(month.IsCollapsed);
        Key(window, PhysicalKey.ArrowRight);
        Assert.False(month.IsCollapsed);
        Key(window, PhysicalKey.Delete); // nothing to delete on a heading
        Assert.Empty(window.OwnedWindows);
        Key(window, PhysicalKey.ArrowDown);
        Assert.Equal("B", vm.SelectedItem!.Title);

        Header(window, month).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Run();
        Assert.True(month.IsCollapsed);
        window.Close();
    });

    [Fact]
    public Task A_heading_clicked_folds_and_never_takes_the_selection() => Ui(async () =>
    {
        Make(Today(0), "A");
        Make(LongAgo(5), "B");
        var (window, vm, _) = await OpenAsync();
        var month = Group(vm, "Março de 2024");
        void Click(MouseButton button)
        {
            var header = Header(window, month);
            var at = header.TranslatePoint(new Point(header.Bounds.Width / 2, header.Bounds.Height / 2), window)!.Value;
            window.MouseDown(at, button);
            window.MouseUp(at, button);
            Run();
        }

        Click(MouseButton.Left);
        Assert.True(month.IsCollapsed);
        Click(MouseButton.Left);
        Assert.False(month.IsCollapsed);
        Click(MouseButton.Right);
        Assert.Equal("A", vm.SelectedItem!.Title);
        Assert.Equal([Rec(vm, "A")], List(window).SelectedItems!.Cast<object>());

        // the margin around the button is the heading's too
        var above = Header(window, month).TranslatePoint(new Point(40, -5), window)!.Value;
        foreach (var button in new[] { MouseButton.Left, MouseButton.Right })
        {
            window.MouseDown(above, button);
            window.MouseUp(above, button);
            Run();
            Assert.Equal([Rec(vm, "A")], List(window).SelectedItems!.Cast<object>());
        }
        Assert.False(month.IsCollapsed);
        window.Close();
    });

    [Fact]
    public Task The_rows_menu_renames_and_opens_by_keyboard() => Ui(async () =>
    {
        Make(Today(0), "A");
        var (window, vm, _) = await OpenAsync();
        var menu = Row(window, vm.SelectedItem!).ContextMenu!;
        var headers = menu.Items.OfType<MenuItem>().Select(i => (string)i.Header!).ToList();
        Assert.Contains("Renomear", headers);
        foreach (var gone in new[] { "recording.find", "recording.undo", "recording.redo" }) Assert.DoesNotContain(Tr.Get(gone), headers);

        TextBox? Title() => Focused(window) as TextBox is { } box && box.Classes.Contains("title") ? box : null;

        List(window).ContainerFromItem(vm.SelectedItem!)!.Focus();
        Key(window, PhysicalKey.F2);
        Assert.Equal("A", Title()?.SelectedText);

        List(window).ContainerFromItem(vm.SelectedItem!)!.Focus();
        menu.Items.OfType<MenuItem>().Single(i => (string)i.Header! == "Renomear").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Run();
        Assert.Equal("A", Title()?.SelectedText);

        List(window).ContainerFromItem(vm.SelectedItem!)!.Focus();
        Key(window, PhysicalKey.ContextMenu);
        Assert.True(menu.IsOpen);
        menu.Close();
        Run();

        var more = Row(window, vm.SelectedItem!).GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("more"));
        more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Run();
        Assert.True(menu.IsOpen);
        menu.Close();
        window.Close();
    });

    [Fact]
    public Task The_sidebar_starts_at_320_and_keeps_a_width_the_user_chose() => Ui(async () =>
    {
        var (vm, host) = await LoadAsync();
        Assert.Equal(320, vm.SidebarWidth);
        host.Settings.Ui.SidebarWidth = 280; // saved as the old default: never chosen
        Assert.Equal(320, (await LoadAsync(host)).Vm.SidebarWidth);
        host.Settings.Ui.SidebarWidth = 300;
        Assert.Equal(300, (await LoadAsync(host)).Vm.SidebarWidth);
    });

    [Fact]
    public void Many_participants_are_cut_with_a_count() => Assert.Equal(
        [(3, 0), (4, 0), (4, 3)],
        new[] { 3, 4, 7 }.Select(n => AvatarStack.Fit(n)));

    [Fact] // a narrow row: only whole circles, the count taking the last one
    public void Avatars_that_do_not_fit_are_counted() => Assert.Equal(
        [(3, 0), (2, 2), (0, 7), (0, 0)],
        new[] { (3, 3), (4, 3), (7, 1), (7, 0) }.Select(c => AvatarStack.Fit(c.Item1, c.Item2)));
}
