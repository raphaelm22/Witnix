using System.Globalization;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using Witnix.App.Localization;
using Witnix.Core.Recordings;

namespace Witnix.App.ViewModels;

/// A row of the recordings list: a date heading or a recording.
public abstract class ListEntry : ObservableObject
{
    /// Headings cannot be selected.
    public abstract bool IsSelectable { get; }

    /// How deep in the folder tree the row is.
    public int Depth
    {
        get;
        set
        {
            if (SetProperty(ref field, value)) OnPropertyChanged(nameof(Indent));
        }
    }

    public Thickness Indent => new(Depth * 14, 0, 0, 0);

    /// What a screen reader says of the row.
    public abstract override string ToString();
}

/// A row that folds what is under it away: it takes the focus, not the selection.
public abstract partial class HeadingEntry : ListEntry
{
    [ObservableProperty] public partial bool IsCollapsed { get; set; }
    public override bool IsSelectable => false;
}

/// A folder of the tree. The count includes its subfolders.
public sealed partial class FolderRow(FolderPath path) : HeadingEntry
{
    public FolderPath Path { get; } = path;
    public string Name => Path.Name;
    public string Tip => Path.Display;
    [ObservableProperty] public partial int Count { get; set; }
    [ObservableProperty] public partial string CountTip { get; set; } = "";
    /// A drag is over it and would drop there.
    [ObservableProperty] public partial bool IsDropTarget { get; set; }

    /// Its name being typed over, in the row.
    [ObservableProperty] public partial bool IsEditing { get; set; }
    [ObservableProperty] public partial string Draft { get; set; } = "";
    [ObservableProperty] public partial string? EditError { get; set; }
    public bool CanHaveSubfolder => Path.Segments.Count < FolderPath.MaxDepth;
    public override string ToString() => Name;
}

/// A line of the tree that only says something: an empty folder.
public sealed partial class NoteRow : ListEntry
{
    [ObservableProperty] public partial string Text { get; set; } = "";
    public override bool IsSelectable => false;
    public override string ToString() => Text;
}

/// How much of the date a row says, its heading saying the rest.
public enum RowWhen
{
    /// The heading names the day: the time.
    Time,
    /// "Last week": the weekday and the time.
    Weekday,
    /// A month: the day.
    Date,
    /// No heading says the day (the folders view): the time today, the day otherwise.
    Folder,
}

/// "Today", "Yesterday", "Monday", "Last week", "September 2026".
/// `key` names the group whatever the language: it is how a collapsed one is remembered.
public sealed partial class RecordingGroup(string key) : HeadingEntry
{
    public string Key { get; } = key;
    [ObservableProperty] public partial string Title { get; set; } = "";

    /// The recordings under it, shown or not.
    [ObservableProperty] public partial int Count { get; set; }

    public override string ToString() => Title;

    /// The heading a recording falls under, relative to today. Weeks start on the culture's
    /// first day of the week.
    public static (string Key, string Title, RowWhen When) For(DateTime started, DateTime today, CultureInfo culture)
    {
        var day = started.Date;
        today = today.Date;
        if (day >= today) return ("today", Tr.Get("group.today"), RowWhen.Time);
        if (day == today.AddDays(-1)) return ("yesterday", Tr.Get("group.yesterday"), RowWhen.Time);
        var weekStart = today.AddDays(-(((int)today.DayOfWeek - (int)culture.DateTimeFormat.FirstDayOfWeek + 7) % 7));
        if (day >= weekStart) return (day.ToString("yyyyMMdd", CultureInfo.InvariantCulture), Capitalize(culture.DateTimeFormat.GetDayName(day.DayOfWeek), culture), RowWhen.Time);
        if (day >= weekStart.AddDays(-7)) return ("last_week", Tr.Get("group.last_week"), RowWhen.Weekday);
        return (day.ToString("yyyyMM", CultureInfo.InvariantCulture), Capitalize(day.ToString(Tr.Get("group.month_format"), culture), culture), RowWhen.Date);
    }

    public static string TitleFor(DateTime started, DateTime today, CultureInfo culture) => For(started, today, culture).Title;

    static string Capitalize(string s, CultureInfo culture) => s.Length == 0 ? s : char.ToUpper(s[0], culture) + s[1..];
}

