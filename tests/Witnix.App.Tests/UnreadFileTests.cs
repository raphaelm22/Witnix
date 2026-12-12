using Witnix.App.ViewModels;
using Witnix.Core.Recordings;

namespace Witnix.App.Tests;

/// A file another program holds is not read, which is not the same as missing: what is on
/// screen stays, and nothing built without it is sent to the Host to be saved over it.
public sealed class UnreadFileTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("tt-unread-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    RecordingFolder Recording()
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, "recording_20261212_100000")).FullName);
        var meta = RecordingMetadata.Start(rec, new DateTime(2026, 12, 12, 10, 0, 0));
        meta.Stop(new DateTime(2026, 12, 12, 10, 1, 0), 60, new Dictionary<string, string>());
        meta.Name = "Weekly sync";
        meta.Tags = ["product"];
        rec.WriteMetadata(meta);
        var t = Transcript.Create("pt", 10);
        t.Add(0, 2, "bom dia", "SPEAKER_00");
        t.Add(2, 4, "tudo bem", "SPEAKER_01");
        rec.WriteTranscript(t);
        rec.WriteSpeakerNames(new Dictionary<string, string> { ["SPEAKER_00"] = "Ana", ["SPEAKER_01"] = "Bruno" });
        File.WriteAllText(rec.PathOf(RecordingFolder.NotesFile), "written before");
        return rec;
    }

    static FileStream Hold(RecordingFolder rec, string file) => new(rec.PathOf(file), FileMode.Open, FileAccess.Read, FileShare.None);

    static Task Ui(Action test) => UiSession.Instance.Dispatch(test, TestContext.Current.CancellationToken);

    (RecordingViewModel View, FakeHost Host) Open(RecordingFolder rec)
    {
        var host = new FakeHost(root);
        return (new RecordingViewModel(host, rec.Directory, null), host);
    }

    static void Run(Task t) => Assert.True(t.IsCompletedSuccessfully, t.Exception?.ToString());

    [Fact]
    public Task A_held_metadata_keeps_the_name_and_tags_shown() => Ui(() =>
    {
        var rec = Recording();
        var (view, host) = Open(rec);

        using (Hold(rec, RecordingFolder.MetadataFile))
        {
            view.Reload();
            Run(view.RenameCommand.ExecuteAsync(null)); // the box loses focus
        }

        Assert.Equal("Weekly sync", view.Name);
        Assert.Equal(["product"], view.Tags.Select(t => t.Name));
        Assert.Empty(host.Calls);
    });

    [Fact]
    public Task A_recording_opened_while_its_metadata_is_held_saves_nothing_over_it() => Ui(() =>
    {
        var rec = Recording();
        var holder = Hold(rec, RecordingFolder.MetadataFile);
        var (view, host) = Open(rec);
        view.NewTag = "new";

        Run(view.RenameCommand.ExecuteAsync(null));
        Run(view.AddTagCommand.ExecuteAsync(null));
        Assert.Empty(host.Calls);
        Assert.Equal("new", view.NewTag); // still there to be added

        holder.Dispose();
        Run(view.AddTagCommand.ExecuteAsync(null));
        Assert.Equal(["tags product,new"], host.Calls);
    });

    [Fact]
    public Task A_held_speaker_names_file_keeps_the_names_shown() => Ui(() =>
    {
        var rec = Recording();
        var (view, _) = Open(rec);

        using (Hold(rec, RecordingFolder.SpeakerNamesFile)) view.Reload();

        Assert.Equal(["Ana", "Bruno"], view.Speakers.Select(s => s.Name));
    });

    [Fact]
    public Task Names_typed_before_the_names_were_read_do_not_drop_the_others() => Ui(() =>
    {
        var rec = Recording();
        var holder = Hold(rec, RecordingFolder.SpeakerNamesFile);
        var (view, host) = Open(rec);
        view.Speakers[1].Name = "Carla";

        Run(view.SaveSpeakerNamesAsync());
        Assert.Empty(host.Calls);

        holder.Dispose();
        Run(view.SaveSpeakerNamesAsync());
        Assert.Equal(["names SPEAKER_00=Ana,SPEAKER_01=Carla"], host.Calls);
    });

    [Fact]
    public Task Held_notes_stay_as_shown() => Ui(() =>
    {
        var rec = Recording();
        var (view, _) = Open(rec);

        using (Hold(rec, RecordingFolder.NotesFile)) view.Reload();

        Assert.Equal("written before", view.Notes);
    });

    [Fact]
    public Task Notes_typed_before_the_notes_were_read_do_not_replace_them() => Ui(() =>
    {
        var rec = Recording();
        var holder = Hold(rec, RecordingFolder.NotesFile);
        var (view, host) = Open(rec);
        view.Notes = "typed now";

        Run(view.SaveNotesCommand.ExecuteAsync(null));
        Assert.Empty(host.Calls);

        holder.Dispose();
        Run(view.SaveNotesCommand.ExecuteAsync(null));
        Assert.Equal(["notes written before\n\ntyped now"], host.Calls);
    });

    [Fact]
    public Task A_held_transcript_keeps_the_conversation_shown() => Ui(() =>
    {
        var rec = Recording();
        var (view, _) = Open(rec);

        using (Hold(rec, RecordingFolder.TranscriptFile)) view.Reload();

        Assert.True(view.HasTranscript);
        Assert.Equal(["bom dia", "tudo bem"], view.Segments.Select(s => s.Text));
        Assert.Equal(["Ana", "Bruno"], view.Speakers.Select(s => s.Name));
    });
}
