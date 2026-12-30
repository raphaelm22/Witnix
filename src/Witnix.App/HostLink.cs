using StreamJsonRpc;
using Witnix.App.Localization;
using Witnix.Contracts;
using Witnix.Core.Search;
using Witnix.Core.Settings;

namespace Witnix.App;

/// A call made while the Host is away. The app says so and stays up (App handles what no
/// caller caught).
public sealed class HostUnavailableException(Exception? inner = null) : Exception(Tr.Get("host.unavailable"), inner);

/// The one IHostApi the view models hold for as long as the app runs: it forwards to the
/// current connection and re-raises its events, so a reconnection leaves them, and what is
/// being typed in them, as they are.
sealed class HostLink : IHostApi
{
    static readonly HostState Nothing = new(RecordingStatus.Idle, null, null, [], null, null, false);

    IHostApi? current;

    public event EventHandler<HostState>? StateChanged;
    public event EventHandler<LevelUpdate>? Levels;
    public event EventHandler<string>? RecordingChanged;
    public event EventHandler<LiveUpdate>? LiveTranscript;
    public event EventHandler<WorkerProgress>? ModelsProgress;

    public void Attach(IHostApi api)
    {
        current = api;
        // one that was replaced has nothing more to say
        api.StateChanged += (_, e) => { if (current == api) StateChanged?.Invoke(this, e); };
        api.Levels += (_, e) => { if (current == api) Levels?.Invoke(this, e); };
        api.RecordingChanged += (_, e) => { if (current == api) RecordingChanged?.Invoke(this, e); };
        api.LiveTranscript += (_, e) => { if (current == api) LiveTranscript?.Invoke(this, e); };
        api.ModelsProgress += (_, e) => { if (current == api) ModelsProgress?.Invoke(this, e); };
    }

    /// The connection dropped: nothing is being recorded or processed as far as anyone knows.
    public void Detach()
    {
        current = null;
        StateChanged?.Invoke(this, Nothing);
    }

    async Task Call(Func<IHostApi, Task> call)
    {
        var api = current ?? throw new HostUnavailableException();
        try { await call(api); }
        catch (Exception e) when (Dropped(e)) { throw new HostUnavailableException(e); }
    }

    async Task<T> Call<T>(Func<IHostApi, Task<T>> call)
    {
        var api = current ?? throw new HostUnavailableException();
        try { return await call(api); }
        catch (Exception e) when (Dropped(e)) { throw new HostUnavailableException(e); }
    }

    // an IOException here is the pipe breaking under a write: the Host's own come wrapped, as
    // RemoteInvocationException
    static bool Dropped(Exception e) => e is ConnectionLostException or ObjectDisposedException or IOException;

    public bool Connected => current is not null;

