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
        var light = mac ? false : LiveTexts.FinalIsLight(transcription.Engine, transcription.Language,
            gpus is null ? null : gpus.For(transcription.Device) is not null);
        if (Selected is { } open) open.FinalIsLight = light;
        if (Live is { } live) live.Hint = mac ? Tr.Get("live.start_hint") : LiveTexts.About(transcription.LiveEngine, light);
        // asked only when something on screen waits for it
        if (light is null && (Live is not null || Selected is { PromptWaits: true })) _ = AskGpusAsync();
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
            var session = new LiveSession(rec.Folder.Directory) { IsRecording = false, Restored = true };
            session.Add(draft);
            rec.Live = session;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            AppLog.Write("the draft was not read: " + e.Message);
        }
    }

    bool IsBeingRecorded(string dir) => string.Equals(lastState?.RecordingDirectory, dir, StringComparison.OrdinalIgnoreCase);

    bool IsWorkedOn(string dir) => lastState is { } s && (string.Equals(s.CurrentJob?.RecordingDirectory, dir, StringComparison.OrdinalIgnoreCase)
        || s.QueuedJobs.Any(q => string.Equals(q, dir, StringComparison.OrdinalIgnoreCase)));

    /// Whether the files of a stopped recording hold what takes the live lines' place.
    bool TextArrived(string dir)
    {
        if (!File.Exists(Path.Combine(dir, RecordingFolder.TranscriptFile))) return false;
        var metadata = new RecordingFolder(dir).ReadMetadata();
        // a continued meeting has its earlier text there all along; a draft saved in it, with no
        // job left, is what there is of the new part
        return metadata is not { TranscribeFrom: not null } || metadata.DraftFrom is not null && !IsWorkedOn(dir);
    }
}
