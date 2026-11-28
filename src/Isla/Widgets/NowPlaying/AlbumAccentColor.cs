using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Isla.Widgets.NowPlaying;

/// <summary>
/// Extracts a vibrant, readable accent colour from album art for the collapsed
/// music beat bars, adjusting lightness so WCAG contrast against the pill
/// background is at least 4.5:1. Returns null for monochrome or missing art.
/// </summary>
public static class AlbumAccentColor
{
    private const int HueBuckets = 12;
    private const int TargetSamples = 400;
    private const double MinContrast = 4.5;
    private const double MinSaturation = 0.22;
    private const double MinLightness = 0.12;
    private const double MaxLightness = 0.90;
    private const double MinBucketWeight = 0.15;

    /// <summary>Extracts an accent colour from a WPF <see cref="BitmapSource"/>.</summary>
    public static Color? TryExtract(BitmapSource? bitmap, Color pillBackground)
    {
        if (bitmap is null || bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0)
        {
            return null;
        }

        try
        {
            BitmapSource bgra = bitmap.Format == PixelFormats.Bgra32
                ? bitmap
                : new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);

            var width = bgra.PixelWidth;
            var height = bgra.PixelHeight;
            var stride = width * 4;
            var pixels = new byte[stride * height];
            bgra.CopyPixels(pixels, stride, 0);

            return TryExtract(pixels, width * height, pillBackground);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Pure pixel-buffer overload (BGRA32) for deterministic unit testing.</summary>
    public static Color? TryExtract(ReadOnlySpan<byte> bgra32Pixels, int pixelCount, Color pillBackground)
    {
        if (pixelCount <= 0 || bgra32Pixels.Length < pixelCount * 4)
        {
            return null;
        }

        var step = Math.Max(1, pixelCount / TargetSamples);
        Span<double> weights = stackalloc double[HueBuckets];
        Span<double> sumR = stackalloc double[HueBuckets];
        Span<double> sumG = stackalloc double[HueBuckets];
        Span<double> sumB = stackalloc double[HueBuckets];

        for (var p = 0; p < pixelCount; p += step)
        {
            var offset = p * 4;
            var a = bgra32Pixels[offset + 3];
            if (a < 128)
            {
                continue;
            }

            var b = bgra32Pixels[offset];
            var g = bgra32Pixels[offset + 1];
            var r = bgra32Pixels[offset + 2];

            RgbToHsl(r, g, b, out var h, out var s, out var l);
            if (s < MinSaturation || l < MinLightness || l > MaxLightness)
            {
                continue;
            }

            var bucket = (int)(h / (360.0 / HueBuckets)) % HueBuckets;
            var weight = s * s * (1.0 - Math.Abs(2.0 * l - 1.0));
            weights[bucket] += weight;
            sumR[bucket] += r * weight;
            sumG[bucket] += g * weight;
            sumB[bucket] += b * weight;
        }

        var bestBucket = -1;
        var bestWeight = MinBucketWeight;
        for (var i = 0; i < HueBuckets; i++)
        {
            if (weights[i] > bestWeight)
            {
                bestWeight = weights[i];
                bestBucket = i;
            }
        }

        if (bestBucket < 0)
        {
            return null;
        }

        var avgR = (byte)Math.Clamp(Math.Round(sumR[bestBucket] / bestWeight), 0, 255);
        var avgG = (byte)Math.Clamp(Math.Round(sumG[bestBucket] / bestWeight), 0, 255);
        var avgB = (byte)Math.Clamp(Math.Round(sumB[bestBucket] / bestWeight), 0, 255);

        RgbToHsl(avgR, avgG, avgB, out var hue, out var sat, out var light);
        sat = Math.Clamp(Math.Max(sat, 0.45), 0.45, 0.90);

        return AdjustForContrast(hue, sat, light, pillBackground);
    }

    /// <summary>WCAG 2.1 contrast ratio between two opaque colours (1.0 to 21.0).</summary>
    public static double ContrastRatio(Color a, Color b)
    {
        var l1 = RelativeLuminance(a);
        var l2 = RelativeLuminance(b);
        var bright = Math.Max(l1, l2);
        var dark = Math.Min(l1, l2);
        return (bright + 0.05) / (dark + 0.05);
    }

    private static Color AdjustForContrast(double h, double s, double l, Color background)
    {
        var candidate = HslToColor(h, s, l);
        if (ContrastRatio(candidate, background) >= MinContrast)
        {
            return candidate;
        }

        var moveLighter = RelativeLuminance(background) <= 0.5;
        var step = moveLighter ? 0.02 : -0.02;
        var best = candidate;
        var bestContrast = ContrastRatio(candidate, background);

        for (var nextL = l + step; moveLighter ? nextL <= 0.88 : nextL >= 0.14; nextL += step)
        {
            var probe = HslToColor(h, s, nextL);
            var ratio = ContrastRatio(probe, background);
            if (ratio > bestContrast)
            {
                best = probe;
                bestContrast = ratio;
            }

            if (ratio >= MinContrast)
            {
                return probe;
            }
        }

        return best;
    }

    private static double RelativeLuminance(Color c)
    {
        static double Linear(byte channel)
        {
            var v = channel / 255.0;
            return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
    }

    private static void RgbToHsl(byte rByte, byte gByte, byte bByte, out double h, out double s, out double l)
    {
        var r = rByte / 255.0;
        var g = gByte / 255.0;
        var b = bByte / 255.0;

        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;
        l = (max + min) / 2.0;

        if (delta < 1e-6)
        {
            h = 0;
            s = 0;
            return;
        }

        s = delta / (1.0 - Math.Abs(2.0 * l - 1.0));
        if (Math.Abs(max - r) < 1e-6)
        {
            h = 60.0 * (((g - b) / delta) % 6.0);
        }
        else if (Math.Abs(max - g) < 1e-6)
        {
            h = 60.0 * (((b - r) / delta) + 2.0);
        }
        else
        {
            h = 60.0 * (((r - g) / delta) + 4.0);
        }

        if (h < 0)
        {
            h += 360.0;
        }
    }

    private static Color HslToColor(double h, double s, double l)
    {
        var c = (1.0 - Math.Abs(2.0 * l - 1.0)) * s;
        var x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        var m = l - c / 2.0;

        var (r1, g1, b1) = h switch
        {
            < 60.0 => (c, x, 0.0),
            < 120.0 => (x, c, 0.0),
            < 180.0 => (0.0, c, x),
            < 240.0 => (0.0, x, c),
            < 300.0 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };

        return Color.FromRgb(
            (byte)Math.Clamp(Math.Round((r1 + m) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round((g1 + m) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round((b1 + m) * 255.0), 0, 255));
    }
}
