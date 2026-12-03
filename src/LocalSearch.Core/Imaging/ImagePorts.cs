namespace LocalSearch.Core.Imaging;

/// <summary>Raw decoded pixels in BGRA8 order (alpha already composited onto white).</summary>
public sealed record PixelBuffer(int Width, int Height, byte[] Bgra);

/// <summary>Everything the indexer needs from one decode of an image file.</summary>
public sealed record DecodedImage(
    int OriginalWidth,
    int OriginalHeight,
    byte[]? ThumbnailJpeg,
    int ThumbnailWidth,
    int ThumbnailHeight,
    PixelBuffer? ModelInput,
    PixelBuffer? OcrInput);

public sealed record ImageDecodeRequest(
    int ThumbnailMaxSide = 320,
    int ModelInputSize = 224,
    int OcrMaxSide = 0,
    double JpegQuality = 0.82);

/// <summary>Decodes images (any format the OS supports) from a stream, applying EXIF orientation.</summary>
public interface IImageDecoder
{
    Task<DecodedImage> DecodeAsync(Stream input, ImageDecodeRequest request, CancellationToken cancellationToken);
}
