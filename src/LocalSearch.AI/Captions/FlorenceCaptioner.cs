using System.Text.RegularExpressions;
using Florence2;
using LocalSearch.AI.Models;
using LocalSearch.Core;
using Microsoft.ML.OnnxRuntime;

namespace LocalSearch.AI.Captions;

/// <summary>
/// Florence-2-base photo descriptions on CPU (~1–3 s per image). Input is a downscaled JPEG produced by
/// the indexer, so every format the OS can decode works. One caption at a time (the model isn't reentrant).
/// </summary>
public sealed partial class FlorenceCaptioner : IImageCaptioner, IDisposable
{
    private readonly ModelManager _models;
    private readonly Func<int> _threads;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Florence2Model? _model;
    private SessionOptions? _options;

    public FlorenceCaptioner(ModelManager models, Func<int> threads)
    {
        _models = models;
        _threads = threads;
    }

    public bool IsReady => _models.IsInstalled(ModelCatalog.Florence2Base);

    public string ModelId => ModelCatalog.Florence2Base.Id;

    public async Task<string?> CaptionAsync(byte[] imageFile, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_model is null)
            {
                _options = new SessionOptions { IntraOpNumThreads = Math.Max(1, _threads()), GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
                _options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
                _model = new Florence2Model(new DirectorySource(_models.DirectoryFor(ModelId)), _options);
            }

            using var stream = new MemoryStream(imageFile, writable: false);
            var model = _model;
            var results = await Task.Run(() => model.Run(TaskTypes.DETAILED_CAPTION, [stream], string.Empty, cancellationToken), cancellationToken).ConfigureAwait(false);
            return Clean(results.FirstOrDefault()?.PureText);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>"The image shows a man sitting…" → "A man sitting…".</summary>
    internal static string? Clean(string? caption)
    {
        if (string.IsNullOrWhiteSpace(caption))
        {
            return null;
        }

        var c = Prefix().Replace(caption.Trim(), string.Empty);
        return c.Length == 0 ? null : char.ToUpperInvariant(c[0]) + c[1..];
    }

    public void Dispose()
    {
        _options?.Dispose();
        _gate.Dispose();
    }

    [GeneratedRegex(@"^(?:the |this )?(?:image|picture|photo|photograph) (?:shows|is of|depicts|features|contains)\s+|^in this (?:image|picture|photo),?\s+(?:we can see\s+)?", RegexOptions.IgnoreCase)]
    private static partial Regex Prefix();

    private sealed class DirectorySource(string dir) : IModelSource
    {
        private static string FileName(IModelSource.Model m) => m switch
        {
            IModelSource.Model.DecoderModelMerged => "decoder_model_merged.onnx",
            IModelSource.Model.EmbedTokens => "embed_tokens.onnx",
            IModelSource.Model.EncoderModel => "encoder_model.onnx",
            _ => "vision_encoder.onnx",
        };

        public bool TryGetModelPath(IModelSource.Model model, out string path)
        {
            path = Path.Combine(dir, FileName(model));
            return File.Exists(path);
        }

        public byte[] GetModelBytes(IModelSource.Model model) => File.ReadAllBytes(Path.Combine(dir, FileName(model)));
    }
}
