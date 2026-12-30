using Witnix.Core.Recordings;

namespace Witnix.Host;

/// The live draft as a recording's transcript, marked as such in its metadata, for when no final
/// text comes to replace it. Text already final stays as it is, before the draft.
static class Drafts
{
    /// True when the recording's transcript now holds the run's draft.
    public static bool Save(LiveTranscription live) => RecordingStore.Exclusive(() =>
    {
        var rec = new RecordingFolder(live.RecordingDirectory);
        var draft = live.Result.Segments;
        if (draft.Count == 0 || rec.LoadMetadata() is not { } metadata) return false;
        var there = rec.LoadTranscript();
        // a run that starts the recording finds no final text to leave before it
        if (there is not null && live.Offset <= 0 && metadata.DraftFrom is null) return false;
        var before = there?.Segments.Where(s => s.Start < live.Offset).ToList() ?? [];
        // without a text before it, all of the transcript is the draft
        var from = before.Count == 0 ? 0 : Math.Min(metadata.DraftFrom ?? live.Offset, live.Offset);
        var language = there?.Language is { Length: > 0 } known ? known : live.Language ?? "";
        var transcript = Transcript.Create(language, metadata.Duration ?? 0);
        foreach (var s in before) transcript.Append(s);
        foreach (var s in draft) transcript.Add(s.Start, s.End, s.Text);
        // the mark first: a Host that dies in between must not leave a draft passing for final
        RecordingStore.Update(rec, m => m.DraftFrom = from);
        RecordingStore.SaveTranscript(rec, transcript);
        return true;
    });
}