    public Task<HostHello> HelloAsync(int contractVersion, ClientKind client = ClientKind.Tool, CancellationToken ct = default) =>
        Call(h => h.HelloAsync(contractVersion, client, ct));
    public Task<HostState> GetStateAsync(CancellationToken ct = default) =>
        Call(h => h.GetStateAsync(ct));
    public Task<AudioDevices> ListDevicesAsync(CancellationToken ct = default) =>
        Call(h => h.ListDevicesAsync(ct));
    public Task<IReadOnlyList<AudioAppInfo>> ListAppsAsync(CancellationToken ct = default) =>
        Call(h => h.ListAppsAsync(ct));
    public Task StartRecordingAsync(StartRecording request, CancellationToken ct = default) =>
        Call(h => h.StartRecordingAsync(request, ct));
    public Task<string?> StopRecordingAsync(CancellationToken ct = default) =>
        Call(h => h.StopRecordingAsync(ct));
    public Task DiscardRecordingAsync(CancellationToken ct = default) =>
        Call(h => h.DiscardRecordingAsync(ct));
    public Task SetMicMutedAsync(bool muted, CancellationToken ct = default) =>
        Call(h => h.SetMicMutedAsync(muted, ct));
    public Task SetPausedAsync(bool paused, CancellationToken ct = default) =>
        Call(h => h.SetPausedAsync(paused, ct));
    public Task SetMicGainAsync(float gain, CancellationToken ct = default) =>
        Call(h => h.SetMicGainAsync(gain, ct));
    public Task AnswerMeetingEndAsync(bool keepRecording, CancellationToken ct = default) =>
        Call(h => h.AnswerMeetingEndAsync(keepRecording, ct));
    public Task DismissErrorAsync(CancellationToken ct = default) =>
        Call(h => h.DismissErrorAsync(ct));
    public Task EnqueueAsync(string recordingDirectory, bool bestQuality = false, CancellationToken ct = default) =>
        Call(h => h.EnqueueAsync(recordingDirectory, bestQuality, ct));
    public Task CancelJobAsync(CancellationToken ct = default) =>
        Call(h => h.CancelJobAsync(ct));
    public Task<IReadOnlyList<SearchHit>> SearchAsync(string query, bool semantic, CancellationToken ct = default) =>
        Call(h => h.SearchAsync(query, semantic, ct));
    public Task SaveSpeakerNamesAsync(string recordingDirectory, IReadOnlyDictionary<string, string> names, CancellationToken ct = default) =>
        Call(h => h.SaveSpeakerNamesAsync(recordingDirectory, names, ct));
    public Task EditSegmentAsync(string recordingDirectory, int index, string text, CancellationToken ct = default) =>
        Call(h => h.EditSegmentAsync(recordingDirectory, index, text, ct));
    public Task EditSegmentsAsync(string recordingDirectory, IReadOnlyList<SegmentEdit> edits, CancellationToken ct = default) =>
        Call(h => h.EditSegmentsAsync(recordingDirectory, edits, ct));
    public Task SaveNotesAsync(string recordingDirectory, string notes, string? loaded = null, CancellationToken ct = default) =>
        Call(h => h.SaveNotesAsync(recordingDirectory, notes, loaded, ct));
    public Task AddNotesAsync(string recordingDirectory, string? title, string author, string text, CancellationToken ct = default) =>
        Call(h => h.AddNotesAsync(recordingDirectory, title, author, text, ct));
    public Task<IReadOnlyList<AiToolInfo>> ListAiToolsAsync(CancellationToken ct = default) =>
        Call(h => h.ListAiToolsAsync(ct));
    public Task RunPromptAsync(string recordingDirectory, Core.Ai.AiPrompt prompt, CancellationToken ct = default) =>
        Call(h => h.RunPromptAsync(recordingDirectory, prompt, ct));
    public Task CancelPromptAsync(string recordingDirectory, CancellationToken ct = default) =>
        Call(h => h.CancelPromptAsync(recordingDirectory, ct));
    public Task DismissPromptAskAsync(string recordingDirectory, CancellationToken ct = default) =>
        Call(h => h.DismissPromptAskAsync(recordingDirectory, ct));
    public Task<long> GetMeetingWindowAsync(CancellationToken ct = default) =>
        Call(h => h.GetMeetingWindowAsync(ct));
    public Task<string?> GetSelfSpeakerAsync(string recordingDirectory, CancellationToken ct = default) =>
        Call(h => h.GetSelfSpeakerAsync(recordingDirectory, ct));
    public Task<LiveUpdate?> GetDraftAsync(string recordingDirectory, CancellationToken ct = default) =>
        Call(h => h.GetDraftAsync(recordingDirectory, ct));
    public Task<LiveUpdate?> GetLiveTranscriptAsync(CancellationToken ct = default) =>
        Call(h => h.GetLiveTranscriptAsync(ct));
    public Task SetLiveTranscriptionAsync(bool on, CancellationToken ct = default) =>
        Call(h => h.SetLiveTranscriptionAsync(on, ct));
    public Task<IReadOnlyList<VoiceProfileInfo>> ListVoiceProfilesAsync(CancellationToken ct = default) =>
        Call(h => h.ListVoiceProfilesAsync(ct));
    public Task DeleteVoiceProfileAsync(string name, CancellationToken ct = default) =>
        Call(h => h.DeleteVoiceProfileAsync(name, ct));
    public Task<IReadOnlyList<StatusCheck>> GetSystemStatusAsync(CancellationToken ct = default) =>
        Call(h => h.GetSystemStatusAsync(ct));
    public Task RenameRecordingAsync(string recordingDirectory, string name, CancellationToken ct = default) =>
        Call(h => h.RenameRecordingAsync(recordingDirectory, name, ct));
    public Task SetTagsAsync(string recordingDirectory, IReadOnlyList<string> tags, CancellationToken ct = default) =>
        Call(h => h.SetTagsAsync(recordingDirectory, tags, ct));
    public Task<FolderChange> MoveToFolderAsync(IReadOnlyList<string> recordingDirectories, string? folder, CancellationToken ct = default) =>
        Call(h => h.MoveToFolderAsync(recordingDirectories, folder, ct));
    public Task<int> UndoMoveAsync(FolderChange change, CancellationToken ct = default) =>
        Call(h => h.UndoMoveAsync(change, ct));
    public Task<string> CreateFolderAsync(string folder, CancellationToken ct = default) =>
        Call(h => h.CreateFolderAsync(folder, ct));
    public Task<FolderTreeChange> RelocateFolderAsync(string folder, string destination, bool merge, CancellationToken ct = default) =>
        Call(h => h.RelocateFolderAsync(folder, destination, merge, ct));
    public Task<FolderTreeChange> RemoveFolderAsync(string folder, CancellationToken ct = default) =>
        Call(h => h.RemoveFolderAsync(folder, ct));
    public Task<FolderUndo> UndoFolderChangeAsync(FolderTreeChange change, CancellationToken ct = default) =>
        Call(h => h.UndoFolderChangeAsync(change, ct));
    public Task<DeleteResult> DeleteRecordingsAsync(IReadOnlyList<string> recordingDirectories, CancellationToken ct = default) =>
        Call(h => h.DeleteRecordingsAsync(recordingDirectories, ct));
    public Task<DeleteResult> DeletePermanentlyAsync(IReadOnlyList<string> recordingDirectories, CancellationToken ct = default) =>
        Call(h => h.DeletePermanentlyAsync(recordingDirectories, ct));
    public Task<DeleteResult> DeleteAudioAsync(IReadOnlyList<string> recordingDirectories, CancellationToken ct = default) =>
        Call(h => h.DeleteAudioAsync(recordingDirectories, ct));
    public Task<DeleteResult> DeleteAudioPermanentlyAsync(IReadOnlyList<string> recordingDirectories, CancellationToken ct = default) =>
        Call(h => h.DeleteAudioPermanentlyAsync(recordingDirectories, ct));
    public Task<AppSettings> GetSettingsAsync(CancellationToken ct = default) =>
        Call(h => h.GetSettingsAsync(ct));
    public Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default) =>
        Call(h => h.SaveSettingsAsync(settings, ct));
    public Task<bool> HasHuggingFaceTokenAsync(CancellationToken ct = default) =>
        Call(h => h.HasHuggingFaceTokenAsync(ct));
    public Task SetHuggingFaceTokenAsync(string? token, CancellationToken ct = default) =>
        Call(h => h.SetHuggingFaceTokenAsync(token, ct));
    public Task<TokenCheck> CheckHuggingFaceTokenAsync(string? token, CancellationToken ct = default) =>
        Call(h => h.CheckHuggingFaceTokenAsync(token, ct));
    public Task<ModelsStatus> GetModelsStatusAsync(bool bestQuality = false, CancellationToken ct = default) =>
        Call(h => h.GetModelsStatusAsync(bestQuality, ct));
    public Task<Gpus> GetUsableGpusAsync(CancellationToken ct = default) =>
        Call(h => h.GetUsableGpusAsync(ct));
    public Task<ModelsStatus> DownloadModelsAsync(CancellationToken ct = default) =>
        Call(h => h.DownloadModelsAsync(ct));
    public Task<AudioTest> TestAudioAsync(string? micDeviceId, string? outputDeviceId, CancellationToken ct = default) =>
        Call(h => h.TestAudioAsync(micDeviceId, outputDeviceId, ct));
    public Task ShutdownAsync(CancellationToken ct = default) =>
        Call(h => h.ShutdownAsync(ct));
}
