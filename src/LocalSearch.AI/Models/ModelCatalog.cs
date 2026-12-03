namespace LocalSearch.AI.Models;

public sealed record ModelFile(string Name, string Url, string Sha256, long Size);

public enum ModelPurpose
{
    ImageSearch,
    DocumentSearch,
    Captions,
    QueryPlanner,
}

/// <summary>A downloadable model pack. Versioned: a new <see cref="Id"/> is a different model, never swapped silently.</summary>
public sealed record ModelPack(
    string Id,
    ModelPurpose Purpose,
    string Name,
    string Description,
    string License,
    string Source,
    IReadOnlyList<ModelFile> Files)
{
    public long TotalBytes => Files.Sum(f => f.Size);
}

/// <summary>The pinned model manifest (URLs at fixed revisions + SHA-256 of every file).</summary>
public static class ModelCatalog
{
    private const string SiglipRepo = "https://huggingface.co/onnx-community/siglip2-base-patch16-224-ONNX/resolve/ba1f3b0843f24bc5417d38e19c37b287d719b2f4/";
    private const string E5Repo = "https://huggingface.co/Xenova/multilingual-e5-small/resolve/761b726dd34fb83930e26aab4e9ac3899aa1fa78/";

    public static readonly ModelPack Siglip2 = new(
        "siglip2-base-p16-224",
        ModelPurpose.ImageSearch,
        "Image understanding (SigLIP 2)",
        "Lets you find photos by describing them, find similar pictures, and spots images that contain text.",
        "Apache-2.0",
        "google/siglip2-base-patch16-224 (ONNX export by onnx-community)",
        [
            new ModelFile("vision_model.onnx", SiglipRepo + "onnx/vision_model.onnx", "c0573e3f4140c3a7c4e9cc5912bd6b26a033b46a6a8e8af26cbea262b163bcad", 371_807_752),
            new ModelFile("text_model_int8.onnx", SiglipRepo + "onnx/text_model_int8.onnx", "3a0603d3a00c05a80a6ded4743c16aaac7b1e62cdcc7e362e7ce418659b96400", 283_438_275),
            new ModelFile("tokenizer.json", SiglipRepo + "tokenizer.json", "cb9140fae3ac5122c972d37adf83e1248471a38147ad76f8215c8872c6fd8322", 34_363_039),
        ]);

    public static readonly ModelPack E5Small = new(
        "multilingual-e5-small",
        ModelPurpose.DocumentSearch,
        "Document understanding (multilingual E5)",
        "Finds documents by meaning, even when they don't contain your exact words. English, Chinese and 90+ other languages.",
        "MIT",
        "intfloat/multilingual-e5-small (ONNX export by Xenova)",
        [
            new ModelFile("model_int8.onnx", E5Repo + "onnx/model_int8.onnx", "4d24e2bc01a447951524466ef533e52944bf48509e6552810bcee1a2711cb02c", 118_054_593),
            new ModelFile("tokenizer.json", E5Repo + "tokenizer.json", "0b44a9d7b51c3c62626640cda0e2c2f70fdacdc25bbbd68038369d14ebdf4c39", 17_082_730),
        ]);

    private const string FlorenceRepo = "https://huggingface.co/onnx-community/Florence-2-base/resolve/d59e079711c57174f29265539fb4cc9f0f335916/onnx/";

    public static readonly ModelPack Florence2Base = new(
        "florence-2-base",
        ModelPurpose.Captions,
        "Photo descriptions (Florence-2)",
        "Writes a short description of every photo so complex searches (who, what, where) match better. Runs when your PC is idle.",
        "MIT",
        "microsoft/Florence-2-base (ONNX export by onnx-community)",
        [
            new ModelFile("vision_encoder.onnx", FlorenceRepo + "vision_encoder.onnx", "2c7464fce495ea43b415b48afe7dbe84a9ebbe0cfe3c31fdd81c6dd66b39ff75", 366_591_558),
            new ModelFile("encoder_model.onnx", FlorenceRepo + "encoder_model.onnx", "b155b5a0e56a4244c62060751bb1b70dfe481015d0dbfa6d19b1912d9e58da0d", 173_380_723),
            new ModelFile("decoder_model_merged.onnx", FlorenceRepo + "decoder_model_merged.onnx", "6d6e1266d7f94f5d4ec9cc07d9c1f7b3e47049c9b0de7bbe82a91e62dfd152af", 388_421_910),
            new ModelFile("embed_tokens.onnx", FlorenceRepo + "embed_tokens.onnx", "fec0fd20276af861afb6a23a11544bf1378c05e2a41001b610cc281e244c4b20", 157_560_107),
        ]);

    public static IReadOnlyList<ModelPack> All { get; private set; } = [Siglip2, E5Small, Florence2Base];

    /// <summary>Registers additional packs (captioner, LLM) defined elsewhere.</summary>
    public static void Register(ModelPack pack)
    {
        if (All.All(p => p.Id != pack.Id))
        {
            All = [.. All, pack];
        }
    }

    public static ModelPack? Find(string id) => All.FirstOrDefault(p => p.Id == id);
}
