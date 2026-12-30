using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Witnix.App.Localization;
using Witnix.App.ViewModels;
using Witnix.App.Views;
using Witnix.Contracts;
using Witnix.Core.Recordings;

namespace Witnix.App.Tests;

/// Around a drop of the Host: what the user typed is never lost, nor taken as saved before the
/// Host confirmed that exact text.
public sealed partial class HostReconnectTests
{
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    (RecordingFolder Rec, FakeHost Host, RecordingViewModel View) OpenView()
    {
        Tr.Instance.Use("pt-BR");
        var rec = MakeRecording("recording_20261212_100000");
        var host = new FakeHost(root);
        return (rec, host, new RecordingViewModel(host, rec.Directory, null));
    }

    static Task Down() => Task.FromException(new HostUnavailableException());

    [Fact]
    public Task An_open_recording_the_host_is_not_recording_says_it_was_interrupted() => Ui(async () =>
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, "recording_20261212_100000")).FullName);
        rec.WriteMetadata(RecordingMetadata.Start(rec, new DateTime(2026, 12, 12, 10, 0, 0)));
        var (vm, hosts, _) = await OpenAsync();
        hosts.Current.Raise(Recording with { RecordingDirectory = rec.Directory });
        var item = vm.Recordings.Single();
        vm.SelectedItem = item;
        Assert.Equal(Tr.Get("status.recording"), item.Status);
        Assert.Equal(Tr.Get("conversation.recording"), vm.Selected!.EmptyMessage);

        hosts.Gate = new();
        hosts.Drop();
        await Until(() => !vm.IsRecording);

        Assert.False(item.IsRecording);
        Assert.Equal(Tr.Get("status.interrupted"), item.Status);
        Assert.Equal(Tr.Get("conversation.interrupted"), vm.Selected!.EmptyMessage);
    });

    [Fact]
    public Task What_was_kept_stays_until_saved_and_is_tried_again() => Ui(async () =>
    {
        var first = MakeRecording("recording_20261212_100000");
        MakeRecording("recording_20261211_100000");
        var (vm, hosts, _) = await OpenAsync();
        var retry = new TaskCompletionSource();
        vm.SaveRetryDelay = _ => retry.Task;
        vm.SelectedItem = vm.Recordings.Single(r => r.Directory == first.Directory);
        var view = vm.Selected!;
        hosts.Gate = new();
        hosts.Drop();
        await Until(() => hosts.Tries == 2);
        view.Notes = "antes, durante";
        vm.SelectedItem = vm.Recordings.Single(r => r.Directory != first.Directory);
        Pump();
        var away = Path.Combine(root, "away");
        Directory.Move(first.Directory, away); // a folder out of reach for a moment

        hosts.Gate.SetResult();
        await Until(() => hosts.Connected.Count == 2 && vm.HostNotice is null);
        Assert.Empty(hosts.Current.Calls);

        Directory.Move(away, first.Directory);
        retry.SetResult();
        await Until(() => hosts.Current.Calls.Contains("notes antes, durante"));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_replace_that_fails_keeps_the_correction_typed_before(bool all) => Ui(async () =>
    {
        var (_, host, view) = OpenView();
        host.SegmentSave = _ => Down();
        var segment = view.Segments[0];
        segment.Text = "boa tarde";
        await Assert.ThrowsAsync<HostUnavailableException>(() => segment.CommitCommand.ExecuteAsync(null));
        view.FindText = "tarde";
        view.ReplaceText = "noite";

        if (!all) view.FindNextCommand.Execute(null);
        await Assert.ThrowsAsync<HostUnavailableException>(() => (all ? view.ReplaceAllCommand : view.ReplaceCommand).ExecuteAsync(null));

        Assert.Equal("boa tarde", segment.Text);
        Assert.True(view.HasUnsaved);
        host.SegmentSave = null;
        await view.SaveUnsavedAsync();
        Assert.Equal("edit 0 boa tarde", host.Calls[^1]);
    });

    [Fact]
    public Task Going_back_while_a_correction_is_being_sent_sends_the_old_text_after_it() => Ui(async () =>
    {
        var (rec, host, view) = OpenView();
        var answer = new TaskCompletionSource();
        host.SegmentSave = t => t == "boa tarde" ? answer.Task : Task.CompletedTask;
        var segment = view.Segments[0];
        segment.Text = "boa tarde";
        var first = segment.CommitCommand.ExecuteAsync(null);
        segment.Text = "bom dia";
        var second = segment.CommitCommand.ExecuteAsync(null);
        Assert.Equal(["edit 0 boa tarde"], host.Calls); // one at a time

        var t = Transcript.Create("pt", 10);
        t.Add(0, 2, "boa tarde", "SPEAKER_00");
        rec.WriteTranscript(t);
        view.Reload(); // the Host's notice of the first save
        Assert.Equal("bom dia", segment.Text);
        answer.SetResult();
        await Task.WhenAll(first, second);

        Assert.Equal(["edit 0 boa tarde", "edit 0 bom dia"], host.Calls);
        Assert.Equal("bom dia", segment.Text);
        Assert.False(view.HasUnsaved);
    });

    [Fact]
    public Task A_name_typed_after_the_send_is_not_taken_as_saved() => Ui(async () =>
    {
        var (_, host, view) = OpenView();
        var answer = new TaskCompletionSource();
        host.NamesSave = () => answer.Task;
        var speaker = view.Speakers[0];
        speaker.Name = "Ana";
        var saving = view.SaveSpeakerNamesAsync();
        speaker.Name = "Ana Souza";
        answer.SetResult();
        await saving;

        Assert.True(speaker.Unsaved);
    });

    [Fact]
    public Task A_save_that_reached_the_file_is_known_after_a_later_one_failed() => Ui(async () =>
    {
        var (rec, host, view) = OpenView();
        view.Notes = "antes e depois";
        host.NotesSave = n =>
        {
            File.WriteAllText(rec.PathOf(RecordingFolder.NotesFile), n);
            return Down();
        };
        await Assert.ThrowsAsync<HostUnavailableException>(() => view.SaveNotesCommand.ExecuteAsync(null));
        view.Notes += ", mais";
        host.NotesSave = _ => Down();
        await Assert.ThrowsAsync<HostUnavailableException>(() => view.SaveNotesCommand.ExecuteAsync(null));

        view.Reload();

        Assert.Equal("antes e depois, mais", view.Notes);
    });

    [Fact]
    public Task A_pipe_that_breaks_under_a_write_is_the_host_being_away() => Ui(async () =>
    {
        var (hosts, link) = (new Hosts(root), new HostLink());
        await hosts.Supervise(link).StartAsync();
        hosts.Current.SegmentSave = _ => Task.FromException(new IOException("pipe is broken"));

        await Assert.ThrowsAsync<HostUnavailableException>(() => link.EditSegmentAsync(root, 0, "x", Ct));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_failure_while_restoring_is_shown_and_kept_on_screen(bool resend) => Ui(async () =>
    {
        var rec = MakeRecording("recording_20261212_100000");
        var (vm, hosts, _) = await OpenAsync();
        vm.SaveRetryDelay = _ => Task.CompletedTask;
        vm.SelectedItem = vm.Recordings.Single();
        var view = vm.Selected!;
        hosts.Gate = new();
        hosts.Drop();
        await Until(() => hosts.Tries == 2);
        if (resend) view.Notes = "novo";
        hosts.OnConnect = h =>
        {
            if (resend) h.NotesSave = _ => Task.FromException(new InvalidOperationException("disk full"));
            else h.StateError = new InvalidOperationException("disk full");
        };

        hosts.Gate.SetResult();
        await Until(() => vm.Error == "disk full");
    });

    [Fact]
    public Task Undo_and_redo_that_fail_change_nothing() => Ui(async () =>
    {
        var (_, host, view) = OpenView();
        var segment = view.Segments[0];
        segment.Text = "boa tarde";
        await segment.CommitCommand.ExecuteAsync(null);

        host.SegmentSave = _ => Down();
        await Assert.ThrowsAsync<HostUnavailableException>(() => view.UndoCommand.ExecuteAsync(null));
        Assert.Equal("boa tarde", segment.Text);
        host.SegmentSave = null;
        await view.UndoCommand.ExecuteAsync(null);
        Assert.Equal("bom dia", segment.Text);

        host.SegmentSave = _ => Down();
        await Assert.ThrowsAsync<HostUnavailableException>(() => view.RedoCommand.ExecuteAsync(null));
        Assert.Equal("bom dia", segment.Text);
        host.SegmentSave = null;
        await view.RedoCommand.ExecuteAsync(null);
        Assert.Equal("boa tarde", segment.Text);
    });

    [Fact]
    public Task The_offer_to_try_again_cannot_be_closed() => Ui(async () =>
    {
        var (vm, hosts, _) = await OpenAsync();
        hosts.Fails = new TimeoutException();
        hosts.Drop();
        await Until(() => vm.CanRetryHost);

        vm.DismissHostNoticeCommand.Execute(null);

        Assert.Equal(Tr.Get("host.gave_up"), vm.HostNotice);
    });

    [Fact]
    public Task A_host_that_never_answers_the_hello_is_given_up() => Ui(async () =>
    {
        var pipe = Ipc.NewWorkerPipeName();
        await using var server = Ipc.CreateServerStream(pipe);
        var listening = server.WaitForConnectionAsync(Ct);
        var connecting = HostConnection.ConnectAsync(pipe, "Local\\" + pipe, () => { }, Ct, TimeSpan.FromMilliseconds(100));
        await listening;

        var ended = await Task.WhenAny(connecting, Task.Delay(TimeSpan.FromSeconds(10), Ct));

        Assert.Same(connecting, ended);
        await Assert.ThrowsAsync<TimeoutException>(() => connecting);
    });

    [Fact]
    public Task Supervision_paused_for_a_shutdown_resumes_when_it_is_called_off() => Ui(async () =>
    {
        var (hosts, link) = (new Hosts(root), new HostLink());
        var supervisor = hosts.Supervise(link);
        await supervisor.StartAsync();
        await supervisor.StopAsync();
        hosts.Drop();
        await Task.Yield();
        Pump();
        Assert.Equal(1, hosts.Tries);

        supervisor.Resume();

        await Until(() => hosts.Connected.Count == 2);
        await link.SetPausedAsync(true, Ct);
    });

    [Fact]
    public Task Stopping_during_the_first_connection_waits_for_it() => Ui(async () =>
    {
        var (hosts, link) = (new Hosts(root) { Gate = new() }, new HostLink());
        var supervisor = hosts.Supervise(link);
        var starting = supervisor.StartAsync();

        var stopped = supervisor.StopAsync();
        Assert.False(stopped.IsCompleted);
        hosts.Gate.SetResult();
        await Task.WhenAll(starting, stopped);

        Assert.Equal(1, hosts.Current.Shutdowns);
    });

    [Fact]
    public Task Quitting_waits_as_long_as_an_attempt_can_take() => Ui(async () =>
    {
        var (vm, hosts, supervisor) = await OpenAsync();
        hosts.Gate = new();
        hosts.Drop();
        await Until(() => hosts.Tries == 2);
        var waits = new List<TimeSpan>();
        var window = new MainWindow { DataContext = vm, supervisor = supervisor, QuitDelay = t => { waits.Add(t); return new TaskCompletionSource().Task; } };

        var quitting = window.QuitAsync();
        hosts.Gate.SetResult();
        await quitting;

        Assert.True(Assert.Single(waits) >= TimeSpan.FromSeconds(60));
        Assert.Equal(1, hosts.Current.Shutdowns);
    });

    static void Press(Window dialog, string content) => dialog.GetVisualDescendants().OfType<Button>()
        .Single(b => b.Content as string == content).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [Fact]
    public Task A_shutdown_stops_the_supervisor_before_asking_and_resumes_if_called_off() => Ui(async () =>
    {
        var (vm, hosts, supervisor) = await OpenAsync();
        var window = new MainWindow { DataContext = vm, supervisor = supervisor };
        window.Show();
        hosts.Current.Raise(Recording);
        Pump();

        var quitting = window.QuitAsync(osShutdown: true);
        Pump();
        var dialog = Assert.Single(window.OwnedWindows);
        hosts.Drop(); // Windows is closing everything: no new Host
        await Task.Yield();
        Pump();
        Assert.Equal(1, hosts.Tries);
        if (dialog.IsVisible) Press(dialog, Tr.Get("common.cancel"));
        await quitting;

        await Until(() => hosts.Connected.Count == 2);
    });

    [Fact]
    public Task Notes_that_fail_do_not_keep_the_rest_from_being_saved() => Ui(async () =>
    {
        var (_, host, view) = OpenView();
        host.NotesSave = _ => Task.FromException(new InvalidOperationException("disk full"));
        host.SegmentSave = _ => Down();
        view.Segments[0].Text = "boa tarde";
        await Assert.ThrowsAsync<HostUnavailableException>(() => view.Segments[0].CommitCommand.ExecuteAsync(null));
        host.SegmentSave = null;
        view.Speakers[0].Name = "Ana";
        view.Name = "Reunião";
        view.Notes = "nota";

        var failed = await Assert.ThrowsAsync<InvalidOperationException>(() => view.SaveUnsavedAsync(typed: true));

        Assert.Equal("disk full", failed.Message);
        Assert.Contains("edit 0 boa tarde", host.Calls[2..]);
        Assert.Contains("rename Reunião", host.Calls);
        Assert.False(view.Speakers[0].Unsaved);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Quitting_by_hand_saves_what_is_unsaved_and_asks_only_about_what_is_left(bool fails) => Ui(async () =>
    {
        MakeRecording("recording_20261212_100000");
        var (vm, hosts, supervisor) = await OpenAsync();
        vm.SelectedItem = vm.Recordings.Single();
        var window = new MainWindow { DataContext = vm, supervisor = supervisor };
        window.link.Attach(hosts.Current); // the window's own link: the Host is there
        window.Show();
        if (fails) hosts.Current.NotesSave = _ => Task.FromException(new InvalidOperationException("disk full"));
        vm.Selected!.Notes = "não salvo";
        vm.Selected.Segments[0].Text = "digitado sem sair da caixa";

        var quitting = window.QuitAsync();
        Pump();

        Assert.Contains("notes não salvo", hosts.Current.Calls);
        Assert.Contains("edit 0 digitado sem sair da caixa", hosts.Current.Calls);
        if (fails)
        {
            Press(Assert.Single(window.OwnedWindows), Tr.Get("common.cancel"));
            await quitting;
            Assert.Equal(0, hosts.Current.Shutdowns);
        }
        else
        {
            await quitting;
            Assert.Equal(1, hosts.Current.Shutdowns);
        }
    });

    [Fact]
    public Task Quitting_with_text_the_host_never_took_asks_first() => Ui(async () =>
    {
        MakeRecording("recording_20261212_100000");
        var (vm, hosts, supervisor) = await OpenAsync();
        vm.SelectedItem = vm.Recordings.Single();
        var window = new MainWindow { DataContext = vm, supervisor = supervisor };
        window.Show(); // nothing is behind its link: the Host is away
        vm.Selected!.Notes = "não salvo";

        var quitting = window.QuitAsync();
        Pump();
        var dialog = Assert.Single(window.OwnedWindows);
        Press(dialog, Tr.Get("common.cancel"));
        await quitting;

        Assert.Equal(0, hosts.Current.Shutdowns);
        Assert.True(window.IsVisible);
    });

    [Fact]
    public Task A_recording_reopened_after_a_drop_has_its_prompt() => Ui(async () =>
    {
        var first = MakeRecording("recording_20261212_100000");
        MakeRecording("recording_20261211_100000");
        var (vm, _, _) = await OpenAsync();
        var item = vm.Recordings.Single(r => r.Directory == first.Directory);
        var other = vm.Recordings.Single(r => r.Directory != first.Directory);
        vm.SelectedItem = item;
        var view = vm.Selected!;
        var prompt = view.Prompt;
        view.Prompt = null;
        view.Segments[0].Text = "boa tarde"; // typed and not sent: kept
        view.Speakers[0].Name = "Ana";

        vm.SelectedItem = other;
        vm.SelectedItem = item;

        Assert.Same(view, vm.Selected);
        Assert.Same(prompt, vm.Selected!.Prompt);
    });
}
