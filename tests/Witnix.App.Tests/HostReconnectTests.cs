using Avalonia.Threading;
using StreamJsonRpc;
using Witnix.App.Localization;
using Witnix.App.ViewModels;
using Witnix.Contracts;
using Witnix.Core.Recordings;

namespace Witnix.App.Tests;

/// The Host drops: the app says so, clears what it showed as recording, reconnects a limited
/// number of times and saves what was typed meanwhile. No Host process is started.
public sealed partial class HostReconnectTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("tt-drop-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static Task Ui(Func<Task> test) => UiSession.Instance.Dispatch(async () =>
    {
        await test();
        return true;
    }, TestContext.Current.CancellationToken);

    static void Pump() => Dispatcher.UIThread.RunJobs();

    static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++)
        {
            await Task.Delay(10);
            Pump();
        }
        Assert.True(done(), "timed out");
    }

    /// The connections the supervisor is given, one after the other.
    sealed class Hosts(string root)
    {
        public readonly List<(FakeHost Host, TaskCompletionSource Drop)> Connected = [];
        public int Tries;
        public Exception? Fails;
        public TaskCompletionSource? Gate;
        public Action<FakeHost>? OnConnect;
        public DateTime Now = new(2026, 12, 24, 10, 0, 0);

        public async Task<HostSession> Connect(CancellationToken ct)
        {
            Tries++;
            if (Gate is { } gate) await gate.Task;
            if (Fails is { } e) throw e;
            var next = (Host: new FakeHost(root), Drop: new TaskCompletionSource());
            OnConnect?.Invoke(next.Host);
            Connected.Add(next);
            return new HostSession(next.Host, next.Drop.Task, new CancellationTokenSource());
        }

        public FakeHost Current => Connected[^1].Host;
        public void Drop() => Connected[^1].Drop.SetResult();

        public HostSupervisor Supervise(HostLink link) => new(link, Connect, (_, _) => Task.CompletedTask, () => Now);
    }

    static readonly HostState Recording = new(RecordingStatus.Recording, null, DateTime.UtcNow, [], null, null, false);

    [Fact]
    public Task A_drop_clears_the_state_and_the_next_connection_takes_over() => Ui(async () =>
    {
        var (hosts, link) = (new Hosts(root), new HostLink());
        var supervisor = hosts.Supervise(link);
        var states = new List<HostState>();
        link.StateChanged += (_, s) => states.Add(s);
        await supervisor.StartAsync();
        var first = hosts.Current;
        first.Raise(Recording);

        hosts.Gate = new();
        hosts.Drop();
        await Until(() => hosts.Tries == 2);

        Assert.Equal(RecordingStatus.Idle, states[^1].Recording);
        await Assert.ThrowsAsync<HostUnavailableException>(() => link.SetPausedAsync(true, TestContext.Current.CancellationToken));
        first.Raise(Recording); // the old one has nothing more to say
        Assert.Equal(RecordingStatus.Idle, states[^1].Recording);

        hosts.Gate.SetResult();
        await Until(() => hosts.Connected.Count == 2);
        await link.SetPausedAsync(true, TestContext.Current.CancellationToken);
        Assert.Equal(["pause True"], hosts.Current.Calls);
        hosts.Current.Raise(Recording);
        Assert.Equal(RecordingStatus.Recording, states[^1].Recording);
    });

    [Fact]
    public Task Three_tries_in_ten_minutes_and_then_only_when_asked() => Ui(async () =>
    {
        var (hosts, link) = (new Hosts(root), new HostLink());
        var supervisor = hosts.Supervise(link);
        var failures = new List<HostFailure>();
        supervisor.Failed += failures.Add;
        await supervisor.StartAsync();

        hosts.Fails = new TimeoutException();
        hosts.Drop();
        await Until(() => failures.Count == 1);
        Assert.Equal(1 + HostSupervisor.Attempts, hosts.Tries);
        Assert.Equal([HostFailure.GaveUp], failures);

        hosts.Fails = null;
        supervisor.Retry();
        await Until(() => hosts.Connected.Count == 2);

        // that reconnection was one of three: a Host that keeps dying is given two more
        hosts.Drop();
        await Until(() => hosts.Connected.Count == 3);
        hosts.Drop();
        await Until(() => hosts.Connected.Count == 4);
        hosts.Drop();
        await Until(() => failures.Count == 2);
        Assert.Equal(4, hosts.Connected.Count);

        // ten minutes on, the count starts over
        supervisor.Retry();
        await Until(() => hosts.Connected.Count == 5);
        hosts.Now = hosts.Now.AddMinutes(11);
        hosts.Drop();
        await Until(() => hosts.Connected.Count == 6);
        Assert.Equal(2, failures.Count);
    });

    [Fact]
    public Task A_host_of_another_version_is_not_tried_again() => Ui(async () =>
    {
        var (hosts, link) = (new Hosts(root), new HostLink());
        var supervisor = hosts.Supervise(link);
        var failures = new List<HostFailure>();
        supervisor.Failed += failures.Add;
        await supervisor.StartAsync();

        hosts.Fails = new RemoteInvocationException("IPC contract version mismatch", -32000, (object?)null!);
        hosts.Drop();
        await Until(() => failures.Count == 1);

        Assert.Equal([HostFailure.Incompatible], failures);
        Assert.Equal(2, hosts.Tries);
    });

    [Fact]
    public Task Quitting_reconnects_nothing() => Ui(async () =>
    {
        var (hosts, link) = (new Hosts(root), new HostLink());
        var supervisor = hosts.Supervise(link);
        await supervisor.StartAsync();

        await supervisor.StopAsync();
        hosts.Drop(); // the Host exits because it was told to
        await Task.Delay(50);
        Pump();

        Assert.Equal(1, hosts.Tries);
    });

    [Fact]
    public Task A_host_started_while_quitting_is_told_to_exit() => Ui(async () =>
    {
        var (hosts, link) = (new Hosts(root), new HostLink());
        var supervisor = hosts.Supervise(link);
        await supervisor.StartAsync();
        hosts.Gate = new();
        hosts.Drop();
        await Until(() => hosts.Tries == 2);

        var stopped = supervisor.StopAsync();
        hosts.Gate.SetResult();
        await stopped;

        Assert.Equal(1, hosts.Current.Shutdowns);
        await Assert.ThrowsAsync<HostUnavailableException>(() => link.GetStateAsync(TestContext.Current.CancellationToken));
    });

    [Fact]
    public Task Over_a_real_pipe_a_dead_host_is_replaced_and_its_events_arrive() => Ui(async () =>
    {
        var pipe = Ipc.NewWorkerPipeName();
        var fake = new FakeHost(root);
        var servers = new List<IDisposable>();
        async Task Serve()
        {
            var stream = Ipc.CreateServerStream(pipe);
            await stream.WaitForConnectionAsync();
            var rpc = Ipc.Attach(stream);
            rpc.AddLocalRpcTarget(RpcTargetMetadata.FromShape<IHostApi>(), fake, new JsonRpcTargetOptions { NotifyClientOfEvents = true });
            rpc.StartListening();
            servers.Add(rpc);
            servers.Add(stream);
        }
        var serving = Serve(); // the first Host is up already
        var link = new HostLink();
        var supervisor = new HostSupervisor(link, ct => HostConnection.ConnectAsync(pipe, "Local\\" + pipe, () => serving = Serve(), ct));
        var states = new List<HostState>();
        var restored = 0;
        link.StateChanged += (_, s) => states.Add(s);
        supervisor.Restored += () => restored++;
        try
        {
            await supervisor.StartAsync();
            await serving;
            fake.Raise(Recording);
            await Until(() => states is [.., { Recording: RecordingStatus.Recording }]);

            foreach (var s in servers.ToList()) s.Dispose();
            await Until(() => states is [.., { Recording: RecordingStatus.Idle }]);
            await Until(() => restored == 1);
            await serving;

            fake.Raise(Recording);
            await Until(() => states is [.., { Recording: RecordingStatus.Recording }]);
            Assert.Equal(RecordingStatus.Recording, (await link.GetStateAsync(TestContext.Current.CancellationToken)).Recording);
        }
        finally
        {
            await supervisor.StopAsync();
            supervisor.Dispose();
            foreach (var s in servers) s.Dispose();
        }
    });

    [Fact]
    public Task A_click_that_reaches_nothing_does_not_close_the_app() => Ui(async () =>
    {
        var link = new HostLink();
        var done = false;
        Dispatcher.UIThread.Post(async void () =>
        {
            try { await link.SetPausedAsync(true, TestContext.Current.CancellationToken); }
            finally { done = true; }
        });
        await Until(() => done);
        Pump(); // where an exception no handler caught is thrown again
    });

    RecordingFolder MakeRecording(string name)
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, name)).FullName);
        var meta = RecordingMetadata.Start(rec, new DateTime(2026, 12, 12, 10, 0, 0));
        meta.Stop(new DateTime(2026, 12, 12, 10, 1, 0), 60, new Dictionary<string, string>());
        rec.WriteMetadata(meta);
        var t = Transcript.Create("pt", 10);
        t.Add(0, 2, "bom dia", "SPEAKER_00");
        rec.WriteTranscript(t);
        File.WriteAllText(rec.PathOf(RecordingFolder.NotesFile), "antes");
        return rec;
    }

    async Task<(MainViewModel Vm, Hosts Hosts, HostSupervisor Supervisor)> OpenAsync()
    {
        Tr.Instance.Use("pt-BR");
        var (hosts, link) = (new Hosts(root), new HostLink());
        var supervisor = hosts.Supervise(link);
        await supervisor.StartAsync();
        var vm = new MainViewModel(link, a => a(), null);
        supervisor.Lost += vm.OnHostLost;
        supervisor.Restored += async () => await vm.OnHostRestoredAsync();
        supervisor.Failed += vm.OnHostFailed;
        vm.RetryHost = supervisor.Retry;
        await vm.LoadAsync();
        return (vm, hosts, supervisor);
    }

    [Fact]
    public Task Recording_leaves_the_screen_and_the_notice_says_it_was_interrupted() => Ui(async () =>
    {
        var (vm, hosts, _) = await OpenAsync();
        hosts.Current.Raise(Recording);
        var dropped = 0;
        vm.HostDropped += () => dropped++;
        Assert.True(vm.IsRecording);

        hosts.Gate = new();
        hosts.Drop();
        await Until(() => !vm.IsRecording);
        Assert.Equal(Tr.Get("host.lost.recording"), vm.HostNotice);
        Assert.Equal("00:00", vm.Elapsed);
        Assert.Equal(1, dropped);

        hosts.Gate.SetResult();
        await Until(() => vm.HostNotice == Tr.Get("host.recovering"));
        Assert.False(vm.IsRecording);
    });

    [Fact]
    public Task Giving_up_offers_another_try() => Ui(async () =>
    {
        var (vm, hosts, _) = await OpenAsync();
        hosts.Fails = new TimeoutException();
        hosts.Drop();
        await Until(() => vm.CanRetryHost);
        Assert.Equal(Tr.Get("host.gave_up"), vm.HostNotice);

        hosts.Fails = null;
        vm.RetryHostConnectionCommand.Execute(null);
        await Until(() => vm.HostNotice is null);
        Assert.False(vm.CanRetryHost);
    });

    [Fact]
    public Task Notes_and_a_correction_typed_while_down_are_saved_after() => Ui(async () =>
    {
        var first = MakeRecording("recording_20261212_100000");
        MakeRecording("recording_20261211_100000");
        var (vm, hosts, _) = await OpenAsync();
        vm.SelectedItem = vm.Recordings.Single(r => r.Directory == first.Directory);
        var view = vm.Selected!;
        hosts.Gate = new();
        hosts.Drop();
        await Until(() => hosts.Tries == 2);

        view.Notes = "antes\ndurante a queda";
        await Assert.ThrowsAsync<HostUnavailableException>(() => view.SaveNotesCommand.ExecuteAsync(null));
        Assert.False(view.NotesSaved);
        view.Segments[0].Text = "boa tarde";
        await Assert.ThrowsAsync<HostUnavailableException>(() => view.Segments[0].CommitCommand.ExecuteAsync(null));
        view.Reload();
        Assert.Equal("boa tarde", view.Segments[0].Text);

        // another recording is opened meanwhile: what was typed in this one is not lost
        vm.SelectedItem = vm.Recordings.Single(r => r.Directory != first.Directory);
        Pump();

        hosts.Gate.SetResult();
        await Until(() => hosts.Connected.Count == 2 && hosts.Current.Calls.Count >= 2);
        Assert.Equal(["notes antes\ndurante a queda", "edit 0 boa tarde"], hosts.Current.Calls);
    });

    [Fact]
    public Task Notes_count_as_saved_only_after_the_host_answers() => Ui(async () =>
    {
        var rec = MakeRecording("recording_20261212_100000");
        var host = new FakeHost(root);
        var view = new RecordingViewModel(host, rec.Directory, null);
        view.Notes = "novo";
        var answer = new TaskCompletionSource();
        host.NotesSave = _ => answer.Task;

        var saving = view.SaveNotesCommand.ExecuteAsync(null);
        Assert.False(view.NotesSaved);
        answer.SetException(new HostUnavailableException());
        await Assert.ThrowsAsync<HostUnavailableException>(() => saving);
        Assert.False(view.NotesSaved);

        host.NotesSave = null;
        await view.SaveNotesCommand.ExecuteAsync(null);
        Assert.True(view.NotesSaved);
        Assert.Equal(["notes novo", "notes novo"], host.Calls);
    });

    [Fact]
    public Task The_hosts_own_notice_of_a_save_does_not_reload_over_typing() => Ui(async () =>
    {
        var rec = MakeRecording("recording_20261212_100000");
        var host = new FakeHost(root);
        var view = new RecordingViewModel(host, rec.Directory, null);
        view.Notes = "antes e depois";
        var answer = new TaskCompletionSource();
        host.NotesSave = n =>
        {
            File.WriteAllText(rec.PathOf(RecordingFolder.NotesFile), n);
            return answer.Task;
        };

        var saving = view.SaveNotesCommand.ExecuteAsync(null);
        view.Notes += ", digitando";
        view.Reload(); // RecordingChanged, before the answer
        Assert.Equal("antes e depois, digitando", view.Notes);
        answer.SetResult();
        await saving;

        Assert.Equal("antes e depois, digitando", view.Notes);
        Assert.False(view.NotesSaved);
    });

    [Fact]
    public Task A_save_that_reached_the_file_but_not_the_answer_is_not_doubled() => Ui(async () =>
    {
        var rec = MakeRecording("recording_20261212_100000");
        var host = new FakeHost(root);
        var view = new RecordingViewModel(host, rec.Directory, null);
        view.Notes = "antes e depois";
        host.NotesSave = n =>
        {
            File.WriteAllText(rec.PathOf(RecordingFolder.NotesFile), n);
            return Task.FromException(new HostUnavailableException());
        };
        await Assert.ThrowsAsync<HostUnavailableException>(() => view.SaveNotesCommand.ExecuteAsync(null));
        view.Notes += ", mais";

        view.Reload();

        Assert.Equal("antes e depois, mais", view.Notes);
    });
}
