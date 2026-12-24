using System.Collections.Concurrent;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.UI;

namespace GameLauncher;

public static class AccentColorExtractor
{
    public static readonly Color DefaultGold = Color.FromArgb(255, 231, 177, 90);
    private static readonly ConcurrentDictionary<string, Color> Cache = new(StringComparer.OrdinalIgnoreCase);

    private static Color Fallback =>
        Theming.ThemeService.Current?.EffectiveAccent ?? DefaultGold;

    public static async Task<Color> ExtractAsync(string? imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            return Fallback;

        if (Cache.TryGetValue(imagePath, out var cached))
            return cached;

        try
        {
            var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(imagePath));
            using var stream = await file.OpenAsync(FileAccessMode.Read);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var transform = new BitmapTransform
            {
                ScaledWidth = 36,
                ScaledHeight = 36,
                InterpolationMode = BitmapInterpolationMode.Linear,
            };
            var data = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Ignore,
                transform,
                ExifOrientationMode.RespectExifOrientation,
                ColorManagementMode.DoNotColorManage);

            var pixels = data.DetachPixelData();
            double weightedR = 0, weightedG = 0, weightedB = 0, totalWeight = 0;

            for (var i = 0; i + 3 < pixels.Length; i += 4)
            {
                var b = pixels[i];
                var g = pixels[i + 1];
                var r = pixels[i + 2];

                var max = Math.Max(r, Math.Max(g, b));
                var min = Math.Min(r, Math.Min(g, b));
                var brightness = max / 255.0;
                var saturation = max == 0 ? 0 : (max - min) / (double)max;

                // Favor vibrant mid-to-bright colors so dark backgrounds still produce a rich glow.
                if (brightness < 0.16 || saturation < 0.18)
                    continue;

                var weight = saturation * saturation * (0.4 + brightness);
                weightedR += r * weight;
                weightedG += g * weight;
                weightedB += b * weight;
                totalWeight += weight;
            }

            if (totalWeight < 0.5)
                return Fallback;

            var avgR = weightedR / totalWeight;
            var avgG = weightedG / totalWeight;
            var avgB = weightedB / totalWeight;

            // Boost brightness gently so the ambient glow always reads against the skin background.
            var peak = Math.Max(avgR, Math.Max(avgG, avgB));
            if (peak > 1 && peak < 210)
            {
                var scale = 215.0 / peak;
                avgR = Math.Min(255, avgR * scale);
                avgG = Math.Min(255, avgG * scale);
                avgB = Math.Min(255, avgB * scale);
            }

            var result = Color.FromArgb(255, (byte)Math.Round(avgR), (byte)Math.Round(avgG), (byte)Math.Round(avgB));
            Cache[imagePath] = result;
            return result;
        }
        catch
        {
            return Fallback;
        }
    }
}
