using LocalSearch.Core.Imaging;
using LocalSearch.Core.Query;

namespace LocalSearch.Core;

/// <summary>Image↔text joint embedding model (SigLIP2). Implementations must be thread-safe.</summary>
public interface IImageEmbedder
{
    bool IsReady { get; }

    string ModelId { get; }

    int Dim { get; }

    float[][] EmbedImages(IReadOnlyList<byte[]> bgraModelInputs);

    float[] EmbedText(string text);

    /// <summary>Calibrated probability that a text matches an image given their cosine similarity.</summary>
    float Probability(float cosine);

    /// <summary>The model's text↔image logit for a cosine similarity (for zero-shot classification).</summary>
    float Logit(float cosine);
}

/// <summary>Sentence embedding model for document chunks (multilingual-e5).</summary>
public interface ITextEmbedder
{
    bool IsReady { get; }

    string ModelId { get; }

    int Dim { get; }

    float[][] EmbedPassages(IReadOnlyList<string> texts);

    float[] EmbedQuery(string text);
}

public sealed record OcrResult(string Text, string Language);

public interface IOcrEngine
{
    bool IsReady { get; }

    Task<OcrResult?> RecognizeAsync(PixelBuffer image, CancellationToken cancellationToken);
}

/// <summary>Renders PDF pages to pixels (for thumbnails and OCR of scanned pages).</summary>
public interface IPdfRenderer
{
    Task<int> PageCountAsync(byte[] pdf, CancellationToken cancellationToken);

    Task<PixelBuffer?> RenderPageAsync(byte[] pdf, int pageIndex, int maxSide, CancellationToken cancellationToken);
}

/// <summary>OS shell thumbnails for videos, Office documents and other formats.</summary>
public interface IShellThumbnailProvider
{
    Task<PixelBuffer?> GetThumbnailAsync(string path, int size, CancellationToken cancellationToken);
}

public interface IImageCaptioner
{
    bool IsReady { get; }

    string ModelId { get; }

    Task<string?> CaptionAsync(byte[] imageFile, CancellationToken cancellationToken);
}

/// <summary>Optional LLM-based query understanding: turns a request into a refined plan.</summary>
public interface IQueryPlanner
{
    bool IsReady { get; }

    Task<QueryPlan?> RefineAsync(string query, QueryPlan rulePlan, CancellationToken ct);
}
