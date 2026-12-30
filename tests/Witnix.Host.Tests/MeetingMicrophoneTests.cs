using Witnix.Audio;
using Witnix.Contracts;
using Witnix.Core.Meetings;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;
using Xunit;

namespace Witnix.Host.Tests;

/// The recording's microphone follows Teams': clock, devices and the mute button are all faked.
public sealed class MeetingMicrophoneTests : IDisposable
{
    const string Teams = MeetingPresence.Teams;
    readonly string home = Directory.CreateTempSubdirectory("tt-mic-").FullName;
    readonly CancellationTokenSource exit = new();
    readonly HostCore core;
    readonly DateTime start = DateTime.UtcNow;
    TimeSpan passed, asleep;
    List<string>? held = [];
    MuteButton? button;
    readonly List<string> opened = [];
    Device? device;

    public MeetingMicrophoneTests()
    {
        core = new HostCore(new AppPaths(home), new MemorySecrets(), exit)
        {
            CaptureSources = () => (null, [new RecordingStateTests.FakeMic()]),
            Clocks = new Clocks(() => start + passed + asleep, () => passed),
            MicTick = Timeout.InfiniteTimeSpan,
            AppMicrophones = _ => held,
            DefaultMeetingMicrophone = () => held?.FirstOrDefault() ?? "default",
            OpenMicrophone = id =>
            {
                opened.Add(id);
                return device = new Device(id);
            },
            ReadMuteButton = windows => windows.Count > 0 ? button : null,
            DescribeMicrophone = id => id,
            DefaultForCalls = () => "default",
        };
        core.SaveSettings(new AppSettings
        {
            Output = { Directory = Path.Combine(home, "recordings") },
            General = { AutoRecord = true, AutoRecordApps = [Teams], AutoTranscribe = false, MinRecordingLength = 0 },
        });
    }

    public void Dispose()
    {
        exit.Dispose();
        try { Directory.Delete(home, recursive: true); } catch (IOException) { }
    }

    sealed class Device(string id) : ICaptureSource
    {
        public string Name => id;
        public string? DeviceId => id;
        public int SampleRate => 48000;
        public bool Stopped;
        public bool Stalled { get; set; }
        public event Action<float[]>? Samples;
        public void Start() { }
        public void Speak(int frames = 4800) => Samples?.Invoke(Enumerable.Repeat(0.5f, frames).ToArray());
        public void Stop() => Stopped = true;
        public void Dispose() { }
    }

    static readonly TeamsWindow Call = new(1, "Weekly sync | me@contoso.com | Microsoft Teams", true);
    static MuteButton Live => new("Mute mic", null, null, null);
    static MuteButton Muted => new("Unmute mic", null, null, null);

    void Tick(double seconds = 0.25)
    {
        passed += TimeSpan.FromSeconds(seconds);
        core.MeetingMic!.Tick();
    }

    void Run(double seconds)
    {
        for (var t = 0.0; t < seconds; t += 0.25) Tick();
    }

    Task Check(bool onMic, bool window, bool? stream, double after = 2)
    {
        passed += TimeSpan.FromSeconds(after);
        var started = onMic ? new HashSet<string> { Teams } : [];
        return core.CheckMeetingStartAsync(started, window ? [Call] : [], window ? new HashSet<nint> { 1 } : [], stream);
    }

    async Task StartInCallAsync()
    {
        await core.AutoStartAsync(Teams, [Call], new HashSet<nint> { 1 });
        Assert.Equal(RecordingStatus.Recording, core.State.Recording);
    }

    /// The level of what the device says now, as it reaches the track.
    float Said()
    {
        var peak = 0f;
        var spoken = false;
        using var updates = new SemaphoreSlim(0);
        void Hear(object? _, LevelUpdate l)
        {
            peak = Math.Max(peak, l.Mic);
            if (Volatile.Read(ref spoken)) updates.Release();
        }
        core.Levels += Hear;
        device!.Speak();
        Volatile.Write(ref spoken, true);
        // the meters' own timer: the first update may have been under way already
        for (var i = 0; i < 2; i++) Assert.True(updates.Wait(TimeSpan.FromSeconds(20)));
        core.Levels -= Hear;
        return peak;
    }

    [Fact]
    public async Task Nothing_is_recorded_on_the_pre_join_screen_however_long_it_stays()
    {
        for (var i = 0; i < 100; i++) await Check(onMic: true, window: false, stream: false);
        Assert.Equal(RecordingStatus.Idle, core.State.Recording);

        await Check(onMic: true, window: true, stream: true);
        Assert.Equal(RecordingStatus.Recording, core.State.Recording);
        await core.StopRecordingAsync();
    }

