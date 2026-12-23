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
using Witnix.Contracts;
using Witnix.Core.Ai;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.App.Tests;

/// The prompt after a meeting: its settings, the question and the meeting's header.
public sealed class PromptViewTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("tt-prompts-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static Task Ui(Func<Task> body) => UiSession.Instance.Dispatch(async () =>
    {
        Tr.Instance.Use("pt-BR");
        await body();
        return true;
    }, TestContext.Current.CancellationToken);

    static SettingsViewModel Settings(FakeSettingsStore store) =>
        new(store.Current.Clone(), hasToken: true, new McpIntegrationViewModel([], "witnix-mcp"), store);

    static async Task<(SettingsViewModel Vm, SettingsWindow Window)> OpenAiPageAsync(FakeSettingsStore store)
    {
        var vm = Settings(store);
        var window = new SettingsWindow(vm);
        window.Show();
        vm.Category = vm.Categories.Single(c => c.Key == "ai");
        await SettleAsync();
        return (vm, window);
    }

    static async Task SettleAsync()
    {
        for (var i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
    }

    [Fact]
    public Task By_default_it_never_runs_and_offers_three_prompts() => Ui(async () =>
    {
        var store = new FakeSettingsStore();
        var (vm, window) = await OpenAiPageAsync(store);

        Assert.Equal(AiWhen.Never, vm.Ai.When.Value);
        Assert.Equal(["Ata", "Ações e responsáveis", "Briefing"], vm.Ai.Prompts.Select(p => p.Label));
        Assert.True(vm.Ai.Prompts[0].IsDefault);
        Assert.Equal("A transcrição e as notas serão enviadas a Claude Code", window.FindControl<TextBlock>("AiSentTo")!.Text);
        await vm.FlushAsync();
        Assert.Empty(store.Calls); // opening the page saves nothing
        window.Close();
    });

    [Fact]
    public Task Choosing_when_saves_it_with_the_tool_and_the_prompts() => Ui(async () =>
    {
        var store = new FakeSettingsStore();
        var (vm, window) = await OpenAiPageAsync(store);

        vm.Ai.When = vm.Ai.Whens.Single(w => w.Value == AiWhen.Always);
        await vm.FlushAsync();

        var saved = store.Current.Ai;
        Assert.Equal((AiWhen.Always, "claude-code", 3), (saved.When, saved.Tool, saved.Prompts!.Count));
        window.Close();
    });

    [Fact]
    public Task With_no_tool_installed_the_fields_are_off_with_the_reason() => Ui(async () =>
    {
        var (vm, window) = await OpenAiPageAsync(new FakeSettingsStore { Tools = [] });

        Assert.True(vm.Ai.NoTool);
        Assert.False(window.FindControl<ComboBox>("AiWhenBox")!.IsEffectivelyEnabled);
        Assert.False(window.FindControl<TextBox>("PromptText")!.IsEffectivelyEnabled);
        window.Close();
    });

    [Fact]
    public Task An_empty_or_repeated_name_is_not_saved_and_says_why() => Ui(async () =>
    {
        var store = new FakeSettingsStore();
        var vm = Settings(store);
        var first = vm.Ai.Prompts[0];

        first.Name = "briefing";
        Assert.Equal("Outro prompt tem esse nome. Não foi salvo.", first.NameError);
        first.Name = "  ";
        Assert.Equal("Dê um nome ao prompt. Não foi salvo.", first.NameError);
        await vm.FlushAsync();
        Assert.Empty(store.Calls);

        first.Name = "Resumo";
        Assert.Null(first.NameError);
        await vm.FlushAsync();
        Assert.Equal("Resumo", store.Current.Ai.Prompts![0].Name);
    });

    [Fact]
    public Task Prompts_are_created_and_deleted_and_the_first_takes_a_deleted_defaults_place() => Ui(async () =>
    {
        var store = new FakeSettingsStore();
        var vm = Settings(store);
        var ai = vm.Ai;

        ai.NewCommand.Execute(null);
        ai.NewCommand.Execute(null);
        Assert.Equal(["Novo prompt", "Novo prompt 2"], ai.Prompts.Skip(3).Select(p => p.Label));
        Assert.False(ai.MakeDefaultCommand.CanExecute(null)); // no text
        ai.Selected!.Text = "Do it";
        ai.MakeDefaultCommand.Execute(null);
        Assert.True(ai.Prompts[^1].IsDefault);

        ai.DeleteCommand.Execute(null);

        Assert.True(ai.Prompts[0].IsDefault);
        await vm.FlushAsync();
        Assert.Equal(4, store.Current.Ai.Prompts!.Count);
    });

    string Meeting()
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, "recording_20261023_100000")).FullName);
        var meta = RecordingMetadata.Start(rec, new DateTime(2026, 10, 23, 10, 0, 0));
        meta.Stop(new DateTime(2026, 10, 23, 10, 30, 0), 1800, new Dictionary<string, string>());
        meta.Name = "Retro";
        rec.WriteMetadata(meta);
        var t = Transcript.Create("pt", 10);
        t.Add(0, 4, "Uma frase.", "SPEAKER_00");
        rec.SaveTranscript(t);
        return rec.Directory;
    }

    async Task<(FakeHost Host, MainViewModel Vm, MainWindow Window, string Dir)> OpenAsync()
    {
        var dir = Meeting();
        var host = new FakeHost(root);
        host.Settings.Ai.Prompts = [new() { Id = "a", Name = "Ata", Text = "x" }, new() { Id = "b", Name = "Briefing", Text = "y" }, new() { Id = "c", Name = "Vazio" }];
        host.Settings.Ai.DefaultPrompt = "b";
        var vm = new MainViewModel(host, a => Dispatcher.UIThread.Post(a), new FakePlayer());
        await vm.LoadAsync();
        var window = new MainWindow(vm) { Width = 1240, Height = 800 };
        window.Show();
        await SettleAsync();
        return (host, vm, window, dir);
    }

    static HostState Idle(IReadOnlyList<PromptRun>? runs = null, IReadOnlyList<string>? asks = null) =>
        new(RecordingStatus.Idle, null, null, [], null, null, false, PromptRuns: runs, PromptAsks: asks);

    static PromptAskWindow? AskWindow(List<PromptAskWindow> open) => open.LastOrDefault(w => w.IsVisible);

    [Fact]
    public Task The_question_names_the_meeting_marks_the_default_and_runs_the_chosen_one() => Ui(async () =>
    {
        var (host, vm, window, dir) = await OpenAsync();
        window.Hide(); // in the tray
        var shown = new List<PromptAskWindow>();
        using var watching = Window.WindowOpenedEvent.AddClassHandler<PromptAskWindow>((w, _) => shown.Add(w));

        host.Raise(Idle(asks: [dir]));
        await SettleAsync();

        var ask = AskWindow(shown)!;
        Assert.False(ask.ShowActivated);
        Assert.Contains("Retro", vm.PromptAsk!.Message, StringComparison.Ordinal);
        Assert.Equal(["Ata", "Briefing"], vm.PromptAsk.Choices.Select(c => c.Name));
        Assert.Equal("Briefing", vm.PromptAsk.Choices.Single(c => c.IsChosen).Name);
        Assert.DoesNotContain(host.Calls, c => c.StartsWith("prompt", StringComparison.Ordinal));

        ask.GetVisualDescendants().OfType<RadioButton>().First().IsChecked = true;
        ask.FindControl<Button>("RunButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await SettleAsync();

        Assert.Equal(["prompt a recording_20261023_100000"], host.Calls.Where(c => c.StartsWith("prompt", StringComparison.Ordinal)));
        Assert.False(ask.IsVisible);
    });

    [Theory]
    [InlineData("NotNowButton")]
    [InlineData("CloseButton")]
    public Task Not_now_or_closing_the_question_runs_nothing(string button) => Ui(async () =>
    {
        var (host, _, window, dir) = await OpenAsync();
        var shown = new List<PromptAskWindow>();
        using var watching = Window.WindowOpenedEvent.AddClassHandler<PromptAskWindow>((w, _) => shown.Add(w));
        host.Raise(Idle(asks: [dir]));
        await SettleAsync();

        AskWindow(shown)!.FindControl<Button>(button)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await SettleAsync();

        Assert.Equal(["prompt-dismiss recording_20261023_100000"], host.Calls.Where(c => c.StartsWith("prompt", StringComparison.Ordinal)));
        window.Hide();
    });

    [Fact]
    public Task A_run_that_fails_to_start_keeps_the_question_and_says_why() => Ui(async () =>
    {
        var (host, _, window, dir) = await OpenAsync();
        host.PromptError = new IOException("sem host");
        var shown = new List<PromptAskWindow>();
        using var watching = Window.WindowOpenedEvent.AddClassHandler<PromptAskWindow>((w, _) => shown.Add(w));
        host.Raise(Idle(asks: [dir]));
        await SettleAsync();
        var ask = AskWindow(shown)!;

        ask.FindControl<Button>("RunButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await SettleAsync();

        Assert.True(ask.IsVisible);
        Assert.Equal("A ferramenta de IA falhou: sem host", ask.FindControl<TextBlock>("AskError")!.Text);
        ask.Close();
        window.Hide();
    });

    [Fact]
    public Task A_question_the_host_takes_back_is_closed_without_answering() => Ui(async () =>
    {
        var (host, _, window, dir) = await OpenAsync();
        var shown = new List<PromptAskWindow>();
        using var watching = Window.WindowOpenedEvent.AddClassHandler<PromptAskWindow>((w, _) => shown.Add(w));
        host.Raise(Idle(asks: [dir]));
        await SettleAsync();
        var ask = AskWindow(shown)!;

        host.Raise(Idle());
        await SettleAsync();

        Assert.False(ask.IsVisible);
        Assert.DoesNotContain(host.Calls, c => c.StartsWith("prompt", StringComparison.Ordinal));
        window.Hide();
    });

    [Fact]
    public Task The_header_shows_a_run_its_error_and_runs_it_again() => Ui(async () =>
    {
        var (host, vm, window, dir) = await OpenAsync();
        vm.SelectedItem = vm.Recordings.Single();
        await SettleAsync();
        var header = window.GetVisualDescendants().OfType<RecordingHeaderView>().Single();

        host.Raise(Idle(runs: [new(dir, "Ata", StartedUtc: DateTime.UtcNow)]));
        await SettleAsync();
        Assert.Equal("Executando “Ata”…", header.FindControl<TextBlock>("PromptStatus")!.Text);
        Assert.False(header.FindControl<Button>("PromptButton")!.IsEffectivelyEnabled);
        await vm.Selected!.Prompt!.CancelCommand.ExecuteAsync(null);

        host.Raise(Idle(runs: [new(dir, "Ata", PromptErrors.Failed, "not logged in")]));
        await SettleAsync();
        Assert.Equal("A ferramenta de IA falhou: not logged in", header.FindControl<TextBlock>("PromptError")!.Text);
        Assert.True(header.FindControl<Button>("PromptButton")!.IsEffectivelyVisible);

        vm.Selected.Prompt.Refresh();
        await vm.Selected.Prompt.Options[0].RunCommand.ExecuteAsync(null);

        Assert.Equal(["prompt-cancel recording_20261023_100000", "prompt a recording_20261023_100000"],
            host.Calls.Where(c => c.StartsWith("prompt", StringComparison.Ordinal)));
        window.Hide();
    });

    /// With the pointer, as people do it: closing the list must not lose the choice.
    [Fact]
    public Task A_click_on_a_prompt_of_the_list_runs_it() => Ui(async () =>
    {
        var (host, vm, window, _) = await OpenAsync();
        vm.SelectedItem = vm.Recordings.Single();
        await SettleAsync();
        var button = window.GetVisualDescendants().OfType<RecordingHeaderView>().Single().FindControl<Button>("PromptButton")!;
        ClickOn(button);
        await SettleAsync();
        var list = (Control)((Flyout)button.Flyout!).Content!;
        var option = list.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible);

        ClickOn(option);
        await SettleAsync();

        Assert.Equal(["prompt a recording_20261023_100000"], host.Calls.Where(c => c.StartsWith("prompt", StringComparison.Ordinal)));
        Assert.False(button.Flyout.IsOpen);
        window.Hide();
    });

    async Task<(FakeHost Host, MainViewModel Vm, MainWindow Window, RecordingHeaderView Header, RecordingPromptViewModel Prompt, string Dir)> OpenMeetingAsync()
    {
        var (host, vm, window, dir) = await OpenAsync();
        vm.SelectedItem = vm.Recordings.Single();
        await SettleAsync();
        return (host, vm, window, window.GetVisualDescendants().OfType<RecordingHeaderView>().Single(), vm.Selected!.Prompt!, dir);
    }

    static async Task ChooseAsync(RecordingPromptViewModel prompt, int option = 0)
    {
        prompt.Refresh();
        await prompt.Options[option].RunCommand.ExecuteAsync(null);
        await SettleAsync();
    }

    [Fact]
    public Task A_run_is_shown_from_the_click_to_the_notes() => Ui(async () =>
    {
        var (host, vm, window, header, prompt, dir) = await OpenMeetingAsync();
        var panel = header.FindControl<Border>("PromptPanel")!;
        Assert.False(panel.IsVisible);

        await ChooseAsync(prompt);
        Assert.True(panel.IsVisible); // the Host has said nothing yet
        Assert.Equal("Executando “Ata”…", header.FindControl<TextBlock>("PromptStatus")!.Text);
        host.Raise(Idle()); // a state from before the click
        await SettleAsync();
        Assert.True(prompt.Running);

        host.Raise(Idle(runs: [new(dir, "Ata")]));
        await SettleAsync();
        Assert.Equal("“Ata” está na fila…", header.FindControl<TextBlock>("PromptStatus")!.Text);
        Assert.Equal("", prompt.Elapsed);

        var started = new DateTime(2026, 12, 23, 10, 0, 0, DateTimeKind.Utc);
        vm.UtcNow = () => started.AddSeconds(65);
        host.Raise(Idle(runs: [new(dir, "Ata", StartedUtc: started)]));
        await SettleAsync();
        Assert.Equal("Executando “Ata”…", header.FindControl<TextBlock>("PromptStatus")!.Text);
        Assert.Equal("1:05", header.FindControl<TextBlock>("PromptElapsed")!.Text);
        vm.UtcNow = () => started.AddSeconds(66);
        vm.Tick();
        Assert.Equal("1:06", prompt.Elapsed);

        File.WriteAllText(Path.Combine(dir, RecordingFolder.NotesFile), MeetingNotes.Block("Ata", "Claude Code", started, "Decidido."));
        host.RaiseChanged(dir);
        host.Raise(Idle());
        await SettleAsync();
        Assert.False(prompt.Running);
        Assert.Equal("“Ata” pronto", header.FindControl<TextBlock>("PromptDone")!.Text);
        Assert.Contains("Decidido.", vm.Selected!.Notes, StringComparison.Ordinal);

        header.FindControl<Button>("PromptShow")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await SettleAsync();
        Assert.True(vm.Selected.NotesTab);
        Assert.False(panel.IsVisible);
        Assert.NotNull(window.GetVisualDescendants().OfType<MarkdownView>().Single(v => v.Name == "NotesView").LastAdded);
        window.Hide();
    });

    [Fact]
    public Task A_cancelled_run_does_not_say_it_is_ready() => Ui(async () =>
    {
        var (host, _, window, header, prompt, dir) = await OpenMeetingAsync();
        host.Raise(Idle(runs: [new(dir, "Ata", StartedUtc: DateTime.UtcNow)]));
        await SettleAsync();

        header.FindControl<Button>("PromptCancel")!.Command!.Execute(null);
        host.Raise(Idle(runs: [new(dir, "Ata", StartedUtc: DateTime.UtcNow)])); // on its way before the cancel
        host.Raise(Idle());
        await SettleAsync();

        Assert.False(prompt.Showing);

        host.Raise(Idle(runs: [new(dir, "Ata", StartedUtc: DateTime.UtcNow)]));
        host.Raise(Idle());
        await SettleAsync();
        Assert.True(prompt.Done); // the next one does
        window.Hide();
    });

    [Fact]
    public Task A_run_the_host_refuses_is_said_and_can_be_tried_again_or_dismissed() => Ui(async () =>
    {
        var (host, _, window, header, prompt, dir) = await OpenMeetingAsync();
        host.PromptError = new IOException("sem host");

        await ChooseAsync(prompt);
        Assert.False(prompt.Running);
        Assert.Equal("“Ata” não deu certo", prompt.ErrorTitle);
        Assert.Equal("A ferramenta de IA falhou: sem host", header.FindControl<TextBlock>("PromptError")!.Text);
        host.Raise(Idle()); // the Host knows nothing of it: it stays until read
        await SettleAsync();
        Assert.True(prompt.Failed);

        host.PromptError = null;
        await prompt.RetryCommand.ExecuteAsync(null);
        Assert.True(prompt.Running);
        Assert.False(prompt.Failed);
        Assert.Equal(2, host.Calls.Count(c => c == "prompt a " + Path.GetFileName(dir)));

        host.Raise(Idle(runs: [new(dir, "Ata", PromptErrors.Timeout)]));
        await SettleAsync();
        await prompt.DismissCommand.ExecuteAsync(null);
        Assert.False(prompt.Showing);
        Assert.Equal("prompt-cancel " + Path.GetFileName(dir), host.Calls[^1]); // the Host forgets it too
        window.Hide();
    });

    [Fact]
    public Task A_run_that_ends_while_another_meeting_is_open_is_said_on_its_own() => Ui(async () =>
    {
        var (host, vm, window, _, prompt, dir) = await OpenMeetingAsync();
        var item = vm.SelectedItem;
        host.Raise(Idle(runs: [new(dir, "Ata", StartedUtc: DateTime.UtcNow)]));
        await SettleAsync();

        vm.SelectedItem = null;
        host.Raise(Idle());
        await SettleAsync();
        vm.SelectedItem = item;
        await SettleAsync();

        Assert.Same(prompt, vm.Selected!.Prompt);
        Assert.Equal("“Ata” pronto", prompt.DoneTitle);
        window.Hide();
    });

    static void ClickOn(Control control)
    {
        var top = TopLevel.GetTopLevel(control)!;
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top)!.Value;
        top.MouseMove(at);
        top.MouseDown(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        top.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }
}
