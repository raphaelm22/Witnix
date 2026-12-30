using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Witnix.Mcp;

/// What the AI can ask about the recordings. Two things are not reads: start_live_transcription
/// turns on the text of the meeting in progress, and add_notes adds to a recording's notes
/// (never changing what is there). The transcripts and the audio are never changed.
[McpServerToolType]
sealed class RecordingTools(RecordingLibrary library)
{
    [McpServerTool(Name = "start_live_transcription", Title = "Transcribe the meeting being recorded, as it goes", ReadOnly = false, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Turns on live transcription of the meeting being recorded right now, so get_transcript('live') can read it as it goes. " +
                 "It is off by default: it uses the user's machine for the whole meeting (CPU, and with some settings the GPU and gigabytes of memory), so call it only after the user asked for it or agreed to it. " +
                 "It changes no recording; the user can turn it off in Witnix. The first lines come about 20 s later, longer when much was already recorded.")]
    public Task<string> StartLiveTranscription(CancellationToken ct = default) => library.StartLiveAsync(ct);

    [McpServerTool(Name = "add_notes", Title = "Add to a meeting's notes", ReadOnly = false, Idempotent = false, Destructive = false, OpenWorld = false)]
    [Description("Adds text to the end of a recording's notes, where the user keeps their own: a summary, minutes, action items or other notes about the meeting. " +
                 "It goes under a heading with the title, your name and the time, after what is there; nothing there is changed or removed, the user's own notes included. " +
                 "Call it when the user asks to save something to the meeting's notes, not on your own. Plain text or Markdown; cite [HH:MM:SS] as in the transcript. " +
                 "'live' adds to the meeting being recorded right now.")]
    public Task<string> AddNotes(
        McpServer server,
        [Description("Recording id from list_recordings or search_recordings; 'latest' (the meeting being recorded, if any, else the newest transcribed); or 'live'")] string recording_id,
        [Description("What to add: the summary, minutes or notes themselves")] string text,
        [Description("A short heading for it, e.g. 'Summary' or 'Action items' (default 'Notes')")] string? title = null,
        CancellationToken ct = default) =>
        library.AddNotesAsync(recording_id, title, server.ClientInfo?.Title ?? server.ClientInfo?.Name ?? "AI", text, ct);

    [McpServerTool(Name = "list_recordings", Title = "List meeting recordings", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Lists the user's recorded meetings, newest first: id, start (local time), length, title, the user's #tags, the folder it is in (if any) and who spoke. A meeting being recorded right now comes first, with id 'live'. Use it to find a meeting by date, title, tag or folder before reading it.")]
    public Task<string> ListRecordings(
        [Description("Only recordings on or after this date, YYYY-MM-DD")] string? since = null,
        [Description("Only recordings on or before this date, YYYY-MM-DD")] string? until = null,
        [Description("Only recordings whose title contains this (ignoring case and accents)")] string? title = null,
        [Description("At most this many (default 30)")] int limit = 30,
        [Description("Only recordings with this tag (the user's own labels, e.g. 'Produto' or '1-on-1')")] string? tag = null,
        [Description("Only recordings in this folder or its subfolders, e.g. 'Clientes/Acme' (ignoring case and accents)")] string? folder = null,
        CancellationToken ct = default) =>
        library.ListAsync(Date(since), Date(until), title, Math.Clamp(limit, 1, 500), tag, folder, ct);

    [McpServerTool(Name = "get_transcript", Title = "Read a meeting transcript", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("The transcript of one recording, one line per utterance: [HH:MM:SS] speaker: text, plus the user's notes. Cite the timestamp when quoting. For long meetings, from_minute/to_minute read only a stretch. " +
                 "'live' reads the meeting being recorded right now: what was said so far, a few seconds behind, without speaker names; call it again for newer lines. " +
                 "When that meeting has no live transcription, it says so: ask the user before calling start_live_transcription. " +
                 "A text marked as a draft has more mistakes than the final one, which replaces it after the recording stops (or was never made): say so when you quote it.")]
    public Task<string> GetTranscript(
        [Description("Recording id from list_recordings or search_recordings; 'latest' (the meeting being recorded, if any, else the newest transcribed); or 'live'")] string recording_id,
        [Description("Start of the stretch, in minutes from the beginning")] double? from_minute = null,
        [Description("End of the stretch, in minutes from the beginning")] double? to_minute = null,
        CancellationToken ct = default) =>
        library.TranscriptAsync(recording_id, from_minute, to_minute, ct);

    [McpServerTool(Name = "search_recordings", Title = "Search meetings", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Searches what was said across all meetings. By meaning (default) finds passages about a topic even in other words; exact finds the literal text (ignoring case and accents). Returns the matching passages with recording id, time and speaker.")]
    public Task<string> SearchRecordings(
        [Description("What to look for: a topic, a question or words that were said")] string query,
        [Description("'meaning' (default) or 'exact'")] string mode = "meaning",
        [Description("Only meetings on or after this date, YYYY-MM-DD")] string? since = null,
        [Description("At most this many passages (default 20)")] int limit = 20,
        CancellationToken ct = default) =>
        library.SearchAsync(query, !mode.Equals("exact", StringComparison.OrdinalIgnoreCase), Date(since), Math.Clamp(limit, 1, 200), ct);

    [McpServerTool(Name = "get_recording", Title = "Meeting details", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Details of one recording: title, start, length, language, who spoke and for how long, the user's notes, the folder it is in (if any) and its directory on disk.")]
    public string GetRecording([Description("Recording id, or 'latest'")] string recording_id) =>
        library.Details(library.Find(recording_id));

    static DateTime? Date(string? s) =>
        string.IsNullOrWhiteSpace(s) ? null
        : DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var d) ? d
        : throw new McpException($"'{s}' is not a date; use YYYY-MM-DD");
}

/// Ready-made requests; clients show them as commands (in Claude Code: /mcp__witnix__meeting_minutes).
[McpServerPromptType]
sealed class MeetingPrompts(RecordingLibrary library)
{
    [McpServerPrompt(Name = "meeting_minutes", Title = "Meeting minutes")]
    [Description("Minutes of a recorded meeting: summary, decisions, action items with owners and open questions.")]
    public string Minutes([Description("Recording id, or 'latest'")] string recording_id = RecordingLibrary.Latest) =>
        $"""
        Write the minutes of this meeting, in the language I write to you in. Sections: a short summary; decisions; action items as a table (what, owner, due date if one was said); open questions. Cite the [HH:MM:SS] where each decision and action item was said. Do not invent owners or dates that were not said.

        {library.Transcript(library.Find(recording_id))}
        """;

    [McpServerPrompt(Name = "action_items", Title = "Action items")]
    [Description("The action items of a recorded meeting, ready to become tasks or issues.")]
    public string ActionItems([Description("Recording id, or 'latest'")] string recording_id = RecordingLibrary.Latest) =>
        $"""
        List every action item agreed in this meeting, in the language I write to you in. For each: a short title that works as a task or issue title, a description with the context, the owner (only if said), the due date (only if said) and the [HH:MM:SS] where it was agreed. Then, if you have a tool to create tasks, issues or work items, offer to create them; do not create anything before I confirm.

        {library.Transcript(library.Find(recording_id))}
        """;
}