    [Fact]
    public async Task Another_apps_meeting_is_recorded_while_teams_waits_on_the_pre_join_screen()
    {
        var settings = core.Settings.Clone();
        settings.General.AutoRecordApps = [Teams, "Zoom"];
        core.SaveSettings(settings);
        for (var i = 0; i < 5; i++) await Check(onMic: true, window: false, stream: false);
        Assert.Equal(RecordingStatus.Idle, core.State.Recording);

        for (var i = 0; i < 5; i++)
        {
            passed += TimeSpan.FromSeconds(2);
            await core.CheckMeetingStartAsync(new HashSet<string> { Teams, "Zoom" }, [], new HashSet<nint>(), false);
        }

        Assert.Equal(RecordingStatus.Recording, core.State.Recording);
        Assert.Equal("Zoom", core.State.AutoStartedBy);
        await core.CheckMeetingStartAsync(new HashSet<string> { Teams, "Zoom" }, [], new HashSet<nint>(), false);
        await core.StopRecordingAsync();

        // stopped by hand, the same meeting is not recorded again
        for (var i = 0; i < 5; i++)
        {
            passed += TimeSpan.FromSeconds(2);
            await core.CheckMeetingStartAsync(new HashSet<string> { Teams, "Zoom" }, [], new HashSet<nint>(), false);
        }
        Assert.Equal(RecordingStatus.Idle, core.State.Recording);

        // the Teams call that was waited for all along still is
        await Check(onMic: true, window: true, stream: true);
        Assert.Equal(Teams, core.State.AutoStartedBy);
        await core.StopRecordingAsync();
    }

    [Fact]
    public async Task Teams_without_the_microphone_leaves_it_closed_before_during_and_after()
    {
        await StartInCallAsync();
        Assert.Equal(VoiceOff.NoMeetingMicrophone, core.State.VoiceOff);
        Run(30);
        Assert.Empty(opened);
        Assert.False(core.State.MicStalled);

        held = ["usb"];
        Run(2.5);
        Assert.Empty(opened);
        Run(1.5);
        Assert.Equal(["usb"], opened);
        Assert.Equal(VoiceOff.None, core.State.VoiceOff);

        held = [];
        Run(1);
        Assert.True(device!.Stopped);
        Assert.Equal(VoiceOff.NoMeetingMicrophone, core.State.VoiceOff);
        Run(30);
        Assert.Equal(["usb"], opened);
        await core.StopRecordingAsync();
        Assert.Equal(VoiceOff.None, core.State.VoiceOff);
    }

    [Fact]
    public async Task A_reading_of_the_microphones_that_failed_keeps_it_open()
    {
        held = ["usb"];
        await StartInCallAsync();
        Run(4);
        held = null;
        Run(2);
        Assert.False(device!.Stopped);
        Assert.Equal(VoiceOff.None, core.State.VoiceOff);
        await core.StopRecordingAsync();
    }

    static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// A call that hangs until let go.
    sealed class Hang
    {
        public readonly ManualResetEventSlim Entered = new(), LetGo = new();
        public bool GaveUp; // nobody let go: whoever waited for it was held
        public void Wait()
        {
            Entered.Set();
            GaveUp |= !LetGo.Wait(TimeSpan.FromSeconds(20));
        }
    }

