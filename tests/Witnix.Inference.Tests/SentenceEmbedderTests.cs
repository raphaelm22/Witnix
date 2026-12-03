using System.Text.Json.Nodes;
using Witnix.Inference.Search;

namespace Witnix.Inference.Tests;

/// The .NET MiniLM against sentence-transformers on the same texts. Local only:
/// WITNIX_MINILM = a folder with model.onnx, vocab.txt and ref.json (from sentence-transformers).
public class SentenceEmbedderTests
{
    [Fact]
    public void Matches_sentence_transformers()
    {
        var dir = Environment.GetEnvironmentVariable("WITNIX_MINILM");
        if (dir is null) Assert.Skip("set WITNIX_MINILM");
        var reference = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "ref.json")))!;
        var texts = reference["texts"]!.AsArray().Select(t => t!.GetValue<string>()).ToList();
        using var e = new SentenceEmbedder(Path.Combine(dir, "model.onnx"), Path.Combine(dir, "vocab.txt"));

        var got = e.Embed(texts);

        for (var i = 0; i < texts.Count; i++)
        {
            var expected = reference["vectors"]![i]!.AsArray().Select(x => x!.GetValue<float>()).ToArray();
            var cos = got[i].Zip(expected).Sum(p => p.First * p.Second);
            Assert.True(cos > 0.999, $"'{texts[i]}': cosine {cos}");
        }
    }
}
