using Witnix.Contracts;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.Host.Tests;

/// Deleting goes to the Recycle Bin. Nothing here reaches the user's: the bin is a fake, or the
/// real shell call with a sink that refuses everything.
public sealed class RecycleBinTests : IDisposable
{
    readonly string home = Directory.CreateTempSubdirectory("witnix-teste-bin-").FullName;
    readonly CancellationTokenSource exit = new();
    readonly FakeBin bin;
    readonly HostCore core;
    readonly List<string> changed = [];

    public RecycleBinTests()
    {
        bin = new FakeBin(Path.Combine(home, "bin"));
        core = new HostCore(new AppPaths(home), new MemorySecrets(), exit) { RecycleBin = bin };
        core.SaveSettings(new AppSettings { Output = { Directory = Path.Combine(home, "recordings") } });
        core.RecordingChanged += (_, d) => changed.Add(d);
    }

    public void Dispose()
    {
        exit.Cancel();
        exit.Dispose();
        Directory.Delete(home, recursive: true);
    }

    internal sealed class FakeBin(string into) : IRecycleBin
    {
        public readonly HashSet<string> Unfit = [], Refused = [], Failing = [];
        public bool CanRecycle(IReadOnlyList<string> paths, ref long batch) => !paths.Any(Unfit.Contains);
        public bool Recycle(string dir)
        {
            if (Failing.Contains(dir)) throw new IOException("in use");
            if (Refused.Contains(dir)) return false;
            Directory.CreateDirectory(into);
            Directory.Move(dir, Path.Combine(into, Path.GetFileName(dir)));
            return true;
        }
    }

    string Recording(string name)
    {
        var dir = Directory.CreateDirectory(Path.Combine(home, "recordings", "recording_" + name)).FullName;
        var rec = new RecordingFolder(dir);
        rec.WriteMetadata(RecordingMetadata.Start(rec, new DateTime(2026, 12, 12, 10, 0, 0)));
        File.WriteAllText(Path.Combine(dir, "mic.wav"), "audio");
        return dir;
    }

    static bool Intact(string dir) => File.Exists(Path.Combine(dir, RecordingFolder.MetadataFile)) && File.Exists(Path.Combine(dir, "mic.wav"));

    [Fact]
    public void The_whole_folder_goes_to_the_bin_with_its_metadata()
    {
        var dir = Recording("a");
        core.Queue.Enqueue(dir);

        var result = core.Delete([dir]);

        Assert.Empty(result.NeedsConfirmation);
        Assert.Empty(result.Errors);
        Assert.False(Directory.Exists(dir));
        Assert.True(Intact(Path.Combine(home, "bin", "recording_a")));
        Assert.Empty(core.Queue.Snapshot());
        Assert.Equal([dir], changed);
    }

    [Theory]
    [InlineData(true)] // known beforehand: network, removable, over the quota
    [InlineData(false)] // the shell says so
    public void What_cannot_be_recycled_is_left_alone_until_confirmed(bool beforehand)
    {
        var dir = Recording("a");
        core.Queue.Enqueue(dir);
        (beforehand ? bin.Unfit : bin.Refused).Add(dir);

        var result = core.Delete([dir]);

        Assert.Equal([dir], result.NeedsConfirmation);
        Assert.Empty(result.Errors);
        Assert.True(Intact(dir));
        Assert.Equal([dir], core.Queue.Snapshot());

        Assert.Empty(core.DeletePermanently([dir]).Errors);
        Assert.False(Directory.Exists(dir));
        Assert.Empty(core.Queue.Snapshot());
    }

    [Fact]
    public void Without_a_bin_nothing_is_deleted_unasked()
    {
        var dir = Recording("a");
        var bare = new HostCore(new AppPaths(home), new MemorySecrets(), exit);
        Assert.Equal([dir], bare.Delete([dir]).NeedsConfirmation);
        Assert.True(Intact(dir));
    }

