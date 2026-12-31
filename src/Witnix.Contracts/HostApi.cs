using Witnix.Core.Ai;
using Witnix.Core.Search;
using Witnix.Core.Settings;

namespace Witnix.Contracts;

/// What the UI asks of the Host (named pipe, current user only). The Host owns the recording
/// session and the job queue and is the only writer of recording folders; the UI can close and
/// reconnect at any time.
[StreamJsonRpc.JsonRpcContract, PolyType.GenerateShape(IncludeMethods = PolyType.MethodShapeFlags.PublicInstance)]
public partial interface IHostApi
{
    /// First call on every connection. Throws when the contract versions differ. A client that
    /// does not say what it is is a tool: an unknown one must never make the app's window open.
    /// The kind is optional so that an older client still reaches the version check.
    Task<HostHello> HelloAsync(int contractVersion, ClientKind client = ClientKind.Tool, CancellationToken ct = default);

    Task<HostState> GetStateAsync(CancellationToken ct = default);

    Task<AudioDevices> ListDevicesAsync(CancellationToken ct = default);

    /// Apps that play audio, for per-app capture (Windows 11).
    Task<IReadOnlyList<AudioAppInfo>> ListAppsAsync(CancellationToken ct = default);

    Task StartRecordingAsync(StartRecording request, CancellationToken ct = default);

    /// Stops, mixes and queues the recording's job. Returns its folder, or null when it was
    /// discarded for being shorter than the minimum length.
    Task<string?> StopRecordingAsync(CancellationToken ct = default);

    /// Stops the recording in progress and deletes it, whatever its length, with nothing queued.
    /// A continued recording loses only the new part: it stays as it was.
    Task DiscardRecordingAsync(CancellationToken ct = default);

    Task SetMicMutedAsync(bool muted, CancellationToken ct = default);

    /// Pauses or resumes the recording. The paused time is cut out: the recording's parts say
    /// where each stretch starts.
    Task SetPausedAsync(bool paused, CancellationToken ct = default);

    Task SetMicGainAsync(float gain, CancellationToken ct = default);

    /// The answer to "did the meeting end?": keep recording, or stop now. Unanswered, the Host
    /// stops at the deadline.
    Task AnswerMeetingEndAsync(bool keepRecording, CancellationToken ct = default);

    /// The user read the error (LastError, JobProblem) and closed it: it does not come back.
    Task DismissErrorAsync(CancellationToken ct = default);

    /// Queues a recording for transcription again (after a failure, or with new settings).
    /// bestQuality: with Whisper, whatever the settings say, kept in the recording until that
    /// text is saved.
    Task EnqueueAsync(string recordingDirectory, bool bestQuality = false, CancellationToken ct = default);

    /// Cancels the running job at once (the Worker is restarted) and moves on to the next.
    Task CancelJobAsync(CancellationToken ct = default);

    /// Search across all recordings: text (ignoring case and accents) or by meaning.
    Task<IReadOnlyList<SearchHit>> SearchAsync(string query, bool semantic, CancellationToken ct = default);

    Task SaveSpeakerNamesAsync(string recordingDirectory, IReadOnlyDictionary<string, string> names, CancellationToken ct = default);

    /// Replaces one segment's text, keeping the first original as original_text.
    Task EditSegmentAsync(string recordingDirectory, int index, string text, CancellationToken ct = default);

    /// As EditSegmentAsync for many segments at once: one save and one RecordingChanged.
    Task EditSegmentsAsync(string recordingDirectory, IReadOnlyList<SegmentEdit> edits, CancellationToken ct = default);

    /// The notes as the user left them. `loaded` is what the app last read from the file (or
    /// saved): a block an agent added that it had not read yet is kept, one it had read and the
    /// user edited or removed stays edited or removed.
    Task SaveNotesAsync(string recordingDirectory, string notes, string? loaded = null, CancellationToken ct = default);

    /// Adds text at the end of a recording's notes, under a heading with the title, the author
    /// (an AI agent, through the MCP server) and the time. What is there is never changed.
    Task AddNotesAsync(string recordingDirectory, string? title, string author, string text, CancellationToken ct = default);

    /// The AI tools installed here that can run a prompt.
    Task<IReadOnlyList<AiToolInfo>> ListAiToolsAsync(CancellationToken ct = default);

