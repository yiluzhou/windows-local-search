namespace LocalSearch.Core.Imaging;

/// <summary>
/// Separable triangle-filter (antialiased bilinear) resampling of BGRA8 pixels, equivalent to
/// PIL's BILINEAR filter: when shrinking, the filter support widens with the scale factor.
/// </summary>
public static class Resampler
{
    public static PixelBuffer Resize(PixelBuffer src, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(src);
        if (src.Width == width && src.Height == height)
        {
            return src;
        }

        var horizontal = Pass(src.Bgra, src.Width, src.Height, width, horizontalPass: true);
        var vertical = Pass(horizontal, width, src.Height, height, horizontalPass: false);
        return new PixelBuffer(width, height, vertical);
    }

    private static byte[] Pass(byte[] input, int inW, int inH, int outSize, bool horizontalPass)
    {
        var inSize = horizontalPass ? inW : inH;
        var outW = horizontalPass ? outSize : inW;
        var outH = horizontalPass ? inH : outSize;
        var output = new byte[outW * outH * 4];
        var scale = (double)inSize / outSize;
        var support = Math.Max(1.0, scale);
        var weights = new double[(int)Math.Ceiling(support * 2) + 2];

        for (var o = 0; o < outSize; o++)
        {
            var center = (o + 0.5) * scale;
            var start = Math.Max(0, (int)Math.Floor(center - support));
            var end = Math.Min(inSize, (int)Math.Ceiling(center + support));
            var count = end - start;
            var total = 0.0;
            for (var i = 0; i < count; i++)
            {
                var w = Math.Max(0.0, 1.0 - Math.Abs((start + i + 0.5 - center) / support));
                weights[i] = w;
                total += w;
            }

            if (total <= 0)
            {
                continue;
            }

            var other = horizontalPass ? inH : inW;
            for (var line = 0; line < other; line++)
            {
                double b = 0, g = 0, r = 0;
                for (var i = 0; i < count; i++)
                {
                    var idx = horizontalPass ? (line * inW + start + i) * 4 : ((start + i) * inW + line) * 4;
                    var w = weights[i];
                    b += input[idx] * w;
                    g += input[idx + 1] * w;
                    r += input[idx + 2] * w;
                }

                var dst = horizontalPass ? (line * outW + o) * 4 : (o * outW + line) * 4;
                output[dst] = Clamp(b / total);
                output[dst + 1] = Clamp(g / total);
                output[dst + 2] = Clamp(r / total);
                output[dst + 3] = 255;
            }
        }

        return output;
    }

    private static byte Clamp(double v) => (byte)Math.Clamp((int)Math.Round(v), 0, 255);
}
