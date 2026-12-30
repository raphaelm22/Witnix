using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Witnix.Contracts;
using Witnix.App.Localization;
using Witnix.App.ViewModels;
using Witnix.App.Views;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.App.Tests;

/// The window's keys, menus and boxes, whichever part of the window they are in.
public class MainWindowPartsTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("tt-ui-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static Task Ui(Func<Task> body) => UiSession.Instance.Dispatch(async () =>
    {
        await body();
        return true;
    }, TestContext.Current.CancellationToken);

    void MakeRecording(string name, DateTime started, string title)
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, name)).FullName);
        var meta = RecordingMetadata.Start(rec, started);
        meta.Stop(started.AddMinutes(42), 42 * 60, new Dictionary<string, string>());
        meta.Name = title;
        rec.WriteMetadata(meta);
        File.WriteAllBytes(rec.PathOf("combined_audio.wav"), Silence()); // WAV audio: it can be continued
        var t = Transcript.Create("pt", 60);
        t.Add(0.5, 6.0, "Bom dia, pessoal.", "SPEAKER_00");
        t.Add(6.5, 12.0, "Bom dia! Subi o PR ontem.", "SPEAKER_01");
        rec.SaveTranscript(t);
    }

    /// A tenth of a second of silence.
    static byte[] Silence()
    {
        var bytes = new MemoryStream();
        using var w = new BinaryWriter(bytes);
        w.Write("RIFF"u8);
        w.Write(36 + 3200);
        w.Write("WAVEfmt "u8);
        w.Write(16);
        w.Write((short)1);
        w.Write((short)1);
        w.Write(16000);
        w.Write(32000);
        w.Write((short)2);
        w.Write((short)16);
        w.Write("data"u8);
        w.Write(3200);
        w.Write(new byte[3200]);
        return bytes.ToArray();
    }

    async Task<(MainWindow Window, MainViewModel Vm, FakeHost Host)> OpenAsync()
    {
        MakeRecording("recording_20261021_090000", new DateTime(2026, 10, 21, 9, 0, 0), "Retro");
        MakeRecording("recording_20261023_100000", new DateTime(2026, 10, 23, 10, 0, 0), "Daily");
        Tr.Instance.Use("pt-BR");
        var host = new FakeHost(root);
        var vm = new MainViewModel(host, a => Dispatcher.UIThread.Post(a), new FakePlayer());
        await vm.LoadAsync();
        var window = new MainWindow(vm);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, vm, host);
    }

    static T Find<T>(Window window, Func<T, bool> which) where T : Control =>
        window.GetVisualDescendants().OfType<T>().First(which);

    static TextBox Title(Window w) => Find<TextBox>(w, b => b.Classes.Contains("title"));
    static ListBox List(Window w) => Find<ListBox>(w, l => l.Name == "RecordingsList");
    static void FocusRow(Window w) => Assert.True(List(w).ContainerFromItem(List(w).SelectedItem!)!.Focus());

    static void Key(Window window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    static object? Focused(Window w) => w.FocusManager?.GetFocusedElement();

    static void CloseDialogs(Window window)
    {
        foreach (var dialog in window.OwnedWindows.ToList()) dialog.Close(false);
        Dispatcher.UIThread.RunJobs();
    }

    static void Click(MenuItem item)
    {
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    static MenuItem Item(IEnumerable<object?> items, string key) =>
        items.OfType<MenuItem>().Single(i => i.Header as string == Tr.Get(key));

    [Fact]
    public Task The_windows_shortcuts_work_from_the_list_and_from_the_header() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        var rec = vm.Selected!;

        Assert.True(Title(window).Focus());
        Key(window, PhysicalKey.K, RawInputModifiers.Control);
        Assert.Equal("SearchBox", (Focused(window) as TextBox)?.Name);

        FocusRow(window);
        Key(window, PhysicalKey.F, RawInputModifiers.Control);
        Assert.True(rec.FindVisible);
        Assert.Equal("FindBox", (Focused(window) as TextBox)?.Name);

        rec.FindText = "bom dia";
        rec.ReplaceText = "Olá";
        await rec.ReplaceAllCommand.ExecuteAsync(null);
        Assert.True(Title(window).Focus()); // a text box has its own undo
        Key(window, PhysicalKey.Z, RawInputModifiers.Control);
        Assert.DoesNotContain(host.Calls, c => c.StartsWith("edit "));
        FocusRow(window);
        Key(window, PhysicalKey.Z, RawInputModifiers.Control);
        Assert.StartsWith("Bom dia! Subi", rec.Segments[1].Text);
        Key(window, PhysicalKey.Y, RawInputModifiers.Control);
        Assert.StartsWith("Olá! Subi", rec.Segments[1].Text);

        Assert.True(Title(window).Focus());
        Key(window, PhysicalKey.Delete);
        Assert.Empty(window.OwnedWindows);
        FocusRow(window);
        Key(window, PhysicalKey.Delete);
        Assert.IsType<ConfirmWindow>(Assert.Single(window.OwnedWindows));
        CloseDialogs(window);
        window.Close();
    });

    [Fact]
    public Task The_menu_of_a_row_acts_on_the_selected_recording() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        var row = Find<Border>(window, b => b.Classes.Contains("row") && b.DataContext == vm.SelectedItem);
        var menu = row.ContextMenu!;
        void Open()
        {
            row.RaiseEvent(new ContextRequestedEventArgs()); // as the right click does: Opening runs
            Dispatcher.UIThread.RunJobs();
        }

        Open();
        Assert.All(menu.Items.OfType<MenuItem>(), i => Assert.True(i.IsEnabled));
        menu.Close();

        var rec = vm.Selected!;
        Click(Item(menu.Items, "recording.copy_path"));
        Assert.Equal(rec.Folder.Directory, await window.Clipboard!.TryGetTextAsync());

        Click(Item(menu.Items, "recording.reprocess"));
        Assert.Equal("enqueue recording_20261023_100000", host.Calls[^1]);

        List(window).SelectedItems!.Add(vm.Recordings[1]); // several: only what works on all of them
        Open();
        Assert.Equal([Tr.Format("batch.menu.move", 2), Tr.Format("batch.menu.delete", 2)], menu.Items.OfType<MenuItem>().Where(i => i.IsEnabled).Select(i => (string)i.Header!));
        menu.Close();

        Click(menu.Items.OfType<MenuItem>().Single(i => i.Name == "MenuDelete")); // its text counts them now
        var confirm = Assert.IsType<ConfirmWindow>(Assert.Single(window.OwnedWindows));
        confirm.Close(true);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("delete", host.Calls[^1]);
        window.Close();
    });

    [Fact]
    public Task The_headers_menu_boxes_and_buttons_act_on_the_recording() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        var rec = vm.Selected!;

        Title(window).Focus();
        Title(window).Text = "Daily de sexta";
        Dispatcher.UIThread.RunJobs();
        Assert.True(Find<TextBox>(window, b => b.Name == "SearchBox").Focus()); // leaving the box saves
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("rename Daily de sexta", host.Calls[^1]);

        var tag = Find<AutoCompleteBox>(window, b => b.Classes.Contains("newtag"));
        tag.GetVisualDescendants().OfType<TextBox>().First().Focus();
        tag.Text = "Sprint";
        Dispatcher.UIThread.RunJobs();
        Key(window, PhysicalKey.Enter);
        Assert.Equal("tags Sprint", host.Calls[^1]);

        var more = Find<Button>(window, b => b.Flyout is MenuFlyout);
        more.Flyout!.ShowAt(more);
        Dispatcher.UIThread.RunJobs();
        var items = ((MenuFlyout)more.Flyout).Items;
        Click(Item(items, "recording.copy_path"));
        Assert.Equal(rec.Folder.Directory, await window.Clipboard!.TryGetTextAsync());
        Click(Item(items, "recording.reprocess"));
        Assert.Equal("enqueue recording_20261023_100000", host.Calls[^1]);
        Click(Item(items, "recording.delete"));
        Assert.IsType<ConfirmWindow>(Assert.Single(window.OwnedWindows));
        CloseDialogs(window);
        more.Flyout.Hide();

        Find<Button>(window, b => b.IsEffectivelyVisible && b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == Tr.Get("recording.continue")))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.EndsWith("continue recording_20261023_100000", host.Calls.Last(c => c.StartsWith("start ")));
        window.Close();
    });

    static void Transcribed(RecordingViewModel rec, TranscriptionEngine engine)
    {
        var metadata = rec.Folder.LoadMetadata()!;
        metadata.TranscribedWith = engine;
        rec.Folder.WriteMetadata(metadata);
        rec.Reload();
        Dispatcher.UIThread.RunJobs();
    }

    [Theory]
    [InlineData(false, "Transcrever de novo com melhor qualidade (download de 1,5 GB)")]
    [InlineData(true, "Transcrever de novo com melhor qualidade")]
    public Task A_text_made_by_the_light_mode_can_be_made_again_in_the_best_quality(bool modelOnDisk, string text) => Ui(async () =>
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("pt-BR");
        var (window, vm, host) = await OpenAsync();
        host.Models = new([new("whisper", modelOnDisk, 1_500_000_000, false), new("vad", true, 1_000_000, false), new("segmentation", false, 6_000_000, false)]);
        var rec = vm.Selected!;
        var row = Find<Border>(window, b => b.Classes.Contains("row") && b.DataContext == vm.SelectedItem);
        var menu = row.ContextMenu!;
        var more = Find<Button>(window, b => b.Flyout is MenuFlyout);
        var header = ((MenuFlyout)more.Flyout!).Items;
        MenuItem Best(Avalonia.Controls.ItemCollection items) => items.OfType<MenuItem>().Single(i => i.Name is "MenuBest" or "MenuReprocessBest");
        void OpenRow()
        {
            row.RaiseEvent(new ContextRequestedEventArgs());
            Dispatcher.UIThread.RunJobs();
        }
        void OpenHeader()
        {
            more.Flyout!.ShowAt(more);
            Dispatcher.UIThread.RunJobs();
        }

        // a text of Whisper's has nothing better to be made with
        OpenRow();
        Assert.False(Best(menu.Items).IsVisible);
        menu.Close();
        OpenHeader();
        Assert.False(Best(header).IsVisible);
        more.Flyout!.Hide();

        Transcribed(rec, TranscriptionEngine.Light);
        OpenHeader();
        Assert.True(Best(header).IsVisible);
        Assert.Equal(text, Best(header).Header);
        Click(Best(header));
        Assert.Equal("enqueue recording_20261023_100000 best", host.Calls[^1]);
        more.Flyout!.Hide();

        OpenRow();
        Assert.True(Best(menu.Items).IsVisible && Best(menu.Items).IsEnabled);
        Assert.Equal(text, Best(menu.Items).Header);
        host.Calls.Clear();
        Click(Best(menu.Items));
        Assert.Equal(["enqueue recording_20261023_100000 best"], host.Calls);
        menu.Close();

        List(window).SelectedItems!.Add(vm.Recordings[1]); // several: it is about one
        OpenRow();
        Assert.False(Best(menu.Items).IsVisible);
        menu.Close();
        window.Close();
        System.Globalization.CultureInfo.CurrentCulture = culture;
    });

    [Fact]
    public Task The_best_quality_waits_while_its_recording_is_being_transcribed() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        var rec = vm.Selected!;
        var row = Find<Border>(window, b => b.Classes.Contains("row") && b.DataContext == vm.SelectedItem);
        var menu = row.ContextMenu!;
        var more = Find<Button>(window, b => b.Flyout is MenuFlyout);
        var header = ((MenuFlyout)more.Flyout!).Items;
        MenuItem Best(Avalonia.Controls.ItemCollection items) => items.OfType<MenuItem>().Single(i => i.Name is "MenuBest" or "MenuReprocessBest");
        void Check(bool enabled, string tip)
        {
            more.Flyout!.ShowAt(more);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal((enabled, tip), (Best(header).IsEnabled, (string)ToolTip.GetTip(Best(header))!));
            Assert.True(ToolTip.GetShowOnDisabled(Best(header)));
            more.Flyout!.Hide();
            row.RaiseEvent(new ContextRequestedEventArgs());
            Dispatcher.UIThread.RunJobs();
            Assert.Equal((enabled, tip), (Best(menu.Items).IsEnabled, (string)ToolTip.GetTip(Best(menu.Items))!));
            Assert.True(ToolTip.GetShowOnDisabled(Best(menu.Items)));
            menu.Close();
        }

        // nothing to ask the Worker for a text that cannot be made again
        more.Flyout!.ShowAt(more);
        Dispatcher.UIThread.RunJobs();
        more.Flyout.Hide();
        Assert.Equal(0, host.BestAsked);

        Transcribed(rec, TranscriptionEngine.Light);
        var dir = rec.Folder.Directory;
        host.Raise(host.State with { CurrentJob = new JobState(dir, JobStages.Transcribing, 0, 0, null), QueuedJobs = [dir] });
        Dispatcher.UIThread.RunJobs();
        Check(false, Tr.Get("recording.reprocess_best.running"));
        Assert.Equal(0, host.BestAsked);

        // only queued: the request still reaches its job
        host.Raise(host.State with { CurrentJob = null, QueuedJobs = [dir] });
        Dispatcher.UIThread.RunJobs();
        Check(true, Tr.Get("recording.reprocess_best.tip"));
        window.Close();
    });

    [Fact]
    public Task A_search_result_clicked_in_the_sidebar_opens_its_recording() => Ui(async () =>
    {
        var (window, vm, _) = await OpenAsync();
        vm.SelectedItem = vm.Recordings[1];
        vm.SearchText = "subi";
        await vm.SearchCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        var results = Find<ListBox>(window, l => l.Name == "ResultsList");
        Dispatcher.UIThread.RunJobs();
        results.GetVisualDescendants().OfType<Button>()
            .First(b => b.DataContext is SearchGroup { RecordingTitle: "Daily" })
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Daily", vm.SelectedItem!.Title);
        window.Close();
    });
}
