using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Witnix.App.Localization;
using Witnix.App.ViewModels;
using Witnix.App.Views;
using Witnix.Contracts;
using Witnix.Core.Integrations;
using Witnix.Core.Settings;

namespace Witnix.App.Tests;

/// What a screen reader is told of each control: a button that is only an icon has to say what it
/// does, and a row of a list what is on it, not the name of its class.
public sealed class AccessibleNamesTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("tt-names-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(root, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static Task Ui(Func<Task> body) => UiSession.Instance.Dispatch(async () => { Tr.Instance.Use("pt-BR"); await body(); return true; },
        TestContext.Current.CancellationToken);

    static async Task SettleAsync()
    {
        for (var i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
        Dispatcher.UIThread.RunJobs();
    }

    static string? NameOf(Control control) => ControlAutomationPeer.CreatePeerForElement(control).GetName();

    /// The controls a person acts on whose name says nothing.
    static IEnumerable<string> Unnamed(string where, Visual top)
    {
        foreach (var c in top.GetSelfAndVisualDescendants().OfType<Control>())
        {
            if (c is not (Button or ComboBox or Slider or TextBox or ListBoxItem or MenuItem or ToggleSwitch or ProgressBar)) continue;
            // out of sight: what it shows was not filled in yet, but an icon says as little as when it is seen
            if (!c.IsEffectivelyVisible && (c is ProgressBar or ContentControl { Content: not Control } || c.IsSet(AutomationProperties.NameProperty))) continue;
            var peer = ControlAutomationPeer.CreatePeerForElement(c);
            if (!peer.IsControlElement()) continue;
            var name = peer.GetName();
            if (string.IsNullOrWhiteSpace(name) || name.StartsWith("Avalonia.", StringComparison.Ordinal)
                || name.StartsWith("Witnix.", StringComparison.Ordinal) || name.Contains(" { ", StringComparison.Ordinal))
                yield return $"{where}: {c.GetType().Name} {c.Name ?? c.TemplatedParent?.GetType().Name} [{string.Join(' ', c.Classes)}] of {c.DataContext?.GetType().Name} is \"{name?.Split('{')[0]}\"";
        }
    }

    static void AssertNamed(IEnumerable<string> unnamed)
    {
        var all = unnamed.Distinct().ToList();
        Assert.True(all.Count == 0, string.Join("\n", all));
    }

    async Task<(MainWindow Window, MainViewModel Vm, FakeHost Host)> OpenAsync()
    {
        ScreenshotData.Write(root, "pt-BR");
        var host = new FakeHost(root)
        {
            Devices = new([new("mic1", "Microfone do headset", true)], [new("out1", "Alto-falantes", true)]),
        };
        var vm = new MainViewModel(host, a => Dispatcher.UIThread.Post(a), new FakePlayer());
        await vm.LoadAsync();
        var window = new MainWindow(vm) { Width = 1440, Height = 900 };
        window.Show();
        await SettleAsync();
        return (window, vm, host);
    }

    static ListBoxItem Row(Window window, object item) => window.GetVisualDescendants().OfType<ListBoxItem>().Single(r => ReferenceEquals(r.DataContext, item) && r.IsEffectivelyVisible);

    [Fact]
    public Task Every_control_of_the_main_window_has_a_name() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        var unnamed = Unnamed("timeline", window).ToList();

        foreach (var button in window.GetVisualDescendants().OfType<Button>().Where(b => b.Flyout is Flyout && b.IsEffectivelyVisible).ToList())
        {
            button.Flyout!.ShowAt(button);
            await SettleAsync();
            unnamed.AddRange(Unnamed("flyout of " + NameOf(button), (Control)((Flyout)button.Flyout).Content!));
            button.Flyout.Hide();
        }

        vm.Selected!.ToggleFindCommand.Execute(null);
        vm.Error = vm.Warning = "x";
        await SettleAsync();
        unnamed.AddRange(Unnamed("find and banners", window));

        await vm.SetViewAsync(true);
        await SettleAsync();
        while (vm.TreeRows.OfType<FolderRow>().FirstOrDefault(f => f.IsCollapsed) is { } closed) vm.ToggleFolderCommand.Execute(closed);
        await SettleAsync();
        unnamed.AddRange(Unnamed("folders", window));
        await vm.SetViewAsync(false);

        vm.SearchText = "a";
        await vm.SearchCommand.ExecuteAsync(null);
        await SettleAsync();
        Assert.NotEmpty(vm.SearchResults);
        unnamed.AddRange(Unnamed("search", window));
        vm.ClearSearchCommand.Execute(null);

        var started = DateTime.Now.AddMinutes(-3);
        var live = ScreenshotData.StartLive(root, started, "Sync");
        host.Raise(host.State with { Recording = RecordingStatus.Recording, RecordingDirectory = live, RecordingStartedUtc = started.ToUniversalTime(), LiveTranscribing = true });
        host.RaiseLive(new LiveUpdate(live, 0, [new TranscriptSegment(2, 6, "Oi.")]));
        await SettleAsync();
        unnamed.AddRange(Unnamed("recording", window));

        AssertNamed(unnamed);
        window.Close();
    });

    [Fact]
    public Task Every_control_of_the_settings_has_a_name() => Ui(async () =>
    {
        var store = new FakeSettingsStore();
        var vm = new SettingsViewModel(store.Current.Clone(), hasToken: true, new McpIntegrationViewModel(McpClient.All(root, root), "witnix-mcp"), store, "1.0.0");
        var window = new SettingsWindow(vm) { Height = 860 };
        window.Show();
        var unnamed = new List<string>();
        foreach (var category in vm.Categories)
        {
            vm.Category = category;
            await SettleAsync();
            unnamed.AddRange(Unnamed(category.Key, window));
        }

        AssertNamed(unnamed);
        window.Close();
    });

    [Fact]
    public Task Every_control_of_the_guide_and_the_small_windows_has_a_name() => Ui(async () =>
    {
        var setup = new SetupViewModel(new FakeHost(root), new AppSettings(), a => a());
        await setup.LoadAsync();
        var unnamed = new List<string>();
        foreach (var window in new Window[]
                 {
                     new SetupWindow(setup), new AutoRecordWindow("x", () => { }, () => { }, () => { }), new PromptAskWindow(), new DiscardWindow("x"),
                     new MeetingEndWindow(), new MoveWindow(new MoveViewModel([], 1)), new NewFolderWindow(), new FloatingBarWindow(), new TagWindow([], ["a"]),
                 })
        {
            window.Show();
            await SettleAsync();
            unnamed.AddRange(Unnamed(window.GetType().Name, window));
            window.Close();
        }

        AssertNamed(unnamed);
    });

    [Fact]
    public Task A_row_says_what_is_on_it() => Ui(async () =>
    {
        var (window, vm, _) = await OpenAsync();

        var recording = vm.Entries.OfType<RecordingItem>().First(r => r.Participants.Count > 0 && r.Tags.Count > 0);
        var said = NameOf(Row(window, recording))!;
        Assert.StartsWith(recording.Title + ", " + recording.Meta, said);
        Assert.All([.. recording.Participants, recording.TagsText], part => Assert.Contains(part, said));

        var heading = vm.Entries.OfType<RecordingGroup>().First();
        Assert.Equal(heading.Title, NameOf(Row(window, heading)));

        var turn = vm.Selected!.Turns[0];
        Assert.Equal($"{turn.First.SpeakerName}, {turn.First.Time}: {string.Join(' ', turn.Segments.Select(s => s.Text))}", NameOf(Row(window, turn)));
        window.Close();
    });

    [Fact]
    public Task A_thing_found_is_said_with_its_words() => Ui(async () =>
    {
        var (window, vm, _) = await OpenAsync();
        vm.SearchText = "checkout";
        await vm.SearchCommand.ExecuteAsync(null);
        await SettleAsync();

        var group = vm.SearchResults.First(g => g.Hits.Count > 0);
        var buttons = Row(window, group).GetVisualDescendants().OfType<Button>().ToList();
        Assert.Equal(group.ToString(), NameOf(buttons[0]));
        Assert.Contains(group.RecordingTitle, NameOf(buttons[0]));
        var hit = group.Hits[0];
        Assert.Equal($"{hit.Where}: {string.Concat(hit.Parts.Select(p => p.Text))}", NameOf(buttons[1]));
        window.Close();
    });

    [Fact]
    public Task A_person_is_said_by_the_name_not_the_initials() => Ui(async () =>
    {
        var (window, vm, _) = await OpenAsync();
        var speaker = vm.Selected!.Speakers[0];
        var chip = window.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("voice") && ReferenceEquals(b.DataContext, speaker));
        Assert.Equal(speaker.FilterTip, NameOf(chip));
        Assert.Contains(speaker.DisplayName, NameOf(chip));
        window.Close();
    });

    [Fact]
    public Task The_device_that_was_chosen_is_said_by_its_name() => Ui(async () =>
    {
        var (window, vm, _) = await OpenAsync();
        var devices = window.GetVisualDescendants().OfType<Button>().Single(b => b.Flyout is Flyout { Content: Control c } && c.GetSelfAndLogicalDescendants().OfType<ComboBox>().Any());
        devices.Flyout!.ShowAt(devices);
        await SettleAsync();

        var microphone = ((Control)((Flyout)devices.Flyout).Content!).GetVisualDescendants().OfType<ComboBox>().First();
        Assert.Equal("Microfone", NameOf(microphone));
        Assert.Equal(vm.Microphone!.Name, ((IValueProvider)ControlAutomationPeer.CreatePeerForElement(microphone)).Value);
        window.Close();
    });

    [Fact]
    public Task A_button_that_changes_says_what_it_does_now() => Ui(async () =>
    {
        var (window, vm, _) = await OpenAsync();
        var play = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PlayButton");
        Assert.Equal("Tocar", NameOf(play));
        vm.Selected!.Player.IsPlaying = true;
        await SettleAsync();
        Assert.Equal("Pausar", NameOf(play));
        vm.Selected.Player.IsPlaying = false;

        var maximize = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "MaximizeButton");
        Assert.Equal("Maximizar", NameOf(maximize));
        window.WindowState = WindowState.Maximized;
        await SettleAsync();
        Assert.Equal("Restaurar", NameOf(maximize));

        Tr.Instance.Use("en");
        await SettleAsync();
        Assert.Equal("Restore", NameOf(maximize));
        Assert.Equal("Play", NameOf(play));
        window.Close();
    });
}