    /// Runs the prompt on the recording with the chosen AI tool and adds the result to its
    /// notes. Returns once it is queued: HostState.PromptRuns says how it goes. Also answers the
    /// question about that recording (PromptAsks).
    Task RunPromptAsync(string recordingDirectory, AiPrompt prompt, CancellationToken ct = default);

    /// Stops the recording's prompt, or forgets its error.
    Task CancelPromptAsync(string recordingDirectory, CancellationToken ct = default);

    /// "Not now" to the question about the recording: nothing runs.
    Task DismissPromptAskAsync(string recordingDirectory, CancellationToken ct = default);

    /// The window of the meeting to take a picture of: Teams' call window, else Zoom's meeting
    /// window; 0 when there is none. It is looked up here because the app (NativeAOT) cannot use
    /// the UI Automation COM calls that tell a call window from Teams' main one.
    Task<long> GetMeetingWindowAsync(CancellationToken ct = default);

    /// The speaker who is the person recording (their speech comes from the microphone), or
    /// null when none stands out. Worked out once per recording, on first ask, then saved.
    Task<string?> GetSelfSpeakerAsync(string recordingDirectory, CancellationToken ct = default);

    /// What live transcription has produced so far for the recording in progress (null when
    /// none is running). Later segments arrive through LiveTranscript.
    Task<LiveUpdate?> GetLiveTranscriptAsync(CancellationToken ct = default);

    /// The draft of a stopped recording whose final text is not saved yet (null: none is held;
    /// a draft already saved is the recording's transcript, marked in its metadata).
    Task<LiveUpdate?> GetDraftAsync(string recordingDirectory, CancellationToken ct = default);

    /// Turns live transcription of the recording in progress on or off. It is off when a
    /// recording starts: the Worker and its models stay in memory for as long as it runs. Turned
    /// on, it catches up from the start of the recording (or from where it was turned off), then
    /// follows every 10 s. Throws when nothing is being recorded.
    Task SetLiveTranscriptionAsync(bool on, CancellationToken ct = default);

    /// Voice profiles: (name, number of recordings), and deleting one by name.
    Task<IReadOnlyList<VoiceProfileInfo>> ListVoiceProfilesAsync(CancellationToken ct = default);
    Task DeleteVoiceProfileAsync(string name, CancellationToken ct = default);

    /// Health checks for Help > System status.
    Task<IReadOnlyList<StatusCheck>> GetSystemStatusAsync(CancellationToken ct = default);

    Task RenameRecordingAsync(string recordingDirectory, string name, CancellationToken ct = default);

    /// Replaces the recording's tags (see RecordingMetadata.Tags).
    Task SetTagsAsync(string recordingDirectory, IReadOnlyList<string> tags, CancellationToken ct = default);

    /// Puts the recordings in a virtual folder ("Clientes/Acme", at most 3 levels; null: none).
    /// Only metadata.json and folders.json change: nothing moves on disk. A recording that
    /// cannot be written is counted in Failed and the others are moved.
    Task<FolderChange> MoveToFolderAsync(IReadOnlyList<string> recordingDirectories, string? folder, CancellationToken ct = default);

    /// Takes a move back: each recording still where the move put it returns to the folder it was
    /// in. Returns how many could not be written.
    Task<int> UndoMoveAsync(FolderChange change, CancellationToken ct = default);

    /// Adds an empty folder to folders.json, or finds the one there is, and returns it as
    /// spelled. Throws when the name breaks a rule or the list cannot be written.
    Task<string> CreateFolderAsync(string folder, CancellationToken ct = default);

    /// Renames or moves a folder, with its subfolders: `destination` is its new full path. Only
    /// the "folder" of metadata.json and folders.json change. A destination that is another
    /// folder is refused (Exists) unless `merge`. Running it again completes a partial one.
    Task<FolderTreeChange> RelocateFolderAsync(string folder, string destination, bool merge, CancellationToken ct = default);

    /// Removes a folder, never a recording: what is in it goes up to its parent.
    Task<FolderTreeChange> RemoveFolderAsync(string folder, CancellationToken ct = default);

    /// Takes one of the two back. Running it again completes a partial one.
    Task<FolderUndo> UndoFolderChangeAsync(FolderTreeChange change, CancellationToken ct = default);

