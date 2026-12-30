using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Witnix.App.Localization;
using Witnix.App.ViewModels;
using Witnix.App.Views;
using Witnix.Contracts;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.App.Tests;

/// The live draft on the main window: while the meeting is recorded, while the final text is
/// being made, and saved as the text when none came.
public sealed class DraftScreenTests : IDisposable
{
    const string Waiting = "Rascunho. A versão final está sendo feita.";
    const string Redo = "Refazer com melhor qualidade";
    const string Finish = "Terminar a transcrição";

    readonly string root = Directory.CreateTempSubdirectory("tt-draft-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static Task Ui(Func<Task> body) => UiSession.Instance.Dispatch(async () => { Tr.Instance.Use("pt-BR"); await body(); return true; },
        TestContext.Current.CancellationToken);

    /// Stopped; `draftFrom` set: its transcript is a draft from there on.
    RecordingFolder Make(string name, double? draftFrom = null, bool transcript = true, TranscriptionEngine? by = null)
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, name)).FullName);
        var meta = RecordingMetadata.Start(rec, new DateTime(2026, 10, 23, 10, 0, 0));
        meta.Stop(new DateTime(2026, 10, 23, 10, 1, 0), 60, new Dictionary<string, string>());
        meta.DraftFrom = draftFrom;
        if (by is { } engine) meta.TranscribedWith = engine;
        rec.WriteMetadata(meta);
        File.WriteAllBytes(rec.PathOf("combined_audio.wav"), new byte[44]);
        if (transcript) Write(rec);
        return rec;
    }

    static void Write(RecordingFolder rec)
    {
        var t = Transcript.Create("pt", 60);
        t.Add(1, 5, "Bom dia, vamos começar?");
        t.Add(20, 24, "O relatório fica para sexta.");
        rec.SaveTranscript(t);
    }

    static LiveUpdate Draft(string dir, bool startsOver = false) =>
        new(dir, 0, [new(1, 5, "Bom dia, vamos começar?")], Draft: true, StartsOver: startsOver);

    async Task<(MainWindow Window, MainViewModel Vm, FakeHost Host)> OpenAsync(FakeHost? host = null)
    {
        host ??= new FakeHost(root) { Gpus = new("NVIDIA GeForce RTX 5070", null) };
        var vm = new MainViewModel(host, a => Dispatcher.UIThread.Post(a), new FakePlayer());
        await vm.LoadAsync();
        var window = new MainWindow(vm) { Width = 1280, Height = 800 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, vm, host);
    }

    static T Named<T>(Window window, string name) where T : Control => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    static bool Shows(Window window, string text) =>
        window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == text);

    static void Run() => Dispatcher.UIThread.RunJobs();

    [Theory]
    [InlineData(TranscriptionEngine.Auto, LiveEngine.Light, true, "settings.live.draft.about.redone")]
    [InlineData(TranscriptionEngine.Auto, LiveEngine.Light, false, "settings.live.draft.about.ready")]
    [InlineData(TranscriptionEngine.Auto, LiveEngine.Whisper, true, "settings.live.whisper.about")]
    [InlineData(TranscriptionEngine.Auto, LiveEngine.Whisper, false, "settings.live.draft.about.ready")]
    [InlineData(TranscriptionEngine.Whisper, LiveEngine.Whisper, true, "settings.live.whisper.about")]
    [InlineData(TranscriptionEngine.Whisper, LiveEngine.Whisper, false, "settings.live.whisper.about.cpu")]
    public Task Transcribe_now_explains_the_option_in_use(TranscriptionEngine engine, LiveEngine live, bool gpu, string key) => Ui(async () =>
    {
        var rec = Make("recording_20261023_100000", transcript: false);
        var host = new FakeHost(root) { Gpus = new(gpu ? "RTX" : null, null) };
        host.Settings.Transcription.Engine = engine;
        host.Settings.Transcription.LiveEngine = live;
        var (window, vm, _) = await OpenAsync(host);

        host.Raise(host.State with { Recording = RecordingStatus.Recording, RecordingDirectory = rec.Directory });
        Run();

        // macOS keeps what it had: there is nothing to choose there
        var expected = Tr.Get(OperatingSystem.IsMacOS() ? "live.start_hint" : key);
        Assert.Equal(expected, vm.Live!.Hint);
        Assert.True(Shows(window, expected));
        window.Close();
    });

    [Fact]
    public Task A_draft_being_recorded_is_marked_and_its_download_and_failure_are_said() => Ui(async () =>
    {
        var rec = Make("recording_20261023_100000", transcript: false);
        var (window, vm, host) = await OpenAsync();
        host.Raise(host.State with { Recording = RecordingStatus.Recording, RecordingDirectory = rec.Directory });
        Run();
        Assert.False(vm.Selected!.ShowDraftMark);

        host.Raise(host.State with { LiveTranscribing = true, LiveDraft = true, LiveDownload = new(WorkerStage.Download, 8_000_000, 32_000_000, "tinyasr") });
        Run();
        Assert.True(vm.Selected.ShowDraftMark);
        Assert.True(Shows(window, "Rascunho"));
        Assert.True(vm.Live!.Downloading);
        Assert.False(vm.Live.WaitingForText);
        Assert.Equal(25, vm.Live.DownloadPercent);
        Assert.True(Shows(window, "Baixando o modelo do rascunho (32 MB)"));

        // as the Host sends it: the download goes first, the problem after it
        host.Raise(host.State with { LiveDownload = null });
        host.Raise(host.State with { LiveTranscribing = false, LiveProblem = "HTTP 503", LiveDownloadFailed = true });
        Run();
        Assert.Equal(Tr.Get("live.download_failed"), vm.Live.Problem);
        Assert.True(Shows(window, Tr.Get("live.download_failed")));
        Assert.True(Shows(window, "HTTP 503"));
        window.Close();
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_download_that_fails_before_any_progress_is_told_from_a_run_that_stopped_working(bool download) => Ui(async () =>
    {
        var session = new LiveSession("dir");
        var recording = new HostState(RecordingStatus.Recording, "dir", null, [], null, null, false, LiveTranscribing: true, LiveDraft: true);
        session.Show(recording);
        // offline: the first report, of nothing, and then its end
        session.Show(recording with { LiveDownload = new(WorkerStage.Download, 0, 0, null) });
        session.Show(recording);

        session.Show(recording with { LiveTranscribing = false, LiveProblem = "offline", LiveDownloadFailed = download });

        // nothing is promised of the text: automatic transcription may be off
        Assert.Equal(download ? Tr.Get("live.download_failed") : "A transcrição ao vivo parou de funcionar. A gravação continua.", session.Problem);
        await Task.CompletedTask;
    });

    [Fact]
    public Task A_draft_that_starts_over_says_why() => Ui(async () =>
    {
        var session = new LiveSession("dir") { Transcribing = true };
        session.Add(Draft("dir"));
        Assert.False(session.Restarted);

        session.Add(new LiveUpdate("dir", 0, [], Draft: true, StartsOver: true));

        Assert.True(session.Restarted);
        Assert.False(session.WaitingForText); // not "the text shows up within seconds" again
        Assert.True(session.ShowText);
        await Task.CompletedTask;
    });

    [Fact]
    public Task A_screen_reader_hears_that_the_draft_started_over() => Ui(async () =>
    {
        var rec = Make("recording_20261023_100000", transcript: false);
        var (window, _, host) = await OpenAsync();
        host.Raise(host.State with { Recording = RecordingStatus.Recording, RecordingDirectory = rec.Directory });
        host.Raise(host.State with { LiveTranscribing = true, LiveDraft = true });
        host.RaiseLive(Draft(rec.Directory));
        Run();
        // announced only when the name of something already there changes, not when it shows up
        var note = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "RestartedNote" && t.IsEffectivelyVisible);
        Assert.Equal(0, note.Bounds.Height);
        var heard = new List<object?>();
        ControlAutomationPeer.CreatePeerForElement(note).PropertyChanged += (_, e) =>
        {
            if (e.Property == AutomationElementIdentifiers.NameProperty) heard.Add(e.NewValue);
        };

        host.RaiseLive(new(rec.Directory, 0, [], Draft: true, StartsOver: true));
        Run();

        Assert.Equal([Tr.Get("live.restarted")], heard);
        Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(note));
        Assert.True(note.Bounds.Height > 0);
        window.Close();
    });

    [Fact]
    public Task The_draft_stays_with_its_notice_until_the_final_text_replaces_it() => Ui(async () =>
    {
        var rec = Make("recording_20261023_100000", transcript: false);
        var (window, vm, host) = await OpenAsync();
        host.Raise(host.State with { Recording = RecordingStatus.Recording, RecordingDirectory = rec.Directory });
        host.Raise(host.State with { LiveTranscribing = true, LiveDraft = true });
        host.RaiseLive(Draft(rec.Directory));
        Run();
        Assert.Null(vm.Selected!.DraftNotice);

        host.Raise(host.State with { Recording = RecordingStatus.Idle, RecordingDirectory = null, LiveTranscribing = false, LiveDraft = false,
            QueuedJobs = [rec.Directory], CurrentJob = new JobState(rec.Directory, JobStages.Transcribing, 1, 4, "GPU") });
        Run();
        Assert.Equal(Waiting, vm.Selected.DraftNotice);
        Assert.True(Shows(window, Waiting));
        Assert.False(Shows(window, Tr.Get("live.speakers_later")));
        Assert.Null(vm.Selected.DraftAction);

        Write(rec);
        host.RaiseChanged(rec.Directory);
        Run();
        Assert.Null(vm.Selected.Live);
        Assert.Null(vm.Selected.DraftNotice);
        Assert.False(vm.Selected.ShowDraftMark);
        window.Close();
    });

    /// The app restarted while the Host works: the draft is still the Host's.
    [Fact]
    public Task Opened_while_the_final_text_is_being_made_the_draft_is_shown() => Ui(async () =>
    {
        var rec = Make("recording_20261023_100000", transcript: false);
        var host = new FakeHost(root) { Gpus = new("RTX", null) };
        host.HeldDraft = Draft(rec.Directory);
        host.State = host.State with { QueuedJobs = [rec.Directory], CurrentJob = new JobState(rec.Directory, JobStages.Transcribing, 1, 4, "GPU") };

        var (window, vm, _) = await OpenAsync(host);
        Run();

        Assert.Equal(["Bom dia, vamos começar?"], vm.Selected!.Live!.Lines.Select(l => l.Text));
        Assert.Equal(Waiting, vm.Selected.DraftNotice);
        Assert.True(vm.Selected.ShowLive);
        Assert.False(vm.Selected.ShowLiveDock); // nothing is being recorded
        Assert.True(vm.Selected.ShowDraftMark);

        Write(rec);
        host.HeldDraft = null;
        host.RaiseChanged(rec.Directory);
        Run();
        Assert.Null(vm.Selected.Live);
        Assert.True(vm.Selected.ShowTranscript);
        window.Close();
    });

    [Theory]
    [InlineData(TranscriptionEngine.Auto, true, Redo)]
    [InlineData(TranscriptionEngine.Auto, false, Finish)]
    [InlineData(TranscriptionEngine.Light, true, Finish)]
    [InlineData(TranscriptionEngine.Whisper, false, Redo)]
    public Task A_saved_draft_is_marked_and_its_button_asks_for_the_final_text(TranscriptionEngine engine, bool gpu, string action) => Ui(async () =>
    {
        var rec = Make("recording_20261023_100000", draftFrom: 0, by: TranscriptionEngine.Light);
        var host = new FakeHost(root) { Gpus = new(gpu ? "RTX" : null, null) };
        host.Settings.Transcription.Engine = engine;
        var (window, vm, _) = await OpenAsync(host);
        Run();
        var selected = vm.Selected!;
        // macOS has no light engine to finish with
        if (OperatingSystem.IsMacOS()) action = Redo;

        Assert.True(selected.ShowDraftMark);
        Assert.Equal("Rascunho. O texto final ainda não foi feito.", selected.DraftNotice);
        Assert.Equal(action, selected.DraftAction);
        // one button for one thing
        Assert.Equal(action == Finish, selected.CanRedoBest);

        var button = Named<Button>(window, "RefineDraft");
        Assert.True(button.IsEffectivelyVisible);
        button.Command!.Execute(null);
        Run();
        Assert.Contains("enqueue recording_20261023_100000", host.Calls);

        host.Raise(host.State with { QueuedJobs = [rec.Directory] });
        Run();
        Assert.Equal(Waiting, selected.DraftNotice);
        Assert.Null(selected.DraftAction);
        window.Close();
    });

    [Fact]
    public Task A_draft_is_not_edited_takes_no_prompt_and_can_be_copied() => Ui(async () =>
    {
        Make("recording_20261023_100000", draftFrom: 0);
        var (window, vm, host) = await OpenAsync();
        var selected = vm.Selected!;

        var turn = selected.Turns[0];
        turn.Edit(turn.Segments[0]);
        Assert.False(turn.IsEditing);
        (selected.FindText, selected.ReplaceText) = ("Bom", "Boa");
        await selected.ReplaceAllCommand.ExecuteAsync(null);
        selected.FindNextCommand.Execute(null);
        await selected.ReplaceCommand.ExecuteAsync(null);
        Assert.DoesNotContain(host.Calls, c => c.StartsWith("edit", StringComparison.Ordinal));

        var prompt = Named<Button>(window, "PromptButton");
        Assert.True(prompt.IsVisible);
        Assert.False(prompt.IsEffectivelyEnabled);
        Assert.Equal("Os prompts esperam o texto final.", ToolTip.GetTip(prompt));
        Assert.Contains("Bom dia", selected.ExportText());
        window.Close();
    });

    /// A meeting with text, continued: stopped just now, the new part's lines on screen and its
    /// text still to be made.
    async Task<(MainWindow Window, MainViewModel Vm, FakeHost Host, RecordingFolder Rec)> StopAContinuedPartAsync(double? draftFrom)
    {
        var rec = Make("recording_20261023_100000", draftFrom: draftFrom);
        var (window, vm, host) = await OpenAsync();
        host.Raise(host.State with { Recording = RecordingStatus.Recording, RecordingDirectory = rec.Directory });
        host.Raise(host.State with { LiveTranscribing = true, LiveDraft = true });
        host.RaiseLive(new(rec.Directory, 0, [new(61, 65, "Voltando ao assunto.")], Draft: true));
        Run();
        Change(rec, m => m.TranscribeFrom = 60); // as Stop writes it
        host.Raise(host.State with { Recording = RecordingStatus.Idle, RecordingDirectory = null, LiveTranscribing = false, LiveDraft = false });
        Run();
        return (window, vm, host, rec);
    }

    static void Change(RecordingFolder rec, Action<RecordingMetadata> change)
    {
        var meta = rec.ReadMetadata()!;
        change(meta);
        rec.WriteMetadata(meta);
    }

    static void WriteTheNewPart(RecordingFolder rec)
    {
        var t = rec.ReadTranscript()!;
        t.Add(61, 65, "Voltando ao assunto.");
        rec.SaveTranscript(t);
    }

    static void AssertStillOnScreen(MainViewModel vm) =>
        Assert.Equal(["Voltando ao assunto."], vm.Selected!.Live?.Lines.Select(l => l.Text) ?? []);

    [Theory]
    [InlineData(0d)]
    [InlineData(15d)]
    public Task A_draft_saved_before_does_not_take_the_new_parts_lines_off_the_screen(double draftFrom) => Ui(async () =>
    {
        var (window, vm, host, rec) = await StopAContinuedPartAsync(draftFrom);
        AssertStillOnScreen(vm);

        host.Raise(host.State with { QueuedJobs = [rec.Directory], CurrentJob = new JobState(rec.Directory, JobStages.Transcribing, 1, 4, "GPU") });
        Run();
        AssertStillOnScreen(vm);

        WriteTheNewPart(rec);
        Change(rec, m => (m.DraftFrom, m.TranscribeFrom) = (null, null));
        host.RaiseChanged(rec.Directory);
        Run();
        Assert.Null(vm.Selected!.Live);
        window.Close();
    });

    [Theory]
    [InlineData(true)] // no final text: the draft is saved
    [InlineData(false)] // the final text is saved, and only the speakers fail
    public Task A_continued_meeting_whose_job_ends_short_shows_what_it_saved(bool draft) => Ui(async () =>
    {
        var (window, vm, host, rec) = await StopAContinuedPartAsync(draftFrom: null);
        host.Raise(host.State with { QueuedJobs = [rec.Directory], CurrentJob = new JobState(rec.Directory, JobStages.Transcribing, 1, 4, "GPU") });
        Run();

        // the Host says so while the job is still in its state
        WriteTheNewPart(rec);
        if (draft) Change(rec, m => m.DraftFrom = 60);
        host.RaiseChanged(rec.Directory);
        Run();
        AssertStillOnScreen(vm);

        host.Raise(host.State with { QueuedJobs = [], CurrentJob = null });
        Run();
        Assert.Null(vm.Selected!.Live);
        Assert.True(vm.Selected.ShowTranscript);
        Assert.NotEqual(Waiting, vm.Selected.DraftNotice);
        Assert.Equal(draft ? Redo : null, vm.Selected.DraftAction);
        window.Close();
    });

    [Fact]
    public Task In_a_continued_meeting_only_the_new_part_is_a_draft() => Ui(async () =>
    {
        Make("recording_20261023_100000", draftFrom: 15);
        var (window, vm, host) = await OpenAsync();
        var selected = vm.Selected!;

        Assert.False(selected.ShowDraftMark);
        Assert.Equal("A última parte é um rascunho. O texto final dela ainda não foi feito.", selected.DraftNotice);
        Assert.Equal([null, "Rascunho daqui em diante"], selected.Turns.Select(t => t.PartBreak));
        selected.Turns[0].Edit(selected.Turns[0].Segments[0]);
        Assert.True(selected.Turns[0].IsEditing);
        selected.Turns[0].CancelEdit();

        (selected.FindText, selected.ReplaceText) = ("a", "A");
        await selected.ReplaceAllCommand.ExecuteAsync(null);
        Assert.Equal(["edits 0 Bom diA, vAmos começAr?"], host.Calls.Where(c => c.StartsWith("edit", StringComparison.Ordinal)));
        window.Close();
    });
}