    Task TickAside()
    {
        var mic = core.MeetingMic!;
        passed += TimeSpan.FromSeconds(0.25);
        return Task.Factory.StartNew(mic.Tick, Ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    [Fact]
    public async Task A_stop_does_not_wait_for_a_slow_device_open_and_the_late_device_is_closed()
    {
        var hang = new Hang();
        var open = core.OpenMicrophone;
        core.OpenMicrophone = id =>
        {
            hang.Wait();
            return open(id);
        };
        held = ["usb"];
        await StartInCallAsync();
        var dir = core.State.RecordingDirectory!;
        Run(3);
        var late = TickAside();
        Assert.True(hang.Entered.Wait(TimeSpan.FromSeconds(10), Ct));
        core.MeetingMic!.LeaveLimit = TimeSpan.FromSeconds(1);
        var duration = passed;

        var stop = core.StopRecordingAsync();
        passed += TimeSpan.FromSeconds(5); // while it waits
        await stop.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.False(hang.GaveUp);
        Assert.Equal(RecordingStatus.Idle, core.State.Recording);
        Assert.Equal(duration.TotalSeconds, new RecordingFolder(dir).LoadMetadata()!.Duration ?? 0, 1);
        Assert.Equal(duration.TotalSeconds, WavJoiner.Frames(Path.Combine(dir, RecordingCapture.MicFile)) / (double)AudioFile.SpeechRate, 1);
        hang.LetGo.Set();
        await late;
        Assert.True(device!.Stopped);
        Assert.Equal(VoiceOff.None, core.State.VoiceOff);
    }

    [Fact]
    public async Task The_computer_going_to_sleep_while_a_stop_waits_cuts_nothing()
    {
        var hang = new Hang();
        await StartInCallAsync();
        var dir = core.State.RecordingDirectory!;
        Run(10);
        core.AppMicrophones = _ =>
        {
            hang.Wait();
            return [];
        };
        var late = TickAside();
        Assert.True(hang.Entered.Wait(TimeSpan.FromSeconds(10), Ct));
        var duration = passed;

        var stop = core.StopRecordingAsync();
        asleep = TimeSpan.FromHours(1); // while it waits
        await stop.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(duration.TotalSeconds, WavJoiner.Frames(Path.Combine(dir, RecordingCapture.MicFile)) / (double)AudioFile.SpeechRate, 0.1);
        hang.LetGo.Set();
        await late;
    }

    [Fact]
    public async Task A_late_stop_of_a_paused_recording_cuts_nothing()
    {
        var hang = new Hang();
        await StartInCallAsync();
        var dir = core.State.RecordingDirectory!;
        Run(10);
        await core.SetPausedAsync(true);
        var duration = passed;
        core.AppMicrophones = _ =>
        {
            hang.Wait();
            return [];
        };
        var late = TickAside();
        Assert.True(hang.Entered.Wait(TimeSpan.FromSeconds(10), Ct));

        var stop = core.StopRecordingAsync();
        passed += TimeSpan.FromSeconds(5); // while it waits
        await stop.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(duration.TotalSeconds, WavJoiner.Frames(Path.Combine(dir, RecordingCapture.MicFile)) / (double)AudioFile.SpeechRate, 1);
        hang.LetGo.Set();
        await late;
    }

    [Fact]
    public async Task A_hung_read_of_the_mute_button_keeps_neither_the_microphone_nor_the_stop()
    {
        var hang = new Hang();
        var read = core.ReadMuteButton;
        var hung = false;
        core.ReadMuteButton = windows =>
        {
            if (hung && windows.Count > 0) hang.Wait();
            return read(windows);
        };
        held = ["usb"];
        button = Muted;
        await StartInCallAsync();
        Run(4);
        hung = true;
        var late = TickAside();
        Assert.True(hang.Entered.Wait(TimeSpan.FromSeconds(10), Ct));

        held = [];
        await TickAside().WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await TickAside().WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.True(device!.Stopped);
        // and what was read before the hang expires
        Run(11);
        Assert.Equal(VoiceOff.NoMeetingMicrophone, core.State.VoiceOff);

        core.MeetingMic!.LeaveLimit = TimeSpan.FromSeconds(1);
        await core.StopRecordingAsync().WaitAsync(TimeSpan.FromSeconds(10), Ct);
        hang.LetGo.Set();
        await late;
        Assert.Equal(VoiceOff.None, core.State.VoiceOff);
    }

    [Fact]
    public async Task A_microphone_that_would_not_open_is_no_longer_stalled_once_teams_lets_go()
    {
        core.OpenMicrophone = _ => throw new InvalidOperationException("in use");
        held = ["usb"];
        await StartInCallAsync();
        var source = core.MeetingMic!.Source!;
        Run(4);
        Assert.True(source.Stalled);
        held = [];
        Run(1);
        Assert.False(source.Stalled);
        await core.StopRecordingAsync();
    }

    [Fact]
    public async Task The_microphone_the_user_turned_on_goes_to_the_default_when_it_is_unplugged()
    {
        var standard = "usb";
        core.DefaultMeetingMicrophone = () => standard;
        await StartInCallAsync();
        core.SetMicMuted(false);
        Run(1);
        Assert.Equal(["usb"], opened);

        (standard, device!.Stalled) = ("built-in", true);
        Run(1);

        Assert.Equal(["usb", "built-in"], opened);
        await core.StopRecordingAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Muted_expires_when_reading_the_button_or_the_devices_throws(bool devices)
    {
        var failing = false;
        var read = core.ReadMuteButton;
        core.ReadMuteButton = windows => failing && !devices && windows.Count > 0 ? throw new UnauthorizedAccessException() : read(windows);
        core.AppMicrophones = _ => failing && devices ? throw new InvalidOperationException() : held;
        held = ["usb"];
        button = Muted;
        await StartInCallAsync();
        Run(4);
        Assert.Equal(VoiceOff.MutedInMeeting, core.State.VoiceOff);

        failing = true;
        if (devices) button = null;
        for (var i = 0; i < 44; i++)
        {
            try { Tick(); }
            catch (InvalidOperationException) { } // the timer's guard logs it
        }

        Assert.Equal(VoiceOff.None, core.State.VoiceOff);
        await core.StopRecordingAsync();
    }

    [Fact]
    public async Task While_only_the_hold_time_is_missing_a_click_is_an_ordinary_mute()
    {
        held = ["usb"];
        button = Live;
        await StartInCallAsync();
        Assert.Equal(VoiceOff.None, core.State.VoiceOff);
        Run(1);
        Assert.Equal(VoiceOff.None, core.State.VoiceOff);
        Assert.Empty(opened);

        core.SetMicMuted(true);
        core.SetMicMuted(false);
        Run(4);
        button = Muted;
        Run(0.5);

        Assert.Equal(VoiceOff.MutedInMeeting, core.State.VoiceOff);
        await core.StopRecordingAsync();
    }

    [Fact]
    public async Task The_end_of_a_recording_lets_go_of_the_call_windows_buttons()
    {
        var asked = new List<int>();
        core.ReadMuteButton = windows =>
        {
            asked.Add(windows.Count);
            return null;
        };
        await StartInCallAsync();
        Run(1);
        await core.StopRecordingAsync();
        Assert.Equal(0, asked[^1]);
    }

    [Fact]
    public async Task Muted_in_the_meeting_the_track_is_silent_and_the_voice_is_back_within_half_a_second()
    {
        held = ["usb"];
        button = Muted;
        await StartInCallAsync();
        Run(4);
        Assert.Equal(VoiceOff.MutedInMeeting, core.State.VoiceOff);
        Assert.False(core.State.MicMuted);
        Assert.Equal(0, Said());

        button = Live;
        Run(0.5);
        Assert.Equal(VoiceOff.None, core.State.VoiceOff);
        Assert.Equal(0.5f, Said(), 2);
        await core.StopRecordingAsync();
    }

    [Fact]
    public async Task A_recording_started_by_hand_opens_its_microphone_at_once_and_follows_only_the_mute()
    {
        button = Muted;
        await core.StartRecordingAsync(new StartRecording(null, null, null, CaptureSystem: false));
        await core.CheckMeetingStartAsync(new HashSet<string>(), [Call], new HashSet<nint> { 1 }, true);
        Tick();
        Assert.Equal(VoiceOff.MutedInMeeting, core.State.VoiceOff);
        Assert.Empty(opened);
        button = null;
        Run(9);
        Assert.Equal(VoiceOff.MutedInMeeting, core.State.VoiceOff);
        Run(2);
        Assert.Equal(VoiceOff.None, core.State.VoiceOff); // unknown: recorded
        await core.StopRecordingAsync();
    }

    [Fact]
    public async Task The_users_button_records_the_voice_against_the_meetings_mute()
    {
        held = ["usb"];
        button = Muted;
        await StartInCallAsync();
        Run(4);

        core.SetMicMuted(false);
        Run(1);
        Assert.Equal(VoiceOff.None, core.State.VoiceOff);
        Assert.Equal(0.5f, Said(), 2);

        core.SetMicMuted(true);
        Assert.True(core.State.MicMuted);
        Assert.Equal(0, Said());

        core.SetMicMuted(false); // the meeting still says muted: on again
        Assert.Equal(VoiceOff.None, core.State.VoiceOff);
        Assert.Equal(0.5f, Said(), 2);
        await core.StopRecordingAsync();
    }

    [Fact]
    public async Task The_users_button_opens_the_microphone_of_a_meeting_that_has_none()
    {
        await StartInCallAsync();
        Run(1);
        core.SetMicMuted(false);
        Run(1);
        Assert.Equal(["default"], opened);
        Assert.Equal(VoiceOff.None, core.State.VoiceOff);
        Run(10);
        Assert.False(device!.Stopped);

        core.SetMicMuted(true);
        Run(1);
        Assert.True(device.Stopped);
        await core.StopRecordingAsync();
    }

    [Fact]
    public async Task Muting_on_start_holds_and_turning_it_on_again_leaves_the_meetings_mute_in_charge()
    {
        var settings = core.Settings.Clone();
        settings.Audio.MicMuteOnStart = true;
        core.SaveSettings(settings);
        held = ["usb"];
        button = Live;
        await StartInCallAsync();
        Run(4);
        Assert.True(core.State.MicMuted);
        Assert.Equal(0, Said());

        core.SetMicMuted(false);
        Assert.Equal(0.5f, Said(), 2);
        button = Muted;
        Run(0.5);
        Assert.Equal(VoiceOff.MutedInMeeting, core.State.VoiceOff);
        await core.StopRecordingAsync();
    }

    [Fact]
    public async Task A_microphone_closed_through_a_pause_is_saved_aligned()
    {
        await StartInCallAsync();
        var dir = core.State.RecordingDirectory!;
        Run(2);
        await core.SetPausedAsync(true);
        Run(2);
        await core.SetPausedAsync(false);
        Run(2);
        await core.StopRecordingAsync();
        Assert.Equal(4, WavJoiner.Frames(Path.Combine(dir, RecordingCapture.MicFile)) / (double)AudioFile.SpeechRate, 0);
    }
}
