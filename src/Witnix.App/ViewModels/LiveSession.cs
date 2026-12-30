using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Witnix.App.Localization;
using Witnix.Contracts;

namespace Witnix.App.ViewModels;

/// The recording in progress as the UI shows it: time, levels, a scrolling waveform and, once
/// live transcription is turned on, the text as it arrives (without speakers: they come after
/// Stop). Live transcription is off when a recording starts and turned on by its button, since
/// it keeps the Worker's models in memory for the whole meeting; it can be turned off again.
public sealed partial class LiveSession(string directory, Func<bool, Task>? setTranscribing = null) : ObservableObject
{
    public string Directory { get; } = directory;

    /// A draft of a stopped recording the Host still holds, met again after the meeting: there
    /// is no time or sound of it to show.
    public bool Restored { get; init; }

    /// Where the last line of the recording's transcript started when these lines began (-1: it
    /// had none): a continued meeting has that text there, and it is not what replaces these.
    public double TextBefore { get; init; } = -1;

    /// The lines are the light engine's: a final text is to take their place.
    [ObservableProperty] public partial bool Draft { get; set; }

    /// The text was redone from the start in another language.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WaitingForText), nameof(ShowText), nameof(RestartedText))]
    public partial bool Restarted { get; private set; }
    public string RestartedText => Restarted ? Tr.Get("live.restarted") : "";

    /// What the option in use does, over the button that turns it on.
    [ObservableProperty] public partial string Hint { get; set; } = "";

    /// The draft's model is being downloaded.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WaitingForText), nameof(Listening))]
    public partial bool Downloading { get; private set; }

    [ObservableProperty] public partial double DownloadPercent { get; private set; }
    [ObservableProperty] public partial string DownloadText { get; private set; } = "";

    /// Why live transcription turned itself off, as the Host got it.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Problem), nameof(Paused), nameof(HasProblem))]
    public partial string? ProblemDetail { get; private set; }

    bool downloadFailed;
    public string? Problem => ProblemDetail is null ? null : Tr.Get(downloadFailed ? "live.download_failed" : "live.error");
    public bool HasProblem => ProblemDetail is not null;
    public ObservableCollection<LiveLine> Lines { get; } = [];
    public LevelHistory Levels { get; } = new(600);

    /// Live transcription is on for this recording (the Host's state).
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WaitingForText), nameof(ShowText), nameof(Paused), nameof(Listening))]
    public partial bool Transcribing { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WaitingForText), nameof(Paused), nameof(CanToggleTranscribing), nameof(CanDiscard), nameof(Listening))]
    [NotifyCanExecuteChangedFor(nameof(ToggleTranscribingCommand))]
    public partial bool IsRecording { get; set; } = true;

    /// Stop was pressed and the recording is being closed.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDiscard))]
    public partial bool Stopping { get; set; }

    /// The header's "Discard": only while the meeting is being recorded.
    public bool CanDiscard => IsRecording && !Stopping;

    /// The Host is being asked to turn live transcription on or off.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggleTranscribing))]
    [NotifyCanExecuteChangedFor(nameof(ToggleTranscribingCommand))]
    public partial bool Toggling { get; set; }

    [ObservableProperty] public partial string Elapsed { get; set; } = "00:00";
    [ObservableProperty] public partial double MicLevel { get; set; }
    [ObservableProperty] public partial double SystemLevel { get; set; }

    public bool HasLines => Lines.Count > 0;

    /// The text view: live transcription is on, or was on and left lines behind.
    public bool ShowText => Transcribing || HasLines || Restarted;
    public bool WaitingForText => Transcribing && Lines.Count == 0 && !Downloading && !Restarted;
    public bool Listening => Transcribing && IsRecording && !Downloading;

    /// Turned off in the middle of the meeting: the lines stay, nothing new comes.
    public bool Paused => !Transcribing && HasLines && IsRecording && !HasProblem;

    public bool CanToggleTranscribing => IsRecording && !Toggling && setTranscribing is not null;

    /// The button: "Transcribe now" / "Stop live transcription" / "Resume transcription".
    [RelayCommand(CanExecute = nameof(CanToggleTranscribing))]
    async Task ToggleTranscribingAsync()
    {
        if (setTranscribing is null) return;
        Toggling = true;
        try
        {
            await setTranscribing(!Transcribing);
        }
        finally
        {
            Toggling = false;
        }
    }

    /// The Host's state of the recording in progress.
    public void Show(HostState state)
    {
        Transcribing = state.LiveTranscribing;
        Draft = state.LiveDraft;
        Downloading = state.LiveDownload is { Total: > 0 };
        if (state.LiveDownload is { Total: > 0 } download)
        {
            DownloadPercent = 100.0 * download.Done / download.Total;
            DownloadText = Tr.Format("live.downloading", SetupViewModel.FormatSize(download.Total));
        }
        if (state.LiveProblem != ProblemDetail)
        {
            // said by the Host: the download's progress is gone by the time its problem comes
            downloadFailed = state.LiveDownloadFailed;
            ProblemDetail = state.LiveProblem;
        }
        OnPropertyChanged(nameof(Problem)); // the app's language may be another
        OnPropertyChanged(nameof(RestartedText));
    }

    /// Segments from index From onwards; ones already shown are skipped.
    public void Add(LiveUpdate update)
    {
        Draft |= update.Draft;
        if (update.StartsOver)
        {
            Lines.Clear();
            Restarted = true;
        }
        for (var i = 0; i < update.Segments.Count; i++)
        {
            var index = update.From + i;
            if (index < Lines.Count) continue;
            var s = update.Segments[i];
            Lines.Add(new LiveLine(SegmentViewModel.Format(s.Start), s.Text.Trim()));
        }
        OnPropertyChanged(nameof(HasLines));
        OnPropertyChanged(nameof(ShowText));
        OnPropertyChanged(nameof(WaitingForText));
        OnPropertyChanged(nameof(Paused));
    }
}

public sealed record LiveLine(string Time, string Text);

/// The last levels (0–1), newest last, for the waveform. Fixed size: old values drop off.
public sealed class LevelHistory(int capacity)
{
    readonly float[] values = new float[capacity];
    int next, count;

    public int Capacity => capacity;
    public int Count => count;

    public event Action? Changed;

    public void Add(float level)
    {
        values[next] = level;
        next = (next + 1) % capacity;
        count = Math.Min(count + 1, capacity);
        Changed?.Invoke();
    }

    /// The i-th value, 0 being the oldest kept.
    public float this[int i] => values[(next - count + i + capacity) % capacity];
}
