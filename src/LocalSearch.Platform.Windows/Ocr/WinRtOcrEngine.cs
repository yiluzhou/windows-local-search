using System.Runtime.InteropServices.WindowsRuntime;
using LocalSearch.Core;
using LocalSearch.Core.Imaging;
using LocalSearch.Core.Text;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace LocalSearch.Platform.Windows.Ocr;

/// <summary>
/// Built-in Windows OCR (CPU, no download). Uses the user's profile language plus Simplified/Traditional
/// Chinese when those OCR packs are installed, keeping the Chinese result when it finds CJK text.
/// </summary>
public sealed class WinRtOcrEngine : IOcrEngine
{
    private readonly OcrEngine? _primary;
    private readonly OcrEngine? _chinese;

    public WinRtOcrEngine()
    {
        try
        {
            _primary = OcrEngine.TryCreateFromUserProfileLanguages()
                ?? OcrEngine.AvailableRecognizerLanguages.Select(OcrEngine.TryCreateFromLanguage).FirstOrDefault(e => e is not null);
            var zh = OcrEngine.AvailableRecognizerLanguages.FirstOrDefault(l => l.LanguageTag.StartsWith("zh", StringComparison.OrdinalIgnoreCase));
            if (zh is not null && _primary?.RecognizerLanguage.LanguageTag.StartsWith("zh", StringComparison.OrdinalIgnoreCase) != true)
            {
                _chinese = OcrEngine.TryCreateFromLanguage(new Language(zh.LanguageTag));
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or TypeLoadException or PlatformNotSupportedException)
        {
            _primary = null;
        }
    }

    public bool IsReady => _primary is not null;

    public IReadOnlyList<string> Languages =>
        new[] { _primary?.RecognizerLanguage.LanguageTag, _chinese?.RecognizerLanguage.LanguageTag }.OfType<string>().ToArray();

    public async Task<LocalSearch.Core.OcrResult?> RecognizeAsync(PixelBuffer image, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (_primary is null)
        {
            return null;
        }

        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(image.Bgra.AsBuffer(), BitmapPixelFormat.Bgra8, image.Width, image.Height, BitmapAlphaMode.Premultiplied);
        var primary = await _primary.RecognizeAsync(bitmap).AsTask(cancellationToken).ConfigureAwait(false);
        var text = Join(primary);
        var language = _primary.RecognizerLanguage.LanguageTag;
        if (_chinese is not null)
        {
            var zh = await _chinese.RecognizeAsync(bitmap).AsTask(cancellationToken).ConfigureAwait(false);
            var zhText = Join(zh);
            if (zhText.Count(TextNormalizer.IsCjk) >= 4)
            {
                text = zhText;
                language = _chinese.RecognizerLanguage.LanguageTag;
            }
        }

        return string.IsNullOrWhiteSpace(text) ? null : new LocalSearch.Core.OcrResult(text, language);
    }

    private static string Join(global::Windows.Media.Ocr.OcrResult r) => string.Join('\n', r.Lines.Select(l => l.Text));
}
