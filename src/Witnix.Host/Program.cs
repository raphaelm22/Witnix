// Witnix.Host: owns the recording session and the job queue, and supervises the Worker.
// Started by the UI; one instance per Windows user. Runs as a user process, not a Windows
// Service: a service lives in session 0, outside the user's audio session and HKCU.
//
// Usage: Witnix.Host [--home <dir>]   (--home: a profile folder other than the user's, for tests)

using System.Diagnostics;
using Witnix.Contracts;
using Witnix.Core.Settings;
using Witnix.Host;

using var mutex = new Mutex(initiallyOwned: true, Ipc.HostMutexName(), out var first);
if (!first) return 0; // already running; the UI connects to that one

// capture runs here and must not be starved by inference
// (on macOS a process cannot raise its own priority; Core Audio's threads are real time anyway)
if (OperatingSystem.IsWindows())
    using (var self = Process.GetCurrentProcess()) self.PriorityClass = ProcessPriorityClass.AboveNormal;

var home = args.SkipWhile(a => a != "--home").Skip(1).FirstOrDefault();
using var exit = new CancellationTokenSource();
var paths = new AppPaths(home);
HostLog.Init(paths.Logs);
HostLog.Hook();
Witnix.Audio.CaptureLog.Write = m => HostLog.Write("capture: " + m);
HostLog.Write($"host started, version {HostService.AppVersion}");
#if MACOS
var core = new HostCore(paths, new Native.KeychainSecretStore(), exit) { RecycleBin = new MacTrash() };
#else
var core = new HostCore(paths, new Native.CredentialManagerSecretStore(), exit) { RecycleBin = new WindowsRecycleBin() };
#endif

var workerPath = Path.Combine(AppContext.BaseDirectory, Ipc.Executable("Witnix.Worker"));
await using var worker = new WorkerSupervisor(workerPath, home is null ? [] : ["--home", home]);
var runner = new JobRunner(core, worker);
core.Runner = runner;
core.Worker = worker;
var uiPath = Path.Combine(AppContext.BaseDirectory, Ipc.Executable("Witnix"));
#if MACOS
if (Native.AppPackage.Bundle is { } bundle)
{
    // through Launch Services, so that it is the app that runs, with its permissions and one instance
    void Open(params string[] more) => Process.Start(new ProcessStartInfo("/usr/bin/open", ["-g", "-a", bundle, .. more]) { UseShellExecute = false })?.Dispose();
    core.RelaunchUi = () => Open();
    core.OpenUiInTray = () => Open("--args", "--tray");
}
else
#endif
if (File.Exists(uiPath))
{
    core.RelaunchUi = () => Process.Start(new ProcessStartInfo(uiPath) { UseShellExecute = false })?.Dispose();
    core.OpenUiInTray = () => Process.Start(new ProcessStartInfo(uiPath, "--tray") { UseShellExecute = false })?.Dispose();
}
var session = Process.GetCurrentProcess().SessionId;
core.UiRunning = () => Process.GetProcessesByName(Path.GetFileNameWithoutExtension(uiPath)).Any(p => !OperatingSystem.IsWindows() || p.SessionId == session);

// lists what a crash left before the pipe is served, and mixes it while it is; jobs come after
var recovery = core.RecoverAsync();
var jobs = Task.Run(() => HostCore.AfterRecoveryAsync(recovery, () => runner.RunAsync(exit.Token)));
using var silentCheck = new Timer(HostLog.Guarded("silent warning", core.RefreshSilentWarning), null, 1000, 1000);
var meetingCheck = Task.Run(async () =>
{
    using var tick = new PeriodicTimer(TimeSpan.FromSeconds(2));
    try
    {
        var presence = new Witnix.Core.Meetings.MeetingPresence(Witnix.Core.Meetings.MeetingPresence.DefaultSoundMemory);
        var callWindows = new Witnix.Core.Meetings.TeamsCallWindows();
        string? lastSeen = null;
        var paused = false;
        while (await tick.WaitForNextTickAsync(exit.Token))
        {
            // idle with automatic recording off, nothing needs it; it starts afresh after
            if (!core.MeetingCheckNeeded())
            {
                if (!paused) HostLog.Write("meeting check: paused (not recording, automatic recording off)");
                paused = true;
                continue;
            }
            if (paused)
            {
                paused = false;
                presence = new Witnix.Core.Meetings.MeetingPresence(Witnix.Core.Meetings.MeetingPresence.DefaultSoundMemory);
                callWindows = new Witnix.Core.Meetings.TeamsCallWindows();
                lastSeen = null;
            }
            // one tick that fails is logged, and the next one tries again: the check never stops
            try
            {
                var mic = Witnix.Core.Meetings.MeetingApps.UsingMicrophone(Native.MicUsageReader.Read());
                IReadOnlyList<Witnix.Core.Meetings.TeamsWindow> windows = [];
                IReadOnlySet<nint> calls = new HashSet<nint>();
                var sound = false;
                bool? stream = null;
                try
                {
                    (stream, sound) = Native.TeamsAudio.State();
                    // a window's call controls are only looked for while Teams has call audio open
                    windows = Native.MeetingWindows.Teams(checkCalls: stream != false);
                    calls = callWindows.Update(windows, stream).Select(w => w.Handle).ToHashSet();
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)
                {
                    HostLog.Write("meeting detection: " + e.Message);
                }
                var window = calls.Count > 0;
                var (started, inProgress) = presence.Update(mic, window, sound, stream, DateTime.UtcNow);
                // what the meeting check sees, when it changes (no titles: those are the user's)
                var audio = stream is null ? "unknown" : stream == true ? (sound ? "playing" : "open, silent") : "none";
                var seen = $"mic [{string.Join(", ", mic.Order())}], Teams call window {(window ? "open" : "none")}, Teams audio {audio}";
                if (seen != lastSeen) HostLog.Write("meeting check: " + (lastSeen = seen));
                if (stream != false) core.NoteTeamsMicrophones();
                await core.CheckMeetingStartAsync(started, windows, calls, stream);
                await core.CheckMeetingEndAsync(() => inProgress);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                HostLog.Write($"meeting check failed, trying again: {e.GetType().Name}: {e.Message}");
            }
        }
    }
    catch (OperationCanceledException) { }
});

await Ipc.ServeAsync<IHostApi>(Ipc.HostPipeName(), () => new HostService(core), exit.Token,
    e => HostLog.Write("the pipe keeps failing: " + e.Message));
await jobs;
await core.PromptsDone(); // the exit stops what is running
return 0;
