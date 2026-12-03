using LocalSearch.AI.Onnx;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace LocalSearch.AI.Text;

/// <summary>
/// multilingual-e5-small sentence embeddings (384-d, mean pooled, L2 normalized).
/// Callers must prefix inputs with "query: " or "passage: ".
/// </summary>
public sealed class E5Encoder : IDisposable
{
    public const string ModelId = "multilingual-e5-small";
    public const int Dim = 384;
    public const int MaxTokens = 512;

    private readonly HfTokenizer _tokenizer;
    private readonly InferenceSession _session;

    public E5Encoder(string modelDir, string modelFile = "model_int8.onnx", int threads = 4)
    {
        _tokenizer = new HfTokenizer(Path.Combine(modelDir, "tokenizer.json"));
        _session = OnnxSessions.Create(Path.Combine(modelDir, modelFile), threads);
    }

    public uint[] Tokenize(string text)
    {
        var ids = _tokenizer.Encode(text);
        if (ids.Length <= MaxTokens)
        {
            return ids;
        }

        // Keep the leading tokens and the final </s>.
        var trimmed = ids[..MaxTokens];
        trimmed[^1] = ids[^1];
        return trimmed;
    }

    public float[] Embed(string text) => EmbedBatch([text])[0];

    public float[][] EmbedBatch(IReadOnlyList<string> texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        var tokenized = texts.Select(Tokenize).ToArray();
        var n = tokenized.Length;
        var len = tokenized.Max(t => t.Length);
        var ids = new long[n * len];
        var mask = new long[n * len];
        var types = new long[n * len];
        for (var b = 0; b < n; b++)
        {
            var t = tokenized[b];
            for (var i = 0; i < t.Length; i++)
            {
                ids[b * len + i] = t[i];
                mask[b * len + i] = 1;
            }
            // Padding id for XLM-R is 1.
            for (var i = t.Length; i < len; i++)
            {
                ids[b * len + i] = 1;
            }
        }

        using var results = _session.Run(
            [
                NamedOnnxValue.CreateFromTensor("input_ids", new DenseTensor<long>(ids, [n, len])),
                NamedOnnxValue.CreateFromTensor("attention_mask", new DenseTensor<long>(mask, [n, len])),
                NamedOnnxValue.CreateFromTensor("token_type_ids", new DenseTensor<long>(types, [n, len])),
            ],
            ["last_hidden_state"]);
        var hidden = results[0].AsTensor<float>();
        var output = new float[n][];
        for (var b = 0; b < n; b++)
        {
            var v = new float[Dim];
            var count = tokenized[b].Length;
            for (var i = 0; i < count; i++)
            {
                for (var d = 0; d < Dim; d++)
                {
                    v[d] += hidden[b, i, d];
                }
            }

            for (var d = 0; d < Dim; d++)
            {
                v[d] /= count;
            }

            Vectors.NormalizeInPlace(v);
            output[b] = v;
        }

        return output;
    }

    public void Dispose()
    {
        _session.Dispose();
        _tokenizer.Dispose();
    }
}
