using Witnix.Core.Recordings;
using Witnix.Core.Search;

namespace Witnix.Core.Tests;

public class GlobalSearchTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("tt-gsearch-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    string Make(int n, params string[] lines)
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, "recording_" + n)).FullName);
        var t = Transcript.Create("pt", 10);
        for (var i = 0; i < lines.Length; i++) t.Add(i, i + 1, lines[i]);
        rec.WriteTranscript(t);
        return rec.Directory;
    }

    static string Marked(IEnumerable<TextPart> parts) => string.Concat(parts.Select(p => p.Hit ? "[" + p.Text + "]" : p.Text));

    [Theory]
    [InlineData("A Reunião e a REUNIAO", "reuniao", "A [Reunião] e a [REUNIAO]")]
    [InlineData("A reunião de hoje", "reunião", "A [reunião] de hoje")] // accents typed as marks
    [InlineData("😀 orçamento", "orcamento", "😀 [orçamento]")]
    [InlineData("nada aqui", "xyz", "nada aqui")]
    [InlineData("nada aqui", "  ", "nada aqui")]
    public void Highlight_marks_every_occurrence_ignoring_case_and_accents(string text, string query, string expected) =>
        Assert.Equal(expected, Marked(TranscriptSearch.Highlight(text, query)));

    [Fact]
    public void A_snippet_keeps_the_term_in_sight_on_one_line()
    {
        var text = new string('a', 80) + "\no contrato\nanual " + new string('b', 200);
        var snippet = Marked(TranscriptSearch.Snippet(text, "contrato"));
        Assert.StartsWith("…", snippet);
        Assert.EndsWith("…", snippet);
        Assert.Contains("o [contrato] anual", snippet);
        Assert.True(snippet.Length < 130, snippet);
        Assert.Equal("curto [contrato]", Marked(TranscriptSearch.Snippet("curto contrato", "contrato")));
        // by meaning the words may not be there: the start of the sentence is shown
        Assert.StartsWith("aaaa", Marked(TranscriptSearch.Snippet(text, "xyz")));
    }

    [Fact]
    public void Each_recording_gives_a_few_hits_so_a_common_word_hides_no_meeting()
    {
        var first = Make(1, "sim", "sim", "sim", "sim");
        var second = Make(2, "sim");
        var hits = TranscriptSearch.Text([first, second], "sim", max: 3, perRecording: 2, TestContext.Current.CancellationToken);
        Assert.Equal([first, first, second], hits.Select(h => h.RecordingDirectory));
    }

    [Fact]
    public void A_held_corrupt_or_missing_transcript_leaves_the_others()
    {
        var held = Make(1, "contrato");
        var corrupt = Make(2, "contrato");
        File.WriteAllText(Path.Combine(corrupt, RecordingFolder.TranscriptFile), "{\"segments\": [1, {\"text\": 5}]");
        var odd = Make(3, "contrato");
        File.WriteAllText(Path.Combine(odd, RecordingFolder.TranscriptFile), "{\"segments\": \"x\"}");
        var good = Make(4, "contrato");
        using var holding = new FileStream(Path.Combine(held, RecordingFolder.TranscriptFile), FileMode.Open, FileAccess.Read, FileShare.None);

        var hits = TranscriptSearch.Text([held, corrupt, odd, Path.Combine(root, "recording_gone"), good], "contrato",
            ct: TestContext.Current.CancellationToken);

        Assert.Equal([good], hits.Select(h => h.RecordingDirectory));
    }

    [Fact]
    public void A_search_nobody_waits_for_stops()
    {
        var dir = Make(1, "contrato");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => TranscriptSearch.Text([dir], "contrato", ct: cts.Token));
    }
}
