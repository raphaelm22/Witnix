using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Witnix.App.Localization;
using Witnix.Core.Recordings;

namespace Witnix.App.ViewModels;

/// A row of the recordings list: a date heading or a recording.
public abstract class ListEntry : ObservableObject
{
    /// Headings cannot be selected.
    public abstract bool IsSelectable { get; }
}

/// "Today", "Yesterday", "Monday", "Last week", "September 2026".
public sealed partial class RecordingGroup(string title) : ListEntry
{
    [ObservableProperty] public partial string Title { get; set; } = title;
    public override bool IsSelectable => false;

    /// The heading a recording falls under, relative to today. Weeks start on the culture's
    /// first day of the week.
    public static string TitleFor(DateTime started, DateTime today, CultureInfo culture)
    {
        var day = started.Date;
        today = today.Date;
        if (day >= today) return Tr.Get("group.today");
        if (day == today.AddDays(-1)) return Tr.Get("group.yesterday");
        var weekStart = today.AddDays(-(((int)today.DayOfWeek - (int)culture.DateTimeFormat.FirstDayOfWeek + 7) % 7));
        if (day >= weekStart) return Capitalize(culture.DateTimeFormat.GetDayName(day.DayOfWeek), culture);
        if (day >= weekStart.AddDays(-7)) return Tr.Get("group.last_week");
        return Capitalize(day.ToString(Tr.Get("group.month_format"), culture), culture);
    }

    static string Capitalize(string s, CultureInfo culture) => s.Length == 0 ? s : char.ToUpper(s[0], culture) + s[1..];
}

/// One recording in the list, read from its metadata.json.
public sealed partial class RecordingItem(string directory) : ListEntry
{
    public string Directory { get; } = directory;
    public override bool IsSelectable => true;

    /// The name, or "Recording at 10:30" (the heading above gives the day).
    [ObservableProperty] public partial string Title { get; set; } = "";
    [ObservableProperty] public partial string Subtitle { get; set; } = "";

    /// The name, or "Recording of 23/10/2026 10:30": where no day heading is in sight.
    public string FullTitle { get; private set; } = "";
    [ObservableProperty] public partial string Status { get; set; } = "";
    [ObservableProperty] public partial bool IsRecording { get; set; }

    /// Queued or being transcribed now.
    [ObservableProperty] public partial bool IsWorking { get; set; }

    /// Stopped, with a transcript.
    [ObservableProperty] public partial bool HasTranscript { get; set; }

    /// The length in the list's right column ("42 min"); empty while recording.
    [ObservableProperty] public partial string Length { get; set; } = "";

    [ObservableProperty] public partial IReadOnlyList<string> Tags { get; set; } = [];
    [ObservableProperty] public partial DateTime StartedAt { get; set; }
    [ObservableProperty] public partial double DurationSeconds { get; set; }

    /// When its last part stopped: Start soon after offers to continue it.
    public DateTime? StoppedAt { get; private set; }

    /// More than one: the meeting was paused and continued.
    public int Parts { get; private set; } = 1;

    /// The meeting's name read so far, while this is the recording in progress: shown in place
    /// of the date until the Host names the recording at Stop (a name of its own still wins).
    public string? MeetingName { get; set; }

    public bool HasStatus => Status.Length > 0;

    /// What the header's badge says: the status, or "Transcribed".
    public string Badge => HasStatus ? Status : Tr.Get("badge.done");

    partial void OnStatusChanged(string value)
    {
        OnPropertyChanged(nameof(HasStatus));
        OnPropertyChanged(nameof(Badge));
    }

    /// Queued or processing: set by the main view from the Host's state.
    internal void SetWorking(string status)
    {
        Status = status;
        IsWorking = true;
    }

    /// Null when the folder is not a recording (no metadata).
    public static RecordingItem? Read(string directory)
    {
        var item = new RecordingItem(directory);
        return item.Refresh() ? item : null;
    }

    public bool Refresh()
    {
        var rec = new RecordingFolder(Directory);
        RecordingMetadata? meta;
        try
        {
            meta = rec.LoadMetadata(retry: false); // on the UI thread: one try
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return StartedAt != default; // held by another program, not deleted: what is shown stays
        }
        if (meta is null) return false;
        StartedAt = meta.StartedAt ?? System.IO.Directory.GetCreationTime(Directory);
        DurationSeconds = meta.Duration ?? 0;
        StoppedAt = meta.IsOpen ? null : meta.StoppedAt;
        Parts = meta.Parts.Count;
        var time = StartedAt.ToString("t", Tr.Culture);
        var name = meta.Name ?? MeetingName;
        Title = name ?? Tr.Format("recording.list_title", time);
        FullTitle = name ?? DefaultTitle(StartedAt);
        IsRecording = meta.IsOpen;
        IsWorking = false;
        HasTranscript = !meta.IsOpen && File.Exists(rec.PathOf(RecordingFolder.TranscriptFile));
        Length = meta.IsOpen ? "" : FormatDuration(DurationSeconds);
        if (!Tags.SequenceEqual(meta.Tags)) Tags = meta.Tags;
        // an unnamed recording has the time in its title already
        var parts = new List<string>();
        if (name is not null) parts.Add(time);
        if (!meta.IsOpen) parts.Add(FormatDuration(DurationSeconds));
        if (Parts > 1) parts.Add(Tr.Plural("recording.parts", Parts));
        Subtitle = string.Join(" · ", parts);
        Status = meta.IsOpen ? Tr.Get("status.recording")
            : HasTranscript ? ""
            : Tr.Get("status.no_transcript");
        OnPropertyChanged(nameof(Badge));
        return true;
    }

    public static string DefaultTitle(DateTime started) => Tr.Format("recording.default_title", started.ToString("g", Tr.Culture));

    /// "42 min", "1 h 05", "45 s".
    public static string FormatDuration(double seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        if (t.TotalHours >= 1) return Tr.Format("duration.hours", (int)t.TotalHours, t.Minutes.ToString("00", CultureInfo.InvariantCulture));
        if (t.TotalMinutes >= 1) return Tr.Format("duration.minutes", (int)Math.Round(t.TotalMinutes));
        return Tr.Format("duration.seconds", (int)t.TotalSeconds);
    }
}
