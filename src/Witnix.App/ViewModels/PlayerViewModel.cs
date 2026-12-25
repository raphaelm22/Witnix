using System.Collections.Concurrent;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Witnix.Audio;

namespace Witnix.App.ViewModels;

/// The audio, at the bottom of the recording: play and pause, 15 s back and forward, the speed, and the
/// whole recording's waveform to click anywhere in. Shares the app's one audio output.
public sealed partial class PlayerViewModel : ObservableObject
{
    public const int Bins = 600;

    // the speed stays as chosen from one recording to the next
    static double lastSpeed = 1;

    // waveforms already read, by file and its last write: going back to a recording is instant
    static readonly ConcurrentDictionary<string, (DateTime Written, float[] Peaks, double Duration)> PeaksCache = new(StringComparer.OrdinalIgnoreCase);

    readonly RecordingViewModel owner;
    readonly IAudioPlayer? player;
    readonly string? path;

    /// The file played and when it was written: a continued recording's audio is replaced by
    /// the longer one, and then a new player takes over.
    public string? AudioPath => path;
    public DateTime AudioWritten { get; }

    public PlayerViewModel(RecordingViewModel owner, IAudioPlayer? player, string? path, double duration)
    {
        this.owner = owner;
        this.player = player;
        this.path = path;
        AudioWritten = path is null ? default : File.GetLastWriteTimeUtc(path);
        Duration = duration;
        SpeedOptions = [.. new[] { 1, 1.25, 1.5, 2 }.Select(v => new SpeedOption(v, s => Speed = s))];
        Speed = lastSpeed;
        if (player is not null) player.Ended += OnEnded;
    }

    /// The recording has audio to play (it is stopped and its file is there).
    public bool HasAudio => path is not null;

    [ObservableProperty] public partial float[]? Peaks { get; set; }

    /// Where each part after the first starts, 0–1 along the waveform: the meeting was paused.
    [ObservableProperty] public partial double[]? PartMarks { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Progress), nameof(DurationText))]
    public partial double Duration { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Progress), nameof(PositionText))]
    public partial double Position { get; set; }

    [ObservableProperty] public partial bool IsPlaying { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpeedText))]
    public partial double Speed { get; set; }

    public string SpeedText => SpeedOption.Name(Speed);

    /// 1×, 1.25×, 1.5×, 2×: the one in use is checked.
    public IReadOnlyList<SpeedOption> SpeedOptions { get; }

    public double Progress => Duration > 0 ? Math.Clamp(Position / Duration, 0, 1) : 0;
    public string PositionText => SegmentViewModel.Format(Position);
    public string DurationText => SegmentViewModel.Format(Duration);

    partial void OnSpeedChanged(double value)
    {
        lastSpeed = value;
        foreach (var o in SpeedOptions) o.IsActive = o.Value == value;
        if (player is not null && IsPlaying) player.Speed = value;
    }

    /// Reads the waveform in the background (an hour of audio takes a fraction of a second).
    public async Task LoadAsync()
    {
        if (path is null) return;
        var written = File.GetLastWriteTimeUtc(path);
        if (!PeaksCache.TryGetValue(path, out var cached) || cached.Written != written)
        {
            try
            {
                var (peaks, duration) = await Task.Run(() => AudioFile.Peaks(path, Bins));
                cached = (written, Normalize(peaks), duration);
                PeaksCache[path] = cached;
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                return; // no waveform; playing may still work, or say why
            }
        }
        Peaks = cached.Peaks;
        if (cached.Duration > 0) Duration = cached.Duration;
    }

    // speech rarely reaches full scale: the loudest stretch becomes the full bar height
    static float[] Normalize(float[] peaks)
    {
        var max = peaks.Length == 0 ? 0 : peaks.Max();
        return max <= 0 ? peaks : peaks.Select(p => p / max).ToArray();
    }

    [RelayCommand]
    void PlayPause()
    {
        if (IsPlaying) Pause();
        else PlayFrom(Position >= Duration - 0.25 ? 0 : Position);
    }

    [RelayCommand]
    void Back() => Jump(-15);

    [RelayCommand]
    void Forward() => Jump(15);

    void Jump(double seconds) => GoTo(Position + seconds);

    /// A click on the waveform: 0 is the start, 1 the end.
    [RelayCommand]
    void Seek(double fraction) => GoTo(Math.Clamp(fraction, 0, 1) * Duration);

    /// Goes there, playing or paused as it was.
    internal void GoTo(double seconds)
    {
        var to = Math.Clamp(seconds, 0, Duration);
        if (IsPlaying) PlayFrom(to);
        else
        {
            SetPosition(to);
            owner.Follow(Position);
        }
    }

    public void PlayFrom(double seconds)
    {
        if (player is null || path is null) return;
        player.Speed = Speed;
        player.Play(path, seconds);
        IsPlaying = true;
        SetPosition(seconds);
        owner.Follow(Position);
    }

    public void Pause()
    {
        if (player is null) return;
        player.Pause();
        IsPlaying = false;
        owner.ShowPlaying(Position, playing: false);
    }

    /// Called about ten times a second by the view while playing.
    public void Tick()
    {
        if (!IsPlaying || player is null) return;
        SetPosition(player.Position);
    }

    void SetPosition(double seconds)
    {
        Position = Math.Clamp(seconds, 0, Math.Max(Duration, seconds));
        owner.ShowPlaying(Position, IsPlaying);
    }

    void OnEnded()
    {
        if (!IsPlaying) return;
        IsPlaying = false;
        Position = Duration;
        owner.ShowPlaying(-1, playing: false);
    }

    /// Takes the output back after a Detach that turned out not to be needed.
    public void Attach()
    {
        if (player is null) return;
        player.Ended -= OnEnded;
        player.Ended += OnEnded;
    }

    /// Another recording takes over the output.
    public void Detach()
    {
        if (player is null) return;
        player.Ended -= OnEnded;
        if (IsPlaying) player.Pause();
        IsPlaying = false;
    }
}

/// A speed in the player's menu.
public sealed partial class SpeedOption(double value, Action<double> choose) : ObservableObject
{
    public double Value { get; } = value;
    public string Label => Name(Value);

    /// "1×", "1,25×".
    internal static string Name(double speed) => speed.ToString("0.##", Localization.Tr.Culture) + "×";

    [ObservableProperty] public partial bool IsActive { get; set; }

    [RelayCommand]
    void Choose() => choose(Value);
}
