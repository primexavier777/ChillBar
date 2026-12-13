using System;
using Color = System.Windows.Media.Color;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WinIslandNative.Services;

/// <summary>
/// Native C# port of WinIsland's colorExtractor.js:
/// 16x16 pixel sampling, skips near-black/near-white, weights by saturation (1 + s * 2),
/// boosts saturation by 1.4x, and ensures minimum perceived brightness of 100.
/// </summary>
public static class ColorExtractor
{
    public static Color ExtractDominantColor(BitmapSource? source)
    {
        if (source == null || source.PixelWidth <= 0 || source.PixelHeight <= 0)
            return Colors.White;

        try
        {
            const int sampleSize = 16;
            double scaleX = (double)sampleSize / source.PixelWidth;
            double scaleY = (double)sampleSize / source.PixelHeight;
            var scaled = new TransformedBitmap(source, new ScaleTransform(scaleX, scaleY));
            var formatted = new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);

            int width = formatted.PixelWidth;
            int height = formatted.PixelHeight;
            int stride = width * 4;
            byte[] pixels = new byte[height * stride];
            formatted.CopyPixels(pixels, stride, 0);

            double rSum = 0, gSum = 0, bSum = 0, totalWeight = 0;

            for (int i = 0; i < pixels.Length; i += 4)
            {
                byte b = pixels[i];
                byte g = pixels[i + 1];
                byte r = pixels[i + 2];
                byte a = pixels[i + 3];

                if (a < 128) continue;

                double brightness = (r + g + b) / 3.0;
                if (brightness < 30 || brightness > 240) continue;

                int max = Math.Max(r, Math.Max(g, b));
                int min = Math.Min(r, Math.Min(g, b));
                double saturation = max == 0 ? 0 : (double)(max - min) / max;
                double weight = 1.0 + saturation * 2.0;

                rSum += r * weight;
                gSum += g * weight;
                bSum += b * weight;
                totalWeight += weight;
            }

            if (totalWeight <= 0)
                return Colors.White;

            int avgR = (int)Math.Round(rSum / totalWeight);
            int avgG = (int)Math.Round(gSum / totalWeight);
            int avgB = (int)Math.Round(bSum / totalWeight);

            (avgR, avgG, avgB) = BoostSaturation(avgR, avgG, avgB, 1.4);
            (avgR, avgG, avgB) = EnsureMinBrightness(avgR, avgG, avgB, 100);

            return Color.FromRgb((byte)avgR, (byte)avgG, (byte)avgB);
        }
        catch
        {
            return Colors.White;
        }
    }

    private static (int r, int g, int b) BoostSaturation(int r, int g, int b, double factor)
    {
        int max = Math.Max(r, Math.Max(g, b));
        int min = Math.Min(r, Math.Min(g, b));
        if (max == min) return (r, g, b);

        double mid = (max + min) / 2.0;
        return (
            ClampByte(mid + (r - mid) * factor),
            ClampByte(mid + (g - mid) * factor),
            ClampByte(mid + (b - mid) * factor)
        );
    }

    private static (int r, int g, int b) EnsureMinBrightness(int r, int g, int b, double minBrightness)
    {
        double perceived = 0.299 * r + 0.587 * g + 0.114 * b;
        if (perceived >= minBrightness) return (r, g, b);

        double scale = minBrightness / Math.Max(perceived, 1.0);
        int nr = ClampByte(r * scale);
        int ng = ClampByte(g * scale);
        int nb = ClampByte(b * scale);

        // If a channel clamped at 255, lift remaining channels to guarantee visibility on dark glass
        double after = 0.299 * nr + 0.587 * ng + 0.114 * nb;
        if (after < minBrightness)
        {
            double boost = (minBrightness - after) / 0.85;
            nr = ClampByte(nr + boost);
            ng = ClampByte(ng + boost);
            nb = ClampByte(nb + boost);
        }

        return (nr, ng, nb);
    }

    private static int ClampByte(double val) => (int)Math.Round(Math.Clamp(val, 0, 255));
}