/// A named person of a recording, with the number of their color on its page.
public sealed record Voice(string Name, int Color)
{
    /// By label, one row a name.
    public static IReadOnlyList<Voice> From(IReadOnlyDictionary<string, string> names) =>
        names.OrderBy(n => n.Key, StringComparer.Ordinal)
            .Select(n => new Voice(n.Value.Trim(), ColorIndex(n.Key)))
            .Where(v => v.Name.Length > 0).DistinctBy(v => v.Name).ToList();

    /// A speaker's color, from the label alone: the list reads no transcript, and the
    /// recording's page must give the same one. -1: the unknown speaker's.
    public static int ColorIndex(string label) => label switch
    {
        "Unknown" => -1,
        "Remote" => 0,
        "You" => 1,
        _ when label.StartsWith("SPEAKER_", StringComparison.Ordinal) && int.TryParse(label.AsSpan(8), out var number) && number >= 0 => number,
        // any other: the same on every run, which string.GetHashCode is not
        _ => label.Sum(c => c),
    };
}

/// What the list knows of a recording, as last read from its folder. Immutable, so that it can
/// be read on one thread and shown on another. A null Metadata: it was never read.
public sealed record RecordingData(RecordingMetadata? Metadata, DateTime StartedAt, bool HasTranscript, IReadOnlyList<string> Participants)
{
    /// A file was held by another program: what was had before stays, and it is read again.
    public bool Unread { get; init; }

    /// The participants with their colors.
    public IReadOnlyList<Voice> Voices { get; init; } = [];

    public bool SameAs(RecordingData other) => HasTranscript == other.HasTranscript && Voices.SequenceEqual(other.Voices)
        && Metadata?.Node.ToJsonString() == other.Metadata?.Node.ToJsonString();

