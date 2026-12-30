using Witnix.Core.Recordings;
using Witnix.Core.Settings;
using Witnix.App.Localization;
using Witnix.Contracts;

namespace Witnix.App.ViewModels;

/// The live draft on the main window: what the option in use does, which engine writes the
/// final text, and the draft of a stopped recording the Host still holds.
public sealed partial class MainViewModel
{
    Gpus? gpus;
    bool gpusAsked;

    /// Said again where a draft or the option in use shows: the settings, the language, the
    /// recording shown or the GPU's answer may be new.
    void ShowFinalEngine()
    {
        var transcription = settings.Transcription;
        var mac = OperatingSystem.IsMacOS();
        bool? gpu = gpus is null ? null : gpus.For(transcription.Device) is not null;
        var light = mac ? false : LiveTexts.FinalIsLight(transcription.Engine, transcription.Language, gpu);
        if (Selected is { } open) open.FinalIsLight = light;
        if (Live is { } live) live.Hint = mac ? Tr.Get("live.start_hint") : LiveTexts.About(transcription.LiveEngine, light, gpu);
        // asked only when something on screen waits for it
        if (Live is not null && gpus is null && !mac || light is null && Selected is { PromptWaits: true }) _ = AskGpusAsync();
    }

    async Task AskGpusAsync()
    {
        // once, however it goes: every state of the Host comes through here
        if (gpusAsked) return;
        gpusAsked = true;
        try
        {
            gpus = await host.GetUsableGpusAsync();
            ShowFinalEngine();
        }
        catch (Exception e)
        {
            AppLog.Write("usable GPU not known: " + e.Message);
        }
    }

    /// Opened after the meeting, or after the app was closed, while the final text is being
    /// made: the draft is still the Host's.
    async Task RestoreDraftAsync(RecordingViewModel rec)
    {
        if (rec.Live is not null || IsBeingRecorded(rec.Folder.Directory)) return;
        try
        {
            if (await host.GetDraftAsync(rec.Folder.Directory) is not { Segments.Count: > 0 } draft) return;
            if (Selected != rec || rec.Live is not null) return;
            var session = new LiveSession(rec.Folder.Directory) { IsRecording = false, Restored = true, TextBefore = LastTextAt(rec.Folder.Directory) };
            session.Add(draft);
            rec.Live = session;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            AppLog.Write("the draft was not read: " + e.Message);
        }
    }

    bool IsBeingRecorded(string dir) => string.Equals(lastState?.RecordingDirectory, dir, StringComparison.OrdinalIgnoreCase);

    bool IsWorkedOn(string dir) => WorkedOn(lastState).Contains(dir, StringComparer.OrdinalIgnoreCase);

    static IEnumerable<string> WorkedOn(HostState? s) => s is null ? [] : s.QueuedJobs.Append(s.CurrentJob?.RecordingDirectory).OfType<string>();

    static double LastTextAt(string dir) =>
        new RecordingFolder(dir).ReadTranscript()?.Segments.Select(s => s.Start).DefaultIfEmpty(-1).Max() ?? -1;

    /// Whether the files of a stopped recording hold what takes the live lines' place.
    bool TextArrived(LiveSession session)
    {
        var dir = session.Directory;
        if (!File.Exists(Path.Combine(dir, RecordingFolder.TranscriptFile))) return false;
        // no part is left to transcribe: what is there is all of it
        if (new RecordingFolder(dir).ReadMetadata() is not { TranscribeFrom: not null }) return true;
        // a continued meeting has its earlier text there all along. With no job left, what was
        // not there when the part began is its final text, or the draft saved for want of one
        return !IsWorkedOn(dir) && LastTextAt(dir) > session.TextBefore;
    }
}