    /// Sends each recording's folder to the Windows Recycle Bin. One that cannot go there is left
    /// as it is and returned in NeedsConfirmation; one that fails does not stop the others.
    Task<DeleteResult> DeleteRecordingsAsync(IReadOnlyList<string> recordingDirectories, CancellationToken ct = default);

    /// Deletes for good. Only after the user said yes to exactly that.
    Task<DeleteResult> DeletePermanentlyAsync(IReadOnlyList<string> recordingDirectories, CancellationToken ct = default);

    /// Sends only the mic, system and combined tracks of each recording to the Recycle Bin: the
    /// transcript, notes, screenshots and names stay. As DeleteRecordingsAsync, one that cannot go
    /// there is left as it is and returned in NeedsConfirmation. Refused while its audio is needed.
    Task<DeleteResult> DeleteAudioAsync(IReadOnlyList<string> recordingDirectories, CancellationToken ct = default);

    /// Deletes the audio for good. Only after the user said yes to exactly that.
    Task<DeleteResult> DeleteAudioPermanentlyAsync(IReadOnlyList<string> recordingDirectories, CancellationToken ct = default);

    Task<AppSettings> GetSettingsAsync(CancellationToken ct = default);

    Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default);

    Task<bool> HasHuggingFaceTokenAsync(CancellationToken ct = default);

    /// Stores the token in the OS credential store (null or empty removes it).
    Task SetHuggingFaceTokenAsync(string? token, CancellationToken ct = default);

    /// Asks Hugging Face whether a token (null: the saved one) can download the speaker models.
    Task<TokenCheck> CheckHuggingFaceTokenAsync(string? token, CancellationToken ct = default);

    /// Which models the current settings need on disk (engine, device and speakers), and their
    /// sizes. bestQuality: what transcribing again in the best quality would need.
    Task<ModelsStatus> GetModelsStatusAsync(bool bestQuality = false, CancellationToken ct = default);

    /// The GPUs Whisper can run on here. About the hardware only: which of them counts depends
    /// on "Process on" (Gpus.For), which the screens apply as it is changed.
    Task<Gpus> GetUsableGpusAsync(CancellationToken ct = default);

    /// Downloads what the current settings need and is missing (the speaker models only with
    /// speakers on and a token, or with them already there), reporting through ModelsProgress.
    /// One download at a time, shared with the jobs that would download the same files.
    Task<ModelsStatus> DownloadModelsAsync(CancellationToken ct = default);

    /// Opens the microphone and the output's loopback for a few seconds, as a recording would,
    /// and says how loud each was or why it could not be opened. Null ids: the defaults.
    Task<AudioTest> TestAudioAsync(string? micDeviceId, string? outputDeviceId, CancellationToken ct = default);

    /// Stops the recording in progress, if any, and exits the Host and its Worker.
    Task ShutdownAsync(CancellationToken ct = default);

    /// Raised whenever the recording or the job queue changes.
    event EventHandler<HostState> StateChanged;

    /// Peak levels while recording, about 20 times a second.
    event EventHandler<LevelUpdate> Levels;

    /// A recording's files changed (transcript, speakers, metadata): the UI reloads it.
    event EventHandler<string> RecordingChanged;

    /// New segments from live transcription, every few seconds while recording.
    event EventHandler<LiveUpdate> LiveTranscript;

    /// Progress of DownloadModelsAsync: one file at a time (Detail names it).
    event EventHandler<WorkerProgress> ModelsProgress;
}

/// Live segments From onwards (the ones before were sent already). No speakers yet: they are
/// known only after Stop. Draft: the light engine writes it, and the final text may replace it.
/// StartsOver: what was sent before is gone (the draft is redone in another language), so these
/// segments, From 0, are all there is.
public sealed record LiveUpdate(string RecordingDirectory, int From, IReadOnlyList<TranscriptSegment> Segments, bool Draft = false,
    bool StartsOver = false);

public sealed record HostHello(int ContractVersion, string AppVersion, int ProcessId);

/// Errors: one message per recording that could not be deleted, which stays as it was.
public sealed record DeleteResult(IReadOnlyList<string> NeedsConfirmation, IReadOnlyList<string> Errors);