    /// Null when the folder is not a recording (no metadata). `retry` waits for a held file:
    /// not on the UI thread.
    public static RecordingData? Read(string directory, RecordingData? had, bool retry)
    {
        var rec = new RecordingFolder(directory);
        var metadata = had?.Metadata;
        var voices = had?.Voices ?? [];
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
            voices = Voice.From(rec.LoadSpeakerNames(retry));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            unread = true;
        }
        // never read: the folder's name says when it was made
        var named = metadata is null && DateTime.TryParseExact(rec.Id, "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date : (DateTime?)null;
        return new RecordingData(metadata, metadata?.StartedAt ?? named ?? Directory.GetCreationTime(directory),
            metadata is { IsOpen: false } && File.Exists(rec.PathOf(RecordingFolder.TranscriptFile)), voices.Select(v => v.Name).ToList()) { Voices = voices, Unread = unread };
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

    /// The row's second line: "10:30 · 42 min", as much of the date as its heading leaves out.
    [ObservableProperty] public partial string Meta { get; set; } = "";

    /// The folder as the header says it; empty while the metadata was never read.
    [ObservableProperty] public partial string FolderText { get; set; } = "";

    [ObservableProperty] public partial string TagsText { get; set; } = "";

    /// Everything the row may cut: its tooltip.
    [ObservableProperty] public partial string Tip { get; set; } = "";

    /// The participants as drawn in the row.
    [ObservableProperty] public partial IReadOnlyList<Voice> Voices { get; set; } = [];

    [ObservableProperty] public partial bool IsRecording { get; set; }

    /// Left open in its file while the Host is recording something else, or nothing: the
    /// recording was interrupted. Set by the main view, which knows the Host's state.
    internal bool Interrupted { get; set; }

    /// Its check box, while several are being selected.
    [ObservableProperty] public partial bool IsChecked { get; set; }

    /// Queued or being transcribed now.
    [ObservableProperty] public partial bool IsWorking { get; set; }

    /// Being transcribed now: not only in the queue.
    [ObservableProperty] public partial bool IsRunning { get; set; }

    /// Stopped, with a transcript.
    [ObservableProperty] public partial bool HasTranscript { get; set; }

    [ObservableProperty] public partial IReadOnlyList<string> Tags { get; set; } = [];
    [ObservableProperty] public partial DateTime StartedAt { get; set; }
    [ObservableProperty] public partial double DurationSeconds { get; set; }

    /// The names given to its speakers.
    [ObservableProperty] public partial IReadOnlyList<string> Participants { get; set; } = [];

    /// As last read; Show puts it on screen.
    internal RecordingData? Data { get; set; }

    /// When its last part stopped: Start soon after offers to continue it.
    public DateTime? StoppedAt { get; private set; }

    /// The virtual folder it is in, as last read; null when none (or never read).
    public FolderPath? Folder => Data?.Metadata?.Folder;

    /// More than one: the meeting was paused and continued.
    public int Parts { get; private set; } = 1;

    /// The meeting's name read so far, while this is the recording in progress: shown in place
    /// of the date until the Host names the recording at Stop (a name of its own still wins).
    public string? MeetingName { get; set; }

    public bool HasStatus => Status.Length > 0;

    /// Stopped and left without text: the one status that asks something of the user.
    public bool NeedsText => HasStatus && !IsRecording && !IsWorking;

    RowWhen when;

    /// Set by the list, with the heading the row goes under.
    internal void SetWhen(RowWhen value)
    {
        when = value;
        Describe();
    }

    partial void OnIsRecordingChanged(bool value) => OnPropertyChanged(nameof(NeedsText));
    partial void OnIsWorkingChanged(bool value) => OnPropertyChanged(nameof(NeedsText));

    partial void OnStatusChanged(string value)
    {
        OnPropertyChanged(nameof(HasStatus));
        OnPropertyChanged(nameof(NeedsText));
    }

    /// Queued or processing: set by the main view from the Host's state.
    internal void SetWorking(string status, bool running)
    {
        Status = status;
        IsWorking = true;
        IsRunning = running;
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
        Voices = data.Voices;
        var time = StartedAt.ToString("t", Tr.Culture);
        var name = meta?.Name ?? MeetingName;
        Title = name ?? Tr.Format("recording.list_title", time);
        FullTitle = name ?? DefaultTitle(StartedAt);
        IsWorking = IsRunning = false;
        HasTranscript = data.HasTranscript;
        if (meta is null) // never read: there is nothing else to say yet
        {
            Describe();
            return;
        }
        FolderText = meta.Folder?.Display ?? Tr.Get("folder.none");
        DurationSeconds = meta.Duration ?? 0;
        StoppedAt = meta.IsOpen ? null : meta.StoppedAt;
        Parts = meta.Parts.Count;
        IsRecording = meta.IsOpen && !Interrupted;
        if (!Tags.SequenceEqual(meta.Tags)) Tags = meta.Tags;
        // an unnamed recording has the time in its title already
        var parts = new List<string>();
        if (name is not null) parts.Add(time);
        if (!meta.IsOpen) parts.Add(FormatDuration(DurationSeconds));
        if (Parts > 1) parts.Add(Tr.Plural("recording.parts", Parts));
        Subtitle = string.Join(" · ", parts);
        Status = meta.IsOpen ? Tr.Get(Interrupted ? "status.interrupted" : "status.recording")
            : HasTranscript ? ""
            : Tr.Get("status.no_transcript");
        Describe();
    }

    void Describe()
    {
        if (Data is not { } data) return;
        var meta = data.Metadata;
        var named = meta?.Name is not null || MeetingName is not null;
        // an unnamed recording has the time in its title already
        var time = named ? StartedAt.ToString("t", Tr.Culture) : "";
        var day = when switch
        {
            RowWhen.Time => time,
            RowWhen.Folder when StartedAt.Date == DateTime.Today => time,
            RowWhen.Weekday => $"{Tr.Culture.DateTimeFormat.GetAbbreviatedDayName(StartedAt.DayOfWeek).TrimEnd('.')} {time}".TrimEnd(),
            _ => StartedAt.ToString(Tr.Get("row.date_format"), Tr.Culture),
        };
        var length = meta is null || meta.IsOpen ? "" : FormatDuration(DurationSeconds);
        Meta = Join(" · ", day, length);
        TagsText = Join(" ", Tags.Select(t => "#" + t).ToArray());
        Tip = Join("\n", FullTitle, Join(" · ", named ? StartedAt.ToString("g", Tr.Culture) : "", length, Parts > 1 ? Tr.Plural("recording.parts", Parts) : ""),
            string.Join(", ", Participants), TagsText);
    }

    public override string ToString() => Join(", ", [Title, Meta, Status, .. Participants, TagsText]);

    static string Join(string separator, params string[] texts) => string.Join(separator, texts.Where(t => t.Length > 0));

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
