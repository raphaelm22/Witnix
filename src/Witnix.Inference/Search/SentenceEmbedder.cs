using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.ML.Tokenizers;

namespace Witnix.Inference.Search;

/// Sentence embeddings for semantic search with all-MiniLM-L6-v2 (what the Python app uses
/// through sentence-transformers): BERT word pieces, the ONNX model on the CPU, mean pooling
/// over the attention mask, then L2 normalization. 384 values per text.
public sealed class SentenceEmbedder : IDisposable
{
    public const string ModelId = "dotnet:all-MiniLM-L6-v2";
    const int MaxTokens = 256; // sentence-transformers' max_seq_length for this model
    const int Batch = 32;

    readonly InferenceSession session;
    readonly BertTokenizer tokenizer;
    readonly bool hasTokenTypes;

    public SentenceEmbedder(string modelPath, string vocabPath)
    {
        session = new InferenceSession(modelPath, new SessionOptions { IntraOpNumThreads = Math.Max(1, Environment.ProcessorCount / 2) });
        // uncased BERT lowercases and also strips accents
        tokenizer = BertTokenizer.Create(vocabPath, new BertOptions { LowerCaseBeforeTokenization = true, RemoveNonSpacingMarks = true });
        hasTokenTypes = session.InputMetadata.ContainsKey("token_type_ids");
    }

    public float[][] Embed(IReadOnlyList<string> texts)
    {
        var result = new float[texts.Count][];
        for (var b0 = 0; b0 < texts.Count; b0 += Batch)
        {
            var n = Math.Min(Batch, texts.Count - b0);
            var ids = new List<int>[n];
            for (var i = 0; i < n; i++)
            {
                var encoded = tokenizer.EncodeToIds(texts[b0 + i], MaxTokens, out _, out _).ToList();
                ids[i] = encoded;
            }
            var len = ids.Max(x => x.Count);
            var inputIds = new DenseTensor<long>([n, len]);
            var mask = new DenseTensor<long>([n, len]);
            var types = new DenseTensor<long>([n, len]);
            for (var i = 0; i < n; i++)
                for (var t = 0; t < ids[i].Count; t++)
                {
                    inputIds[i, t] = ids[i][t];
                    mask[i, t] = 1;
                }
            var inputs = new List<NamedOnnxValue>
            {
                NamedOnnxValue.CreateFromTensor("input_ids", inputIds),
                NamedOnnxValue.CreateFromTensor("attention_mask", mask),
            };
            if (hasTokenTypes) inputs.Add(NamedOnnxValue.CreateFromTensor("token_type_ids", types));
            using var output = session.Run(inputs);
            var hidden = output.First().AsTensor<float>(); // last_hidden_state [n, len, 384]
            var dim = hidden.Dimensions[2];
            for (var i = 0; i < n; i++)
            {
                var v = new float[dim];
                var count = ids[i].Count;
                for (var t = 0; t < count; t++)
                    for (var d = 0; d < dim; d++) v[d] += hidden[i, t, d];
                double norm = 0;
                for (var d = 0; d < dim; d++)
                {
                    v[d] /= count;
                    norm += v[d] * v[d];
                }
                norm = Math.Sqrt(norm);
                if (norm > 0)
                    for (var d = 0; d < dim; d++) v[d] = (float)(v[d] / norm);
                result[b0 + i] = v;
            }
        }
        return result;
    }

    public void Dispose() => session.Dispose();
}
