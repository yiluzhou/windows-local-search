using System.Text.Json;
using LocalSearch.AI;
using LocalSearch.AI.Siglip;
using LocalSearch.AI.Text;
using LocalSearch.Core.Imaging;
using LocalSearch.Platform.Windows.Imaging;

namespace LocalSearch.Tests.AI;

/// <summary>
/// Parity with the Python reference (eng/golden/make_golden.py). Skipped when models aren't installed.
/// </summary>
public class GoldenEncoderTests
{
    private static readonly string ModelsDir = Environment.GetEnvironmentVariable("LOCALSEARCH_MODELS")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LocalSearch-dev", "models");

    private static string GoldenPath(string file) => Path.Combine(AppContext.BaseDirectory, "Golden", file);

    private static string SiglipDir => Path.Combine(ModelsDir, Siglip2.ModelId);

    private static string E5Dir => Path.Combine(ModelsDir, E5Encoder.ModelId);

    private static void RequireModels(string dir) =>
        Assert.SkipWhen(!Directory.Exists(dir), $"Model not installed at {dir}");

    [Fact]
    public void Siglip_tokenizer_matches_reference_ids()
    {
        RequireModels(SiglipDir);
        using var doc = JsonDocument.Parse(File.ReadAllText(GoldenPath("siglip2.json")));
        using var encoder = new SiglipTextEncoder(SiglipDir, "text_model_int8.onnx", 2);
        foreach (var c in doc.RootElement.GetProperty("text").EnumerateArray())
        {
            var expected = c.GetProperty("ids").EnumerateArray().Select(x => x.GetInt64()).ToArray();
            var actual = encoder.Tokenize(c.GetProperty("text").GetString()!);
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public void Siglip_text_embeddings_match_reference()
    {
        RequireModels(SiglipDir);
        using var doc = JsonDocument.Parse(File.ReadAllText(GoldenPath("siglip2.json")));
        using var encoder = new SiglipTextEncoder(SiglipDir, "text_model_int8.onnx", 4);
        foreach (var c in doc.RootElement.GetProperty("text").EnumerateArray())
        {
            var expected = c.GetProperty("emb_int8").EnumerateArray().Select(x => x.GetSingle()).ToArray();
            var actual = encoder.Encode(c.GetProperty("text").GetString()!);
            Assert.True(Vectors.Cosine(expected, actual) > 0.999f, c.GetProperty("text").GetString());
        }
    }

    [Fact]
    public async Task Siglip_image_embeddings_match_reference_with_winrt_decoding()
    {
        RequireModels(SiglipDir);
        using var doc = JsonDocument.Parse(File.ReadAllText(GoldenPath("siglip2.json")));
        using var encoder = new SiglipImageEncoder(SiglipDir, "vision_model.onnx", 4);
        var decoder = new WinRtImageDecoder();
        foreach (var c in doc.RootElement.GetProperty("images").EnumerateArray())
        {
            await using var file = File.OpenRead(GoldenPath(c.GetProperty("file").GetString()!));
            var decoded = await decoder.DecodeAsync(file, new ImageDecodeRequest(ThumbnailMaxSide: 0), TestContext.Current.CancellationToken);
            var expected = c.GetProperty("emb").EnumerateArray().Select(x => x.GetSingle()).ToArray();
            var actual = encoder.Encode(decoded.ModelInput!.Bgra);
            var cos = Vectors.Cosine(expected, actual);
            Assert.True(cos > 0.98f, $"{c.GetProperty("name").GetString()}: cos={cos}");
        }
    }

    [Fact]
    public async Task Siglip_ranks_synthetic_shapes_correctly()
    {
        RequireModels(SiglipDir);
        using var text = new SiglipTextEncoder(SiglipDir, "text_model_int8.onnx", 4);
        using var vision = new SiglipImageEncoder(SiglipDir, "vision_model.onnx", 4);
        var decoder = new WinRtImageDecoder();
        string[] names = ["red_circle", "blue_square", "green_triangle"];
        var images = new List<float[]>();
        foreach (var n in names)
        {
            await using var f = File.OpenRead(GoldenPath($"images/{n}.png"));
            var d = await decoder.DecodeAsync(f, new ImageDecodeRequest(ThumbnailMaxSide: 0), TestContext.Current.CancellationToken);
            images.Add(vision.Encode(d.ModelInput!.Bgra));
        }

        string[] prompts = ["a red circle", "a blue square", "a green triangle"];
        for (var i = 0; i < prompts.Length; i++)
        {
            var q = text.Encode(prompts[i]);
            var best = Enumerable.Range(0, images.Count).MaxBy(j => Vectors.Cosine(q, images[j]));
            Assert.Equal(i, best);
            Assert.True(Siglip2.Probability(Vectors.Cosine(q, images[i])) > 0.3f);
        }
    }

    [Fact]
    public void E5_matches_reference()
    {
        RequireModels(E5Dir);
        using var doc = JsonDocument.Parse(File.ReadAllText(GoldenPath("e5.json")));
        using var encoder = new E5Encoder(E5Dir, "model_int8.onnx", 4);
        foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            var t = c.GetProperty("text").GetString()!;
            var expectedIds = c.GetProperty("ids").EnumerateArray().Select(x => x.GetUInt32()).ToArray();
            Assert.Equal(expectedIds, encoder.Tokenize(t));
            var expected = c.GetProperty("emb").EnumerateArray().Select(x => x.GetSingle()).ToArray();
            Assert.True(Vectors.Cosine(expected, encoder.Embed(t)) > 0.999f, t);
        }
    }
}