/// Who is on the other end of a connection to the Host: the app, which is started again when it
/// crashes, or a tool (the MCP server an AI tool runs), which comes and goes.
public enum ClientKind { Tool, App }

/// How the recording's audio is reaching the disk. Retrying: writing fails and the audio waits
/// in memory. Lost: some was dropped; it stays after Stop, about the recording just saved.
public enum DiskWrite { Ok, Retrying, Lost }

public enum RecordingStatus { Idle, Recording, Stopping }

/// Stage is one of JobStages; the UI shows it in its language.
public sealed record JobState(string RecordingDirectory, string Stage, long Done, long Total, string? Device);

public static class JobStages
{
    public const string Preparing = "preparing";
    public const string Downloading = "downloading";
    public const string Transcribing = "transcribing";
    public const string Speakers = "speakers";
    public const string RetryOnCpu = "retry_cpu";
    public const string GpuFallback = "gpu_fallback";
}

/// AutoStartedBy: the meeting app whose meeting started this recording (AutoRecord), null when
/// started by hand. MeetingName: the meeting's name as read so far (NameFromMeeting).
/// PausedAtUtc: when the recording was paused, null while it records; PausedSeconds: the time
/// paused before that (the time recorded is now - RecordingStartedUtc - both).
/// MicMuted: the microphone of the recording in progress is muted.
/// MicStalled, SystemStalled: that side stopped delivering audio and is being reopened.
/// LiveDraft: the live text of the recording in progress is a draft. LiveDownload: the light
/// model is being downloaded for it, and how far (Done and Total of one file, named by Detail).
/// LiveProblem: why live transcription turned itself off. LiveDownloadFailed: it was the download
/// of the light model that failed.
public sealed record HostState(
    RecordingStatus Recording,
    string? RecordingDirectory,
    DateTime? RecordingStartedUtc,
    IReadOnlyList<string> QueuedJobs,
    JobState? CurrentJob,
    string? LastError,
    bool SystemAudioSilent,
    MeetingEndPrompt? MeetingEnd = null,
    bool MicStalled = false,
    bool LiveTranscribing = false,
    string? AutoStartedBy = null,
    string? MeetingName = null,
    AudioEndpoint? RecordingMic = null,
    AudioEndpoint? RecordingOutput = null,
    DateTime? PausedAtUtc = null,
    double PausedSeconds = 0,
    bool MicMuted = false,
    IReadOnlyList<PromptRun>? PromptRuns = null,
    IReadOnlyList<string>? PromptAsks = null,
    bool SystemStalled = false,
    DiskWrite DiskWrite = DiskWrite.Ok,
    VoiceOff VoiceOff = VoiceOff.None,
    JobProblem? JobProblem = null,
    bool LiveDraft = false,
    WorkerProgress? LiveDownload = null,
    string? LiveProblem = null,
    bool LiveDownloadFailed = false);

/// What the last job that went wrong, whole or in part, left undone. Code is one of JobErrors,
/// which the UI words in its language with the recording's name; Detail is the technical message.
/// It stays until dismissed, or until that recording is transcribed again.
public sealed record JobProblem(string RecordingDirectory, string Code, string? Detail = null);

public static class JobErrors
{
    // no text came out
    public const string Failed = "failed";
    public const string NoAudio = "no_audio";
    /// The Worker stopped making progress, twice.
    public const string Stuck = "stuck";
    /// The Worker died, twice.
    public const string EngineStopped = "engine_stopped";
    // the text is there
    public const string Speakers = "speakers";
    public const string SpeakerModels = "speaker_models";
    public const string Voices = "voices";
    /// The light engine could not be used: the text is Whisper's.
    public const string LightEngine = "light_engine";
}

/// Why the voice is not being recorded, when it is not the user's own mute (MicMuted).
public enum VoiceOff { None, MutedInMeeting, NoMeetingMicrophone }

/// A prompt running (or waiting its turn) on a recording: Error null. Or one that failed:
/// Error is one of PromptErrors, Detail what the tool said. One that ends well leaves the list.
/// StartedUtc: when its turn came, null while it waits for another recording's prompt.
public sealed record PromptRun(string RecordingDirectory, string PromptName, string? Error = null, string? Detail = null, DateTime? StartedUtc = null);

