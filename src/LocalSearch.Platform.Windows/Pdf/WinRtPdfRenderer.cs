using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using LocalSearch.Core;
using LocalSearch.Core.Imaging;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace LocalSearch.Platform.Windows.Pdf;

/// <summary>PDF page rendering with the built-in Windows PDF engine (Windows.Data.Pdf).</summary>
public sealed class WinRtPdfRenderer : IPdfRenderer
{
    public async Task<int> PageCountAsync(byte[] pdf, CancellationToken cancellationToken)
    {
        var (doc, stream) = await LoadAsync(pdf, cancellationToken).ConfigureAwait(false);
        using (stream)
        {
            return doc is null ? 0 : (int)doc.PageCount;
        }
    }

    public async Task<PixelBuffer?> RenderPageAsync(byte[] pdf, int pageIndex, int maxSide, CancellationToken cancellationToken)
    {
        var (doc, stream) = await LoadAsync(pdf, cancellationToken).ConfigureAwait(false);
        using var keepAlive = stream;
        if (doc is null || pageIndex < 0 || pageIndex >= doc.PageCount)
        {
            return null;
        }

        using var page = doc.GetPage((uint)pageIndex);
        var size = page.Size;
        var scale = maxSide / Math.Max(size.Width, size.Height);
        var options = new PdfPageRenderOptions
        {
            DestinationWidth = (uint)Math.Max(1, Math.Round(size.Width * scale)),
            DestinationHeight = (uint)Math.Max(1, Math.Round(size.Height * scale)),
            BackgroundColor = global::Windows.UI.Color.FromArgb(255, 255, 255, 255),
        };
        using var output = new InMemoryRandomAccessStream();
        await page.RenderToStreamAsync(output, options).AsTask(cancellationToken).ConfigureAwait(false);
        output.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(output).AsTask(cancellationToken).ConfigureAwait(false);
        var provider = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, new BitmapTransform(),
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage).AsTask(cancellationToken).ConfigureAwait(false);
        return new PixelBuffer((int)decoder.PixelWidth, (int)decoder.PixelHeight, provider.DetachPixelData());
    }

    private static async Task<(PdfDocument? Doc, InMemoryRandomAccessStream Stream)> LoadAsync(byte[] pdf, CancellationToken cancellationToken)
    {
        var ras = new InMemoryRandomAccessStream();
        try
        {
            await ras.WriteAsync(pdf.AsBuffer()).AsTask(cancellationToken).ConfigureAwait(false);
            ras.Seek(0);
            return (await PdfDocument.LoadFromStreamAsync(ras).AsTask(cancellationToken).ConfigureAwait(false), ras);
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or UnauthorizedAccessException)
        {
            return (null, ras); // encrypted or damaged
        }
    }
}
