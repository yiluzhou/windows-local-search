using LocalSearch.AI.Models;
using LocalSearch.AI.Siglip;
using LocalSearch.AI.Text;
using LocalSearch.Core;

namespace LocalSearch.AI;

/// <summary>Lazily loads SigLIP2 when its model pack is installed. Thread-safe (ORT sessions are).</summary>
public sealed class SiglipEmbedder : IImageEmbedder, IDisposable
{
    private readonly ModelManager _models;
    private readonly Func<int> _threads;
    private readonly Lock _gate = new();
    private SiglipImageEncoder? _vision;
    private SiglipTextEncoder? _text;

    public SiglipEmbedder(ModelManager models, Func<int> threads)
    {
        _models = models;
        _threads = threads;
    }

    public bool IsReady => _models.IsInstalled(ModelCatalog.Siglip2);

    public string ModelId => ModelCatalog.Siglip2.Id;

    public int Dim => Siglip2.Dim;

    public float[][] EmbedImages(IReadOnlyList<byte[]> bgraModelInputs) => Vision().EncodeBatch(bgraModelInputs);

    public float[] EmbedText(string text) => Text().Encode(text);

    public float Probability(float cosine) => Siglip2.Probability(cosine);

    public float Logit(float cosine) => Siglip2.Logit(cosine);

    private SiglipImageEncoder Vision()
    {
        lock (_gate)
        {
            return _vision ??= new SiglipImageEncoder(_models.DirectoryFor(ModelId), "vision_model.onnx", _threads());
        }
    }

    private SiglipTextEncoder Text()
    {
        lock (_gate)
        {
            return _text ??= new SiglipTextEncoder(_models.DirectoryFor(ModelId), "text_model_int8.onnx", 2);
        }
    }

    /// <summary>Releases sessions (e.g. after the CPU budget changed) so they are recreated.</summary>
    public void Reset()
    {
        SiglipImageEncoder? old;
        lock (_gate)
        {
            old = _vision;
            _vision = null;
        }

        // A batch may still be running on the old session: dispose it later, never under a caller.
        if (old is not null)
        {
            _ = Task.Delay(TimeSpan.FromMinutes(2)).ContinueWith(_ => old.Dispose(), TaskScheduler.Default);
        }
    }

    public void Dispose()
    {
        _vision?.Dispose();
        _text?.Dispose();
    }
}

public sealed class E5Embedder : ITextEmbedder, IDisposable
{
    private readonly ModelManager _models;
    private readonly Func<int> _threads;
    private readonly Lock _gate = new();
    private E5Encoder? _encoder;
    private E5Encoder? _queryEncoder;

    public E5Embedder(ModelManager models, Func<int> threads)
    {
        _models = models;
        _threads = threads;
    }

    public bool IsReady => _models.IsInstalled(ModelCatalog.E5Small);

    public string ModelId => ModelCatalog.E5Small.Id;

    public int Dim => E5Encoder.Dim;

    public float[][] EmbedPassages(IReadOnlyList<string> texts)
    {
        E5Encoder enc;
        lock (_gate)
        {
            enc = _encoder ??= new E5Encoder(_models.DirectoryFor(ModelId), "model_int8.onnx", _threads());
        }

        return enc.EmbedBatch(texts);
    }

    public float[] EmbedQuery(string text)
    {
        E5Encoder enc;
        lock (_gate)
        {
            // Separate small session so interactive queries never wait behind indexing batches.
            enc = _queryEncoder ??= new E5Encoder(_models.DirectoryFor(ModelId), "model_int8.onnx", 2);
        }

        return enc.Embed("query: " + text);
    }

    public void Dispose()
    {
        _encoder?.Dispose();
        _queryEncoder?.Dispose();
    }
}