    [Fact]
    public void One_that_fails_does_not_stop_the_others()
    {
        var (a, b, c) = (Recording("a"), Recording("b"), Recording("c"));
        core.Queue.Enqueue(b);
        bin.Failing.Add(b);

        var result = core.Delete([a, b, c]);

        Assert.Contains("recording_b", Assert.Single(result.Errors));
        Assert.True(Intact(b));
        Assert.Equal([b], core.Queue.Snapshot()); // still to be transcribed
        Assert.False(Directory.Exists(a));
        Assert.False(Directory.Exists(c));
        Assert.Equal([a, b, c], changed);
    }

    [Fact]
    public async Task The_folder_does_not_move_in_the_middle_of_a_metadata_update()
    {
        var dir = Recording("a");
        Task<DeleteResult>? deleting = null;

        RecordingStore.Update(new RecordingFolder(dir), _ =>
        {
            deleting = Task.Run(() => core.Delete([dir]), TestContext.Current.CancellationToken);
            Assert.False(deleting.Wait(300, TestContext.Current.CancellationToken));
        });

        Assert.Empty((await deleting!).Errors);
        Assert.False(Directory.Exists(dir)); // and the update did not bring it back
    }

    [Fact]
    public void A_held_file_stops_a_permanent_delete_before_anything_goes()
    {
        var (a, b) = (Recording("a"), Recording("b"));
        DeleteResult result;
        using (new FileStream(Path.Combine(a, "mic.wav"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            result = core.DeletePermanently([a, b]);

        Assert.Contains("recording_a", Assert.Single(result.Errors));
        Assert.True(Intact(a));
        Assert.False(Directory.Exists(b));
    }

    [Theory]
    [InlineData("root")]
    [InlineData("outside")]
    [InlineData("nested")]
    [InlineData("other name")]
    [InlineData("relative")]
    [InlineData("escaping")]
    public void Only_a_recording_folder_of_the_library_is_ever_deleted(string what)
    {
        var rec = Recording("a");
        var root = Path.GetDirectoryName(rec)!;
        var target = what switch
        {
            "root" => root,
            "outside" => Directory.CreateDirectory(Path.Combine(home, "recording_outside")).FullName,
            "nested" => Directory.CreateDirectory(Path.Combine(rec, "recording_nested")).FullName,
            "other name" => Directory.CreateDirectory(Path.Combine(root, "photos")).FullName,
            "relative" => Path.Combine("recordings", "recording_a"),
            _ => Path.Combine(rec, ".."),
        };

        foreach (var result in new[] { core.Delete([target]), core.DeletePermanently([target]) })
        {
            Assert.Single(result.Errors);
            Assert.Empty(result.NeedsConfirmation);
        }

        if (Path.IsPathRooted(target)) Assert.True(Directory.Exists(target));
        Assert.True(Intact(rec));
        Assert.False(Directory.Exists(Path.Combine(home, "bin")));
    }

    /// Outside Windows: a program that takes any arguments, as cmd.exe does, and only waits.
    string SilentProgram()
    {
        var path = Path.Combine(home, "silent.sh");
        File.WriteAllText(path, "#!/bin/sh\nsleep 60\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        return path;
    }

    /// Runs `test` while the recording's job is running: its "Worker" never answers.
    async Task WhileTranscribing(string dir, Action test)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var worker = new WorkerSupervisor(OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : SilentProgram());
        core.Runner = new JobRunner(core, worker);
        using var stop = new CancellationTokenSource();
        core.Queue.Enqueue(dir);
        var running = core.Runner.RunAsync(stop.Token);
        try
        {
            Assert.True(SpinWait.SpinUntil(() => core.State.CurrentJob is not null && worker.ProcessId is not null, TimeSpan.FromSeconds(10)));
            test();
            await Task.Delay(1500, ct); // long enough for the cancelled job to wind down
        }
        finally
        {
            stop.Cancel();
            try { await running; }
            catch (OperationCanceledException) { } // the job was cut off by the stop
        }
    }

    [Fact]
    public async Task Quitting_ends_the_running_job_at_once_and_keeps_it_queued()
    {
        var dir = Recording("a");
        await using var worker = new WorkerSupervisor(OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : SilentProgram());
        using var stop = new CancellationTokenSource();
        core.Queue.Enqueue(dir);
        var running = new JobRunner(core, worker).RunAsync(stop.Token);
        Assert.True(SpinWait.SpinUntil(() => worker.ProcessId is not null, TimeSpan.FromSeconds(10)));

        stop.Cancel();

        Assert.Null(worker.ProcessId);
        await running.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal([dir], core.Queue.Snapshot());
    }

    [Theory]
    [InlineData("refused")] // the user is asked, and may say no
    [InlineData("failing")]
    [InlineData("held, for good")]
    public async Task A_running_job_goes_back_to_the_queue_when_the_recording_stays(string how)
    {
        var dir = Recording("a");
        await WhileTranscribing(dir, () =>
        {
            if (how == "held, for good")
            {
                using var held = new FileStream(Path.Combine(dir, "mic.wav"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                Assert.Single(core.DeletePermanently([dir]).Errors);
                return;
            }
            (how == "refused" ? bin.Refused : bin.Failing).Add(dir);
            core.Delete([dir]);
        });
        Assert.True(Intact(dir));
        Assert.Equal([dir], core.Queue.Snapshot());
    }

    [Theory]
    [InlineData(false)] // the Cancel button
    [InlineData(true)]
    public async Task A_cancelled_or_deleted_job_leaves_the_queue(bool delete)
    {
        var dir = Recording("a");
        await WhileTranscribing(dir, () =>
        {
            if (delete) core.Delete([dir]);
            else core.Runner!.CancelCurrent();
        });
        Assert.Empty(core.Queue.Snapshot());
    }

    [Fact]
    public void A_folder_already_gone_is_just_deleted()
    {
        var dir = Path.Combine(home, "recordings", "recording_gone");
        var result = core.Delete([dir]);
        Assert.Empty(result.Errors);
        Assert.Empty(result.NeedsConfirmation);
        Assert.Equal([dir], changed);
    }

#if !MACOS
    // need: the files plus 1 MB each (clusters, the bin's own records), within 95% of the quota
    [Theory]
    [InlineData("ample", false, true)]
    [InlineData("need+6%", false, true)]
    [InlineData("need", false, false)] // inside the 5% margin
    [InlineData("files", false, false)] // the lengths alone would fit
    [InlineData("ample", true, false)] // "do not move files to the Recycle Bin"
    [InlineData(null, false, false)] // no bin known for the volume
    public void A_folder_fits_only_well_within_the_volumes_bin(string? quota, bool nuke, bool fits)
    {
        var files = Directory.EnumerateFiles(Recording("a")).Select(f => new FileInfo(f).Length).ToList();
        var need = files.Sum() + files.Count * (1L << 20);
        BinLimit? limit = quota is null ? null : new BinLimit(quota switch
        {
            "ample" => long.MaxValue,
            "need+6%" => need * 106 / 100,
            "need" => need,
            _ => files.Sum(),
        }, nuke);
        Assert.Equal(fits, new WindowsRecycleBin(_ => limit).CanRecycle(Path.Combine(home, "recordings", "recording_a")));
    }

    [Fact]
    public void A_network_path_has_no_bin() => Assert.Null(WindowsRecycleBin.LimitOf(@"\\witnix-teste-server\share\recording_a"));

    [Fact]
    public void A_local_bin_limit_is_read_in_megabytes()
    {
        // null on a machine whose volume never had a Recycle Bin configured
        if (WindowsRecycleBin.LimitOf(home) is { } limit) Assert.Equal(0, limit.MaxBytes % (1 << 20));
    }

    [Fact]
    public void The_shell_call_moves_nothing_when_the_sink_refuses()
    {
        var dir = Recording("a");
        uint? seen = null;

        Assert.False(WindowsRecycleBin.Shell(dir, flags => { seen = flags; return false; }));

        Assert.NotNull(seen);
        Assert.True(Intact(dir));
    }

    [Fact]
    public void A_path_the_shell_cannot_open_is_an_error() =>
        Assert.Throws<IOException>(() => WindowsRecycleBin.Shell(Path.Combine(home, "missing"), _ => false));
#endif
}