public sealed record AiToolInfo(string Id, string Name);

public static class PromptErrors
{
    public const string NoTool = "no_tool";
    public const string NoTranscript = "no_transcript";
    public const string Failed = "failed";
    public const string Timeout = "timeout";
    public const string Empty = "empty";
}

/// The meeting apps released the microphone: the UI asks whether to stop, and the Host stops on
/// its own at DeadlineUtc (people usually forget, which is why the question comes up).
public sealed record MeetingEndPrompt(IReadOnlyList<string> Apps, DateTime DeadlineUtc);

public sealed record AudioEndpoint(string Id, string Name, bool IsDefault)
{
    /// What a list of devices shows, and a screen reader says of the chosen one.
    public override string ToString() => Name;
}

public sealed record AudioDevices(IReadOnlyList<AudioEndpoint> Microphones, IReadOnlyList<AudioEndpoint> Outputs);

/// Null device ids mean the system default. CaptureSystem false records microphones only.
/// AppProcessIds: capture only what these processes (and their children) play, instead of the
/// whole output device. ContinueDirectory: records another part of that stopped recording
/// (the meeting was paused), joined after its audio.
public sealed record StartRecording(string? MicDeviceId, string? Mic2DeviceId, string? OutputDeviceId, bool CaptureSystem,
    IReadOnlyList<int>? AppProcessIds = null, string? AppNames = null, string? ContinueDirectory = null);

/// Conferencing: the app excludes its call audio from per-app capture (Teams, Zoom).
public sealed record AudioAppInfo(string Name, IReadOnlyList<int> ProcessIds, bool Active, bool Conferencing);

public sealed record LevelUpdate(float Mic, float System);

/// Peaks are 0..1; an error is why that side could not be opened (null when it was).
public sealed record AudioTest(float MicPeak, string? MicError, float SystemPeak, string? SystemError,
    bool MicRefused = false, bool SystemRefused = false);

/// JSON-RPC error codes of IHostApi that the UI words in its own language.
public static class HostErrors
{
    /// Windows refused to open an audio stream in every format tried (security software, likely).
    public const int AudioRefused = 1001;
}

/// A recording a move changed, and the folder text it had (null: none).
public sealed record FolderMove(string RecordingDirectory, string? PreviousFolder);

/// What a move did, so that UndoMoveAsync can take it back: the destination as it was spelled,
/// the recordings changed, the folders added to folders.json and how many could not be written.
public sealed record FolderChange(string? Folder, IReadOnlyList<FolderMove> Moved, IReadOnlyList<string> AddedFolders, int Failed = 0);

/// Why a folder was left as it was, or Done. Unreadable: some metadata.json could not be read,
/// so there is no telling whether that recording is in the folder.
public enum FolderOutcome { Done, Exists, IntoItself, TooDeep, Unreadable }

/// A recording whose folder was changed: the text it had and the one it was given (null: none).
public sealed record FolderTreeMove(string RecordingDirectory, string? PreviousFolder, string? NewFolder);

/// What renaming, moving or removing a folder did, so that it can be taken back. Failed: the
/// recordings that could not be written, still in the old folder, which then stays listed.
/// ListNotUpdated: folders.json could not be written at the end, so the old folder stays in it.
public sealed record FolderTreeChange(FolderOutcome Outcome, IReadOnlyList<FolderTreeMove> Moved,
    IReadOnlyList<string> AddedFolders, IReadOnlyList<string> RemovedFolders, int Failed = 0,
    IReadOnlyList<string>? Unreadable = null, bool ListNotUpdated = false, string? Source = null);

/// What taking a change back could not do: the recordings not written, and folders.json.
public sealed record FolderUndo(int Failed, bool ListNotUpdated = false);

public sealed record VoiceProfileInfo(string Name, int Recordings);

public enum CheckLevel { Ok, Warning, Error }

/// A system check as text keys the UI translates: Key names the check ("check.mic"), Detail is
/// the key of what was found, with Args for its placeholders (device names, paths).
public sealed record StatusCheck(string Key, CheckLevel Level, string Detail, IReadOnlyList<string> Args);

/// The new text of one segment, by its position in the transcript.
public sealed record SegmentEdit(int Index, string Text);
