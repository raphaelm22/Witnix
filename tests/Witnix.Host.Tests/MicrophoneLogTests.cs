using Witnix.Audio;

namespace Witnix.Host.Tests;

/// What the log tells of the microphones in a Teams call, enough to say who lost one first.
[Collection("HostLog")]
public sealed class MicrophoneLogTests : IDisposable
{
    readonly string logs = Directory.CreateTempSubdirectory("tt-miclog-").FullName;

    public void Dispose() => Directory.Delete(logs, recursive: true);

    static Delivered D(double open, double? first, double sinceAudio, double sinceSound, float peak) => new(
        TimeSpan.FromSeconds(open), first is { } f ? TimeSpan.FromSeconds(f) : null, TimeSpan.FromSeconds(sinceAudio), TimeSpan.FromSeconds(sinceSound), peak);

    [Fact]
    public void Each_change_in_what_teams_holds_is_written_once()
    {
        HostLog.Init(logs);
        var now = new DateTime(2026, 12, 28, 11, 0, 0, DateTimeKind.Utc);
        var muted = false;
        var looks = 0;
        var log = new HeldMicrophonesLog(id => { looks++; return id + (muted ? " (muted in Windows)" : ""); }, () => "headset", () => now);
        void Note(double after, params string[]? held) { now += TimeSpan.FromSeconds(after); log.Note(held); }

        Note(0); // none, before anything
        Note(0.5, "desk");
        Note(0.5, "desk");
        Assert.Equal(2, looks); // not asked again so soon
        Note(0.5, null); // could not be read: says nothing
        muted = true;
        Note(2, "desk");
        muted = false;
        Note(0.5);
        Note(0.5, "headset", "desk");

        Assert.Equal([
            "microphones Teams is using: desk; default for calls: headset",
            "microphones Teams is using: desk (muted in Windows); default for calls: headset (muted in Windows)",
            "microphones Teams is using: none; default for calls: headset",
            "microphones Teams is using: desk, headset; default for calls: headset",
        ], Directory.GetFiles(logs).SelectMany(File.ReadAllLines).Select(l => l[13..]));
    }

    [Fact]
    public void A_device_that_cannot_be_read_costs_only_its_name()
    {
        HostLog.Init(logs);
        var log = new HeldMicrophonesLog(_ => throw new InvalidOperationException("gone"), () => "headset", () => DateTime.UtcNow);
        log.Note(["desk"]);
        Assert.Contains("1, and their names could not be read", Assert.Single(Directory.GetFiles(logs).SelectMany(File.ReadAllLines)));
    }

    [Fact]
    public void Sound_silence_and_nothing_are_said_when_they_change()
    {
        var sound = new MicrophoneSound();
        Assert.Null(sound.Look(D(0.5, null, 0.5, 0.5, 0)));
        Assert.Equal("no audio is coming, for 2.3 s", sound.Look(D(2.3, null, 2.3, 2.3, 0)));
        Assert.Null(sound.Look(D(2.8, null, 2.8, 2.8, 0)));
        Assert.Equal("sound is coming (3.1 s after opening, first audio after 3.05 s)", sound.Look(D(3.1, 3.05, 0, 0, 0.1f)));
        Assert.Null(sound.Look(D(30, 3.05, 0, 20, 0.1f))); // a pause between two sentences
        Assert.Equal("only zeros are coming, for 61 s", sound.Look(D(80, 3.05, 0, 61, 0.1f)));

        sound.Opened();
        Assert.Null(sound.Look(D(4, 0.1, 0, 4, 0)));
        Assert.Equal("only zeros are coming, for 5 s", sound.Look(D(5.2, 0.1, 0, 5.2, 0)));
    }

    [Fact]
    public void Closing_sums_up_what_came()
    {
        Assert.Equal("open for 2.0 s, no audio came", MicrophoneSound.Summary(D(2, null, 2, 2, 0)));
        Assert.Equal("open for 2.0 s, first audio after 0.10 s, only zeros", MicrophoneSound.Summary(D(2, 0.1, 0, 2, 0)));
        Assert.Equal("open for 60.0 s, first audio after 0.10 s, loudest -20 dB", MicrophoneSound.Summary(D(60, 0.1, 0, 0, 0.1f)));
    }
}
