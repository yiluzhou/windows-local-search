using System.Runtime.InteropServices.WindowsRuntime;
using LocalSearch.Core.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace LocalSearch.Platform.Windows.Imaging;

/// <summary>
/// Image decoding via Windows Imaging Component (WinRT BitmapDecoder): JPEG/PNG/GIF/TIFF/BMP/ICO/WebP,
/// plus HEIC/RAW when the OS codecs are installed. Decodes from a .NET stream so long paths work.
/// JPEG decodes are DCT-scaled, so small outputs from huge photos are cheap.
/// </summary>
public sealed class WinRtImageDecoder : IImageDecoder
{
    public async Task<DecodedImage> DecodeAsync(Stream input, ImageDecodeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(request);

        using var ras = new InMemoryRandomAccessStream();
        await CopyToRandomAccessStreamAsync(input, ras, cancellationToken).ConfigureAwait(false);
        ras.Seek(0);

        var decoder = await BitmapDecoder.CreateAsync(ras).AsTask(cancellationToken).ConfigureAwait(false);
        var ow = (int)decoder.OrientedPixelWidth;
        var oh = (int)decoder.OrientedPixelHeight;
        if (ow <= 0 || oh <= 0)
        {
            throw new InvalidDataException("Image has no pixels.");
        }

        // One WIC decode to an intermediate size (JPEGs are DCT-scaled, so this is cheap), then
        // derive the thumbnail and the model input with a managed antialiased resize.
        byte[]? jpeg = null;
        int tw = 0, th = 0;
        PixelBuffer? model = null;
        var needed = Math.Max(request.ThumbnailMaxSide, request.ModelInputSize > 0 ? request.ModelInputSize * 2 : 0);
        if (needed > 0)
        {
            var (iw, ih) = Fit(ow, oh, needed);
            var intermediate = await GetPixelsAsync(decoder, iw, ih, cancellationToken).ConfigureAwait(false);
            if (request.ThumbnailMaxSide > 0)
            {
                (tw, th) = Fit(ow, oh, request.ThumbnailMaxSide);
                var thumb = Resampler.Resize(intermediate, tw, th);
                jpeg = await EncodeJpegAsync(thumb, request.JpegQuality, cancellationToken).ConfigureAwait(false);
            }

            if (request.ModelInputSize > 0)
            {
                model = Resampler.Resize(intermediate, request.ModelInputSize, request.ModelInputSize);
            }
        }

        PixelBuffer? ocr = null;
        if (request.OcrMaxSide > 0)
        {
            var (w, h) = Fit(ow, oh, request.OcrMaxSide);
            ocr = await GetPixelsAsync(decoder, w, h, cancellationToken).ConfigureAwait(false);
        }

        return new DecodedImage(ow, oh, jpeg, tw, th, model, ocr);
    }

    /// <summary>Re-encodes BGRA pixels to JPEG.</summary>
    public static async Task<byte[]> EncodeJpegAsync(PixelBuffer pixels, double quality, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        using var outStream = new InMemoryRandomAccessStream();
        var props = new BitmapPropertySet
        {
            { "ImageQuality", new BitmapTypedValue(quality, global::Windows.Foundation.PropertyType.Single) },
        };
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, outStream, props).AsTask(cancellationToken).ConfigureAwait(false);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)pixels.Width, (uint)pixels.Height, 96, 96, pixels.Bgra);
        await encoder.FlushAsync().AsTask(cancellationToken).ConfigureAwait(false);
        var bytes = new byte[outStream.Size];
        outStream.Seek(0);
        await outStream.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None).AsTask(cancellationToken).ConfigureAwait(false);
        return bytes;
    }

    internal static (int W, int H) Fit(int w, int h, int maxSide)
    {
        if (w <= maxSide && h <= maxSide)
        {
            return (w, h);
        }

        var scale = (double)maxSide / Math.Max(w, h);
        return (Math.Max(1, (int)Math.Round(w * scale)), Math.Max(1, (int)Math.Round(h * scale)));
    }

    private static async Task<PixelBuffer> GetPixelsAsync(BitmapDecoder decoder, int orientedWidth, int orientedHeight, CancellationToken cancellationToken)
    {
        // BitmapTransform scales in the un-oriented coordinate space, then applies EXIF rotation.
        var swapped = decoder.OrientedPixelWidth != decoder.PixelWidth && decoder.PixelWidth == decoder.OrientedPixelHeight
            && decoder.OrientedPixelWidth != decoder.OrientedPixelHeight;
        var transform = new BitmapTransform
        {
            ScaledWidth = (uint)(swapped ? orientedHeight : orientedWidth),
            ScaledHeight = (uint)(swapped ? orientedWidth : orientedHeight),
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        var provider = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied,
            transform,
            ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.ColorManageToSRgb).AsTask(cancellationToken).ConfigureAwait(false);
        var bgra = provider.DetachPixelData();
        // Composite premultiplied alpha onto white so transparent PNGs look like they do in a viewer.
        for (var i = 0; i < bgra.Length; i += 4)
        {
            var inv = 255 - bgra[i + 3];
            if (inv == 0)
            {
                continue;
            }

            bgra[i] = (byte)Math.Min(255, bgra[i] + inv);
            bgra[i + 1] = (byte)Math.Min(255, bgra[i + 1] + inv);
            bgra[i + 2] = (byte)Math.Min(255, bgra[i + 2] + inv);
            bgra[i + 3] = 255;
        }

        return new PixelBuffer(orientedWidth, orientedHeight, bgra);
    }

    private static async Task CopyToRandomAccessStreamAsync(Stream source, InMemoryRandomAccessStream target, CancellationToken cancellationToken)
    {
        var buffer = new byte[256 * 1024];
        using var writer = target.GetOutputStreamAt(0);
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            await writer.WriteAsync(buffer.AsBuffer(0, read)).AsTask(cancellationToken).ConfigureAwait(false);
        }

        await writer.FlushAsync().AsTask(cancellationToken).ConfigureAwait(false);
    }
}
