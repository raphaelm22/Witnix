using System.IO.Pipelines;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Witnix.Contracts;
using Witnix.Core.Recordings;
using Witnix.Core.Search;

namespace Witnix.Mcp.Tests;

/// The server as an MCP client sees it, over in-memory streams. The recordings are synthetic.
public sealed class McpServerTests : IAsyncDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("witnix-mcp-").FullName;
    readonly FakeSemantic semantic = new();
    readonly FakeLive live = new();
    readonly FakeNotes notes = new();
    IHost? host;
    McpClient? client;

    sealed class FakeSemantic : ISemanticSearch
    {
        public Func<string, IReadOnlyList<SearchHit>>? Answer;

        public Task<IReadOnlyList<SearchHit>> SearchAsync(string query, CancellationToken ct) =>
            Answer is null ? throw new InvalidOperationException("the Host is not running") : Task.FromResult(Answer(query));
    }

    /// The Host's meeting in progress: null when nothing is being recorded.
    sealed class FakeLive : ILiveTranscripts
    {
        public LiveMeeting? Now;
        public int Starts;

        public Task<LiveMeeting?> GetLiveAsync(CancellationToken ct) => Task.FromResult(Now);

        public Task StartLiveAsync(CancellationToken ct)
        {
            Starts++;
            Now = Now! with { Transcribing = true };
            return Task.CompletedTask;
        }
    }

    /// The Host's add_notes, as it does it: after what is there.
    sealed class FakeNotes : INotesWriter
    {
        public readonly List<string> Authors = [];

        public Task AddNotesAsync(string recordingDirectory, string? title, string author, string text, CancellationToken ct)
        {
            Authors.Add(author);
            var path = new RecordingFolder(recordingDirectory).PathOf(RecordingFolder.NotesFile);
            var before = File.Exists(path) ? File.ReadAllText(path) : "";
            File.WriteAllText(path, MeetingNotes.Append(before, MeetingNotes.Block(title, author, DateTime.Now, text)));
            return Task.CompletedTask;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (client is not null) await client.DisposeAsync();
        if (host is not null)
        {
            await host.StopAsync();
            host.Dispose();
        }
        Directory.Delete(root, recursive: true);
    }

    async Task<McpClient> ConnectAsync()
    {
        var toServer = new Pipe();
        var toClient = new Pipe();
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddWitnixMcp(new RecordingLibrary(() => root, semantic, live, notes))
            .WithStreamServerTransport(toServer.Reader.AsStream(), toClient.Writer.AsStream());
        host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        return client = await McpClient.CreateAsync(new StreamClientTransport(toServer.Writer.AsStream(), toClient.Reader.AsStream(), null),
            cancellationToken: TestContext.Current.CancellationToken);
    }

    /// A finished recording with a transcript; returns its folder.
    RecordingFolder Recording(DateTime started, string? name, params (double Start, string Speaker, string Text)[] lines)
    {
        var rec = new RecordingFolder(Path.Combine(root, RecordingFolder.NewName(started)));
        Directory.CreateDirectory(rec.Directory);
        var meta = RecordingMetadata.Start(rec, started);
        if (name is not null) meta.Name = name;
        var duration = lines.Length == 0 ? 60 : lines[^1].Start + 5;
        meta.Stop(started.AddSeconds(duration), duration, new Dictionary<string, string>());
        rec.WriteMetadata(meta);
        if (lines.Length > 0)
        {
            var t = Transcript.Create("pt", duration);
            foreach (var (start, speaker, text) in lines) t.Add(start, start + 4, text, speaker);
            rec.WriteTranscript(t);
        }
        return rec;
    }

    static string Text(CallToolResult r)
    {
        Assert.NotEqual(true, r.IsError);
        return string.Concat(r.Content.OfType<TextContentBlock>().Select(c => c.Text));
    }

    Task<CallToolResult> Call(string tool, Dictionary<string, object?> args) =>
        client!.CallToolAsync(tool, args, cancellationToken: TestContext.Current.CancellationToken).AsTask();

    [Fact]
    public async Task Offers_the_read_only_tools_and_the_prompts()
    {
        var c = await ConnectAsync();
        var tools = await c.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(["add_notes", "get_recording", "get_transcript", "list_recordings", "search_recordings", "start_live_transcription"], tools.Select(t => t.Name).Order());
        Assert.All(tools.Where(t => t.Name is not ("start_live_transcription" or "add_notes")), t => Assert.True(t.ProtocolTool.Annotations?.ReadOnlyHint));
        Assert.All(tools, t => Assert.False(t.ProtocolTool.Annotations?.DestructiveHint));
        var prompts = await c.ListPromptsAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(["action_items", "meeting_minutes"], prompts.Select(p => p.Name).Order());
        Assert.Contains("search_recordings", c.ServerInstructions);
    }

    [Fact]
    public async Task Lists_newest_first_and_filters_by_date_and_title()
    {
        Recording(new DateTime(2026, 10, 20, 9, 0, 0), "Planejamento", (0, "SPEAKER_00", "bom dia"));
        Recording(new DateTime(2026, 10, 23, 14, 30, 0), null, (0, "SPEAKER_01", "oi"));
        Recording(new DateTime(2026, 10, 25, 10, 0, 0), "Revisão de sprint");
        await ConnectAsync();

        var all = Text(await Call("list_recordings", []));
        Assert.True(all.IndexOf("20261025_100000", StringComparison.Ordinal) < all.IndexOf("20261023_143000", StringComparison.Ordinal));
        Assert.Contains("Recording of 2026-10-23 14:30", all);
        Assert.Contains("Revisão de sprint | not transcribed", all);

        var since = Text(await Call("list_recordings", new() { ["since"] = "2026-10-21" }));
        Assert.DoesNotContain("Planejamento", since);
        var titled = Text(await Call("list_recordings", new() { ["title"] = "revisao" }));
        Assert.Contains("Revisão de sprint", titled);
        Assert.DoesNotContain("20261023", titled);
    }

    [Fact]
    public async Task Recordings_show_their_tags_and_can_be_listed_by_one()
    {
        var planning = Recording(new DateTime(2026, 10, 20, 9, 0, 0), "Planejamento", (0, "SPEAKER_00", "bom dia"));
        var meta = planning.ReadMetadata()!;
        meta.Tags = ["Produto", "1-on-1"];
        planning.WriteMetadata(meta);
        Recording(new DateTime(2026, 10, 23, 14, 30, 0), "Outra", (0, "SPEAKER_01", "oi"));
        await ConnectAsync();

        Assert.Contains("Planejamento | #Produto #1-on-1", Text(await Call("list_recordings", [])));
        var tagged = Text(await Call("list_recordings", new() { ["tag"] = "#produto" }));
        Assert.Contains("Planejamento", tagged);
        Assert.DoesNotContain("Outra", tagged);
        Assert.Contains("tags: Produto, 1-on-1", Text(await Call("get_recording", new() { ["recording_id"] = planning.Id })));
    }

    [Fact]
    public async Task A_meeting_whose_audio_was_deleted_is_still_served_with_its_text_and_notes()
    {
        var rec = Recording(new DateTime(2026, 10, 20, 9, 0, 0), "Planejamento", (0, "SPEAKER_00", "o orçamento fecha na sexta"));
        File.WriteAllText(rec.PathOf(RecordingFolder.NotesFile), "trazer números");
        // as the Host leaves it: the metadata still names tracks that are gone
        var meta = rec.ReadMetadata()!;
        meta.Stop(meta.StoppedAt!.Value, 5, new Dictionary<string, string> { ["combined"] = rec.PathOf("combined_audio.wav") });
        meta.AudioDeletedAt = new DateTime(2026, 12, 22);
        rec.WriteMetadata(meta);
        await ConnectAsync();

        Assert.Contains("Planejamento", Text(await Call("list_recordings", [])));
        Assert.Contains("orçamento", Text(await Call("search_recordings", new() { ["query"] = "orçamento" })));
        Assert.Contains("o orçamento fecha na sexta", Text(await Call("get_transcript", new() { ["recording_id"] = rec.Id })));
        Assert.Contains("trazer números", Text(await Call("get_transcript", new() { ["recording_id"] = rec.Id })));
        Assert.Contains(rec.Directory, Text(await Call("get_recording", new() { ["recording_id"] = rec.Id })));
    }

    static void Put(RecordingFolder rec, System.Text.Json.Nodes.JsonNode folder)
    {
        var meta = rec.ReadMetadata()!;
        meta.Node["folder"] = folder;
        rec.WriteMetadata(meta);
    }

    [Fact]
    public async Task Recordings_show_their_folder_and_can_be_listed_by_one()
    {
        var acme = Recording(new DateTime(2026, 10, 20, 9, 0, 0), "Acme", (0, "SPEAKER_00", "bom dia"));
        Put(acme, "Clientes/Ações");
        Put(Recording(new DateTime(2026, 10, 21, 9, 0, 0), "Geral"), "Clientes");
        var loose = Recording(new DateTime(2026, 10, 22, 9, 0, 0), "Solta");
        Put(Recording(new DateTime(2026, 10, 23, 9, 0, 0), "Quebrada"), 7);
        await ConnectAsync();

        var all = Text(await Call("list_recordings", []));
        Assert.Contains("| Acme | folder: Clientes/Ações |", all);
        Assert.Contains("| Solta | not transcribed", all);
        Assert.Contains("| Quebrada | not transcribed", all);
        Assert.Equal(all, Text(await Call("list_recordings", new() { ["folder"] = " " })));

        var parent = Text(await Call("list_recordings", new() { ["folder"] = "CLIENTES" }));
        Assert.StartsWith("2 recordings:", parent);
        Assert.Contains("Acme", parent);
        Assert.Contains("Geral", parent);
        var child = Text(await Call("list_recordings", new() { ["folder"] = "clientes/acoes/" }));
        Assert.StartsWith("1 recordings:", child);
        Assert.Contains("Acme", child);
        foreach (var none in new[] { "Cli", "Ações", "Clientes/Ações/2026/Extra" })
            Assert.Equal("No recordings found.", Text(await Call("list_recordings", new() { ["folder"] = none })));

        var details = Text(await Call("get_recording", new() { ["recording_id"] = acme.Id })).ReplaceLineEndings("\n");
        Assert.Contains("\nfolder: Clientes/Ações\n", details);
        Assert.Contains($"\ndirectory: {acme.Directory}\n", details);
        Assert.DoesNotContain("folder:", Text(await Call("get_recording", new() { ["recording_id"] = loose.Id })));
    }

    [Fact]
    public async Task The_meeting_being_recorded_is_listed_by_its_folder_too()
    {
        var started = DateTime.Now.AddMinutes(-3);
        var open = new RecordingFolder(Path.Combine(root, RecordingFolder.NewName(started)));
        Directory.CreateDirectory(open.Directory);
        open.WriteMetadata(RecordingMetadata.Start(open, started));
        Put(open, "Clientes/Acme");
        live.Now = new LiveMeeting(open.Directory, true, []);
        await ConnectAsync();

        var list = Text(await Call("list_recordings", new() { ["folder"] = "clientes" }));
        Assert.StartsWith("Recording now:", list);
        Assert.Contains("| folder: Clientes/Acme |", list);
        Assert.Equal("No recordings found.", Text(await Call("list_recordings", new() { ["folder"] = "Interno" })));
    }

    [Fact]
    public async Task Transcript_uses_the_names_given_in_the_app_and_marks_the_user()
    {
        var rec = Recording(new DateTime(2026, 10, 24, 15, 0, 0), "Kickoff",
            (0, "SPEAKER_00", "Vamos começar."), (65, "SPEAKER_01", "Eu levo o relatório até sexta."), (130, "SPEAKER_02", "Combinado."));
        rec.WriteSpeakerNames(new Dictionary<string, string> { ["SPEAKER_00"] = "Ana Souza", ["SPEAKER_01"] = "Bruno" });
        SelfSpeaker.Write(rec, "SPEAKER_01");
        File.WriteAllText(rec.PathOf(RecordingFolder.NotesFile), "trazer números");
        await ConnectAsync();

        var text = Text(await Call("get_transcript", new() { ["recording_id"] = "latest" }));
        Assert.Contains("[00:00:00] Ana Souza: Vamos começar.", text);
        Assert.Contains("[00:01:05] Bruno (the user): Eu levo o relatório até sexta.", text);
        Assert.Contains("[00:02:10] Speaker 3: Combinado.", text);
        Assert.Contains("trazer números", text);

        var stretch = Text(await Call("get_transcript", new() { ["recording_id"] = rec.Id, ["from_minute"] = 1.0, ["to_minute"] = 2.0 }));
        Assert.DoesNotContain("Vamos começar", stretch);
        Assert.Contains("relatório", stretch);
        Assert.DoesNotContain("Combinado", stretch);

        var details = Text(await Call("get_recording", new() { ["recording_id"] = rec.Id }));
        Assert.Contains("- Ana Souza:", details);
        Assert.Contains(rec.Directory, details);
    }

    [Fact]
    public async Task Notes_are_added_after_the_users_own_never_over_them()
    {
        var rec = Recording(new DateTime(2026, 10, 24, 15, 0, 0), "Kickoff", (0, "SPEAKER_00", "Vamos começar."));
        File.WriteAllText(rec.PathOf(RecordingFolder.NotesFile), "Minhas notas: ligar para a Ana");
        await ConnectAsync();
        var r = Text(await Call("add_notes", new() { ["recording_id"] = rec.Id, ["title"] = "Summary", ["text"] = "Kickoff of the project [00:00:00]." }));
        Assert.Contains("Kickoff", r);
        Text(await Call("add_notes", new() { ["recording_id"] = rec.Id, ["text"] = "Second note." }));
        var saved = File.ReadAllText(rec.PathOf(RecordingFolder.NotesFile));
        Assert.StartsWith("Minhas notas: ligar para a Ana\n\n── Summary · ", saved);
        Assert.Contains("Kickoff of the project [00:00:00].\n\n── Notes · ", saved);
        Assert.EndsWith("Second note.\n", saved);
        Assert.All(notes.Authors, a => Assert.False(string.IsNullOrEmpty(a)));
        Assert.Contains("Second note.", Text(await Call("get_recording", new() { ["recording_id"] = rec.Id })));

        Assert.True((await Call("add_notes", new() { ["recording_id"] = "live", ["text"] = "x" })).IsError); // nothing being recorded
        Assert.True((await Call("add_notes", new() { ["recording_id"] = rec.Id, ["text"] = "  " })).IsError);
        Assert.True((await Call("add_notes", new() { ["recording_id"] = rec.Id, ["text"] = new string('x', MeetingNotes.MaxText + 1) })).IsError); // too long
    }

    [Fact]
    public async Task Notes_go_to_the_meeting_being_recorded()
    {
        var started = DateTime.Now.AddMinutes(-5);
        var open = new RecordingFolder(Path.Combine(root, RecordingFolder.NewName(started)));
        Directory.CreateDirectory(open.Directory);
        open.WriteMetadata(RecordingMetadata.Start(open, started));
        live.Now = new LiveMeeting(open.Directory, true, []);
        await ConnectAsync();
        Text(await Call("add_notes", new() { ["recording_id"] = "live", ["title"] = "So far", ["text"] = "Agenda agreed." }));
        Assert.Contains("Agenda agreed.", File.ReadAllText(open.PathOf(RecordingFolder.NotesFile)));
    }

    [Fact]
    public async Task The_meeting_being_recorded_can_be_read_so_far()
    {
        Recording(new DateTime(2026, 10, 24, 15, 0, 0), "Kickoff", (0, "SPEAKER_00", "Vamos começar."));
        await ConnectAsync();
        var r = await Call("get_transcript", new() { ["recording_id"] = "live" });
        Assert.True(r.IsError); // nothing being recorded
        Assert.Contains("Kickoff", Text(await Call("get_transcript", new() { ["recording_id"] = "latest" })));

        var started = DateTime.Now.AddMinutes(-12);
        var open = new RecordingFolder(Path.Combine(root, RecordingFolder.NewName(started)));
        Directory.CreateDirectory(open.Directory);
        var meta = RecordingMetadata.Start(open, started);
        meta.Name = "Planning";
        open.WriteMetadata(meta);
        live.Now = new LiveMeeting(open.Directory, true, [new TranscriptSegment(3, 6, "Bom dia a todos."), new TranscriptSegment(70, 75, "O deploy fica para quinta.")]);

        var list = Text(await Call("list_recordings", new()));
        Assert.StartsWith("- live |", list);
        Assert.Contains("12 min so far | Planning | being recorded now: get_transcript('live') reads", list);
        Assert.Contains("Kickoff", list);
        Assert.DoesNotContain("live", Text(await Call("list_recordings", new() { ["tag"] = "Produto" })));

        var text = Text(await Call("get_transcript", new() { ["recording_id"] = "latest" }));
        Assert.Contains("being recorded now", text);
        Assert.Contains("transcribed up to [00:01:15]", text);
        Assert.Contains("[00:00:03] Bom dia a todos.", text);
        Assert.Contains("[00:01:10] O deploy fica para quinta.", text);
        var stretch = Text(await Call("get_transcript", new() { ["recording_id"] = "live", ["from_minute"] = 1.0 }));
        Assert.DoesNotContain("Bom dia", stretch);
        Assert.Contains("deploy", stretch);

        // turned off in the meeting: the lines so far stay readable, and say nothing new comes
        live.Now = live.Now with { Transcribing = false };
        var paused = Text(await Call("get_transcript", new() { ["recording_id"] = "live" }));
        Assert.Contains("turned off at [00:01:15]", paused);
        Assert.Contains("[00:01:10] O deploy fica para quinta.", paused);
    }

    [Fact]
    public async Task A_meeting_recorded_without_live_transcription_has_it_turned_on_for_the_user()
    {
        Recording(new DateTime(2026, 10, 24, 15, 0, 0), "Kickoff", (0, "SPEAKER_00", "Vamos começar."));
        var started = DateTime.Now.AddMinutes(-7);
        var open = new RecordingFolder(Path.Combine(root, RecordingFolder.NewName(started)));
        Directory.CreateDirectory(open.Directory);
        var meta = RecordingMetadata.Start(open, started);
        meta.Name = "Planning";
        open.WriteMetadata(meta);
        live.Now = new LiveMeeting(open.Directory, false, []);
        await ConnectAsync();

        // the list and 'live' say there is a meeting, that it has no live text, and what to do: ask the user
        var list = Text(await Call("list_recordings", new()));
        Assert.StartsWith("- live |", list);
        Assert.Contains("7 min so far | Planning | being recorded now, without live transcription", list);
        var r = await Call("get_transcript", new() { ["recording_id"] = "live" });
        Assert.True(r.IsError);
        var why = string.Concat(r.Content.OfType<TextContentBlock>().Select(c => c.Text));
        Assert.Contains("'Planning' is being recorded right now (7 min so far), but live transcription is off", why);
        Assert.Contains("ask them", why);
        Assert.Contains("start_live_transcription", why);
        // 'latest' still reads the newest finished meeting, with the note on top
        var latest = Text(await Call("get_transcript", new() { ["recording_id"] = "latest" }));
        Assert.Contains("live transcription is off", latest);
        Assert.Contains("Kickoff", latest);
        Assert.Contains("Vamos começar.", latest);
        Assert.Equal(0, live.Starts);

        // the user agreed
        var on = Text(await Call("start_live_transcription", new()));
        Assert.Equal(1, live.Starts);
        Assert.Contains("Live transcription of 'Planning' is on", on);
        Assert.Contains("the start of the recording (7 min so far)", on);
        Assert.Contains("(nothing transcribed yet)", Text(await Call("get_transcript", new() { ["recording_id"] = "live" })));
        Assert.Contains("already on", Text(await Call("start_live_transcription", new())));
        Assert.Equal(1, live.Starts);

        // nothing being recorded: nothing to turn on
        live.Now = null;
        Assert.True((await Call("start_live_transcription", new())).IsError);
    }

    [Fact]
    public async Task A_meeting_continued_after_a_break_reads_with_its_parts_live_and_after()
    {
        var started = DateTime.Now.AddMinutes(-40);
        var rec = Recording(started, "Planning", (3, "SPEAKER_00", "Bom dia a todos."), (60, "SPEAKER_01", "Vamos fazer uma pausa."));
        var meta = rec.ReadMetadata()!;
        meta.Stop(started.AddSeconds(65), 65, meta.AudioFiles);
        meta.BeginPart(started.AddMinutes(20), 65);
        rec.WriteMetadata(meta);
        File.WriteAllText(rec.PathOf(RecordingFolder.SpeakerNamesFile), """{"SPEAKER_00": "Ana"}""");
        await ConnectAsync();
        live.Now = new LiveMeeting(rec.Directory, true, [new TranscriptSegment(70, 74, "Voltamos: o deploy fica para quinta.")]);

        var now = Text(await Call("get_transcript", new() { ["recording_id"] = "live" }));
        Assert.Contains("this is part 2", now);
        Assert.Contains("[00:00:03] Ana: Bom dia a todos.", now);
        Assert.Contains($"--- part 2, from {started.AddMinutes(20):HH:mm} after a 19 min break, transcribed up to [00:01:14] ---", now);
        Assert.Contains("[00:01:10] Voltamos: o deploy fica para quinta.", now);

        // stopped and transcribed: one transcript, with a line where the second part starts
        live.Now = null;
        meta = rec.ReadMetadata()!;
        meta.EndPart(started.AddMinutes(21), 10, meta.AudioFiles);
        meta.TranscribeFrom = null;
        rec.WriteMetadata(meta);
        var t = rec.ReadTranscript()!;
        t.Add(70, 74, "Voltamos: o deploy fica para quinta.", "SPEAKER_00");
        rec.WriteTranscript(t);
        var after = Text(await Call("get_transcript", new() { ["recording_id"] = "latest" }));
        Assert.Contains("Paused and continued: 2 parts", after);
        Assert.Contains($"[00:01:00] Speaker 2: Vamos fazer uma pausa.\n--- part 2, from {started.AddMinutes(20):HH:mm} after a 19 min break ---\n[00:01:10] Ana: Voltamos", after.ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task A_live_draft_is_read_as_one_and_from_its_new_start()
    {
        var started = DateTime.Now.AddMinutes(-3);
        var open = new RecordingFolder(Path.Combine(root, RecordingFolder.NewName(started)));
        Directory.CreateDirectory(open.Directory);
        open.WriteMetadata(RecordingMetadata.Start(open, started));
        await ConnectAsync();
        live.Now = new LiveMeeting(open.Directory, true, [new TranscriptSegment(3, 6, "Bon dia.")], Draft: true);

        var first = Text(await Call("get_transcript", new() { ["recording_id"] = "live" }));
        Assert.Contains("This is a draft", first);
        Assert.Contains("the final version comes after the recording stops", first);
        Assert.Contains("(draft)", Text(await Call("list_recordings", new())));

        // redone in another language: what was read before is gone
        live.Now = live.Now with { Segments = [new TranscriptSegment(3, 6, "Bom dia.")] };
        var again = Text(await Call("get_transcript", new() { ["recording_id"] = "live" }));
        Assert.Contains("Bom dia.", again);
        Assert.DoesNotContain("Bon dia.", again);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(60)]
    public async Task A_draft_on_disk_is_said_to_be_one(int draftFrom)
    {
        var rec = Recording(new DateTime(2026, 10, 24, 15, 0, 0), "Kickoff", (3, "", "Antes."), (70, "", "Depois."));
        var meta = rec.ReadMetadata()!;
        meta.DraftFrom = draftFrom;
        rec.WriteMetadata(meta);
        await ConnectAsync();

        var text = Text(await Call("get_transcript", new() { ["recording_id"] = rec.Id }));

        Assert.Contains("DRAFT", text);
        Assert.Contains("The final version was not made", text);
        var mark = text.IndexOf("--- draft from here", StringComparison.Ordinal);
        if (draftFrom == 0) Assert.Equal(-1, mark);
        else Assert.InRange(mark, text.IndexOf("Antes.", StringComparison.Ordinal), text.IndexOf("Depois.", StringComparison.Ordinal));
        Assert.Contains("| draft", Text(await Call("list_recordings", new())));
        Assert.Contains("transcript: draft", Text(await Call("get_recording", new() { ["recording_id"] = rec.Id })));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(60)]
    public async Task A_search_says_which_of_what_it_found_is_a_draft(int draftFrom)
    {
        var rec = Recording(new DateTime(2026, 10, 24, 15, 0, 0), "Kickoff", (3, "", "orçamento antes"), (70, "", "orçamento depois"));
        var meta = rec.ReadMetadata()!;
        meta.DraftFrom = draftFrom;
        rec.WriteMetadata(meta);
        await ConnectAsync();

        var text = Text(await Call("search_recordings", new() { ["query"] = "orçamento", ["mode"] = "exact" }));

        Assert.Contains("[00:01:10] (draft) orçamento depois", text);
        Assert.Contains(draftFrom == 0 ? "[00:00:03] (draft) orçamento antes" : "[00:00:03] orçamento antes", text);
        Assert.Contains("(draft): not the final text", text);
    }

    [Fact]
    public async Task An_unknown_recording_is_an_error_the_model_can_read()
    {
        await ConnectAsync();
        var r = await Call("get_transcript", new() { ["recording_id"] = "nope" });
        Assert.True(r.IsError);
        Assert.Contains("list_recordings", string.Concat(r.Content.OfType<TextContentBlock>().Select(c => c.Text)));
    }

    [Fact]
    public async Task Search_by_meaning_goes_to_the_Host_and_falls_back_to_exact_text()
    {
        var rec = Recording(new DateTime(2026, 10, 24, 15, 0, 0), "Kickoff", (0, "SPEAKER_00", "o orçamento estourou"), (10, "SPEAKER_01", "outra coisa"));
        await ConnectAsync();

        semantic.Answer = q => [new SearchHit(rec.Directory, 0, 0, "o orçamento estourou", 0.8)];
        var meaning = Text(await Call("search_recordings", new() { ["query"] = "custos acima do previsto" }));
        Assert.Contains("## Kickoff", meaning);
        Assert.Contains("[00:00:00] Speaker 1: o orçamento estourou", meaning);

        semantic.Answer = null; // the Host is unreachable
        var fallback = Text(await Call("search_recordings", new() { ["query"] = "ORCAMENTO" }));
        Assert.Contains("unavailable", fallback);
        Assert.Contains("o orçamento estourou", fallback);
        Assert.DoesNotContain("outra coisa", fallback);
    }

    [Fact]
    public async Task Recordings_are_resources_to_attach()
    {
        var rec = Recording(new DateTime(2026, 10, 24, 15, 0, 0), "Kickoff", (0, "SPEAKER_00", "olá"));
        Recording(new DateTime(2026, 10, 25, 9, 0, 0), "Sem transcrição");
        var c = await ConnectAsync();

        var resources = await c.ListResourcesAsync(cancellationToken: TestContext.Current.CancellationToken);
        var only = Assert.Single(resources);
        Assert.Equal("witnix://recording/" + rec.Id, only.Uri);

        var read = await c.ReadResourceAsync(only.Uri, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Contains("Speaker 1: olá", Assert.IsType<TextResourceContents>(Assert.Single(read.Contents)).Text);
    }

    [Fact]
    public async Task Minutes_prompt_carries_the_transcript()
    {
        Recording(new DateTime(2026, 10, 24, 15, 0, 0), "Kickoff", (0, "SPEAKER_00", "decidimos usar Avalonia"));
        var c = await ConnectAsync();
        var prompt = await c.GetPromptAsync("meeting_minutes", cancellationToken: TestContext.Current.CancellationToken);
        var text = Assert.IsType<TextContentBlock>(Assert.Single(prompt.Messages).Content).Text;
        Assert.Contains("decisions", text);
        Assert.Contains("decidimos usar Avalonia", text);
    }
}
