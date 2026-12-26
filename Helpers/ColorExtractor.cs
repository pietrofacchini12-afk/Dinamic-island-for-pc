using System;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Color = System.Windows.Media.Color;

namespace DynamicIsland.Helpers
{
    public static class ColorExtractor
    {
        /// <summary>Lifts dark covers so the color is readable on the black island.</summary>
        public static Color Brighten(Color c)
        {
            double Luma(Color x) => (0.2126 * x.R + 0.7152 * x.G + 0.0722 * x.B) / 255;
            for (int i = 0; i < 20 && Luma(c) < 0.5; i++)
                c = Color.FromRgb((byte)(c.R + (255 - c.R) * 0.12), (byte)(c.G + (255 - c.G) * 0.12), (byte)(c.B + (255 - c.B) * 0.12));
            return c;
        }

        public static Color ExtractDominantColor(BitmapSource bitmapSource)
        {
            if (bitmapSource == null) return Color.FromRgb(30, 30, 45);

            try
            {
                // Scale the WHOLE cover down to 16x16 first. The old code copied only the top-left
                // 16x16 pixels of the full-size image, so the "dominant" color came from a tiny corner.
                const int size = 16;
                BitmapSource source = bitmapSource;
                if (source.PixelWidth > 0 && source.PixelHeight > 0 &&
                    (source.PixelWidth != size || source.PixelHeight != size))
                {
                    source = new TransformedBitmap(source, new ScaleTransform(
                        (double)size / source.PixelWidth, (double)size / source.PixelHeight));
                }

                var smallBmp = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
                int width = Math.Max(1, Math.Min(size, smallBmp.PixelWidth));
                int height = Math.Max(1, Math.Min(size, smallBmp.PixelHeight));
                int stride = width * 4;
                byte[] pixels = new byte[height * stride];

                smallBmp.CopyPixels(new System.Windows.Int32Rect(0, 0, width, height), pixels, stride, 0);

                // Weighted average: vivid pixels count more than grey/black/white ones, so the island
                // picks up the cover's accent color instead of a muddy grey.
                double totalR = 0, totalG = 0, totalB = 0, totalW = 0;

                for (int i = 0; i < pixels.Length; i += 4)
                {
                    byte b = pixels[i];
                    byte g = pixels[i + 1];
                    byte r = pixels[i + 2];
                    byte a = pixels[i + 3];
                    if (a <= 128) continue;

                    int max = Math.Max(r, Math.Max(g, b));
                    int min = Math.Min(r, Math.Min(g, b));
                    double saturation = max == 0 ? 0 : (max - min) / (double)max;
                    double brightness = max / 255.0;
                    double weight = 0.15 + saturation * saturation * 4 * (brightness > 0.15 ? 1 : 0.2);

                    totalR += r * weight;
                    totalG += g * weight;
                    totalB += b * weight;
                    totalW += weight;
                }

                if (totalW <= 0) return Color.FromRgb(30, 35, 50);

                byte avgR = (byte)Math.Clamp(totalR / totalW, 20, 220);
                byte avgG = (byte)Math.Clamp(totalG / totalW, 20, 220);
                byte avgB = (byte)Math.Clamp(totalB / totalW, 20, 220);

                return Color.FromRgb(avgR, avgG, avgB);
            }
            catch
            {
                return Color.FromRgb(25, 30, 45);
            }
        }
    }
}
