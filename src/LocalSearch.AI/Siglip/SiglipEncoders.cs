using LocalSearch.AI.Onnx;
using LocalSearch.AI.Text;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace LocalSearch.AI.Siglip;

/// <summary>Constants for google/siglip2-base-patch16-224 (values read from the original checkpoint).</summary>
public static class Siglip2
{
    public const string ModelId = "siglip2-base-p16-224";
    public const int ImageSize = 224;
    public const int Dim = 768;
    public const int TextLength = 64;
    public const float LogitScale = 4.7244534f; // exp() applied at scoring time
    public const float LogitBias = -16.771725f;

    private static readonly float ScaleExp = MathF.Exp(LogitScale);

    /// <summary>Calibrated text↔image match probability from a cosine similarity.</summary>
    public static float Probability(float cosine) => 1f / (1f + MathF.Exp(-Logit(cosine)));

    public static float Logit(float cosine) => ScaleExp * cosine + LogitBias;
}

/// <summary>Encodes text queries into the SigLIP2 joint embedding space (lower-cased, padded to 64 tokens).</summary>
public sealed class SiglipTextEncoder : IDisposable
{
    private readonly HfTokenizer _tokenizer;
    private readonly InferenceSession _session;

    public SiglipTextEncoder(string modelDir, string modelFile = "text_model.onnx", int threads = 4)
    {
        _tokenizer = new HfTokenizer(Path.Combine(modelDir, "tokenizer.json"));
        _session = OnnxSessions.Create(Path.Combine(modelDir, modelFile), threads);
    }

    public long[] Tokenize(string text)
    {
        var ids = _tokenizer.Encode(text.ToLowerInvariant());
        var result = new long[Siglip2.TextLength]; // pad id = 0
        for (var i = 0; i < Math.Min(ids.Length, Siglip2.TextLength); i++)
        {
            result[i] = ids[i];
        }

        return result;
    }

    public float[] Encode(string text)
    {
        var ids = Tokenize(text);
        var input = new DenseTensor<long>(ids, [1, Siglip2.TextLength]);
        using var results = _session.Run([NamedOnnxValue.CreateFromTensor("input_ids", input)], ["pooler_output"]);
        var output = results[0].AsEnumerable<float>().ToArray();
        Vectors.NormalizeInPlace(output);
        return output;
    }

    public void Dispose()
    {
        _session.Dispose();
        _tokenizer.Dispose();
    }
}

/// <summary>
/// Encodes images (already resized to 224×224) into the SigLIP2 space. Input pixels are BGRA8 rows
/// (the native WinRT/WIC layout); normalization is (x/255 - 0.5)/0.5 per channel in RGB order.
/// </summary>
public sealed class SiglipImageEncoder : IDisposable
{
    private readonly InferenceSession _session;

    public SiglipImageEncoder(string modelDir, string modelFile = "vision_model.onnx", int threads = 4)
    {
        _session = OnnxSessions.Create(Path.Combine(modelDir, modelFile), threads);
    }

    public float[] Encode(ReadOnlySpan<byte> bgra224) => EncodeBatch([bgra224.ToArray()])[0];

    public float[][] EncodeBatch(IReadOnlyList<byte[]> bgraImages)
    {
        ArgumentNullException.ThrowIfNull(bgraImages);
        const int s = Siglip2.ImageSize;
        const int plane = s * s;
        var n = bgraImages.Count;
        var data = new float[n * 3 * plane];
        for (var b = 0; b < n; b++)
        {
            var px = bgraImages[b];
            if (px.Length != plane * 4)
            {
                throw new ArgumentException($"Expected {plane * 4} BGRA bytes, got {px.Length}.", nameof(bgraImages));
            }

            var baseOffset = b * 3 * plane;
            for (var i = 0; i < plane; i++)
            {
                var o = i * 4;
                data[baseOffset + i] = px[o + 2] / 127.5f - 1f;              // R
                data[baseOffset + plane + i] = px[o + 1] / 127.5f - 1f;      // G
                data[baseOffset + 2 * plane + i] = px[o] / 127.5f - 1f;      // B
            }
        }

        var tensor = new DenseTensor<float>(data, [n, 3, s, s]);
        using var results = _session.Run([NamedOnnxValue.CreateFromTensor("pixel_values", tensor)], ["pooler_output"]);
        var flat = results[0].AsTensor<float>();
        var output = new float[n][];
        for (var b = 0; b < n; b++)
        {
            var v = new float[Siglip2.Dim];
            for (var d = 0; d < Siglip2.Dim; d++)
            {
                v[d] = flat[b, d];
            }

            Vectors.NormalizeInPlace(v);
            output[b] = v;
        }

        return output;
    }

    public void Dispose() => _session.Dispose();
}
