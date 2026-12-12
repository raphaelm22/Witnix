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

/// What the list knows of a recording, as last read from its folder. Immutable, so that it can
/// be read on one thread and shown on another. A null Metadata: it was never read.
public sealed record RecordingData(RecordingMetadata? Metadata, DateTime StartedAt, bool HasTranscript, IReadOnlyList<string> Participants)
{
    /// A file was held by another program: what was had before stays, and it is read again.
    public bool Unread { get; init; }

    public bool SameAs(RecordingData other) => HasTranscript == other.HasTranscript && Participants.SequenceEqual(other.Participants)
        && Metadata?.Node.ToJsonString() == other.Metadata?.Node.ToJsonString();

    /// Null when the folder is not a recording (no metadata). `retry` waits for a held file:
    /// not on the UI thread.
    public static RecordingData? Read(string directory, RecordingData? had, bool retry)
    {
        var rec = new RecordingFolder(directory);
        var metadata = had?.Metadata;
        var participants = had?.Participants ?? [];
        var unread = false;
        try
        {
            metadata = rec.LoadMetadata(retry);
            if (metadata is null) return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            unread = true; // held, not deleted
        }
        try
        {
            participants = rec.LoadSpeakerNames(retry).Values.Select(n => n.Trim()).Where(n => n.Length > 0).Distinct().ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            unread = true;
        }
        // never read: the folder's name says when it was made
        var named = metadata is null && DateTime.TryParseExact(rec.Id, "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date : (DateTime?)null;
        return new RecordingData(metadata, metadata?.StartedAt ?? named ?? Directory.GetCreationTime(directory),
            metadata is { IsOpen: false } && File.Exists(rec.PathOf(RecordingFolder.TranscriptFile)), participants) { Unread = unread };
    }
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

    /// The names given to its speakers.
    [ObservableProperty] public partial IReadOnlyList<string> Participants { get; set; } = [];

    /// As last read; Show puts it on screen.
    internal RecordingData? Data { get; set; }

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

    /// Reads the folder again, on the UI thread: one try. False when it is no longer a recording.
    public bool Refresh()
    {
        if (RecordingData.Read(Directory, Data, retry: false) is not { } data) return false;
        Data = data;
        Show();
        return true;
    }

    /// Puts what was last read on screen, without reading the disk.
    internal void Show()
    {
        if (Data is not { } data) return;
        var meta = data.Metadata;
        StartedAt = data.StartedAt;
        Participants = data.Participants;
        var time = StartedAt.ToString("t", Tr.Culture);
        var name = meta?.Name ?? MeetingName;
        Title = name ?? Tr.Format("recording.list_title", time);
        FullTitle = name ?? DefaultTitle(StartedAt);
        IsWorking = false;
        HasTranscript = data.HasTranscript;
        if (meta is null) return; // never read: there is nothing else to say yet
        DurationSeconds = meta.Duration ?? 0;
        StoppedAt = meta.IsOpen ? null : meta.StoppedAt;
        Parts = meta.Parts.Count;
        IsRecording = meta.IsOpen;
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
