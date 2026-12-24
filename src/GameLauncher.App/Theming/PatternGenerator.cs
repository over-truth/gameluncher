using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.UI;

namespace GameLauncher.Theming;

/// <summary>
/// Generates each skin's full-frame background motif (1024x576, stretched to
/// fill) into a WriteableBitmap. Motifs are drawn at very low alpha over the
/// solid skin background, so they read as texture rather than imagery.
/// Deterministic placement (seeded PRNG) keeps a skin stable between visits.
/// </summary>
public static class PatternGenerator
{
    private const int Width = 1024;
    private const int Height = 576;

    public static SoftwareBitmap Generate(string motif, Color accent, Color ink)
    {
        var pixels = new byte[Width * Height * 4];
        var rng = new XorShift(0x9E3779B9u);

        void BlendPixel(int x, int y, Color fg)
        {
            if (x < 0 || y < 0 || x >= Width || y >= Height || fg.A == 0)
                return;
            var i = (y * Width + x) * 4;
            var dstA = pixels[i + 3];
            if (dstA == 0)
            {
                pixels[i] = fg.B;
                pixels[i + 1] = fg.G;
                pixels[i + 2] = fg.R;
                pixels[i + 3] = fg.A;
                return;
            }

            var t = fg.A / 255.0;
            var inv = 1.0 - t;
            pixels[i] = (byte)(fg.B * t + pixels[i] * inv);
            pixels[i + 1] = (byte)(fg.G * t + pixels[i + 1] * inv);
            pixels[i + 2] = (byte)(fg.R * t + pixels[i + 2] * inv);
            pixels[i + 3] = (byte)Math.Min(255, fg.A + dstA * inv);
        }

        void Dot(int cx, int cy, int radius, Color color)
        {
            for (var y = cy - radius; y <= cy + radius; y++)
            for (var x = cx - radius; x <= cx + radius; x++)
            {
                var dx = x - cx;
                var dy = y - cy;
                if (dx * dx + dy * dy <= radius * radius)
                    BlendPixel(x, y, color);
            }
        }

        void Ellipse(int cx, int cy, int rx, int ry, Color color)
        {
            for (var y = cy - ry; y <= cy + ry; y++)
            for (var x = cx - rx; x <= cx + rx; x++)
            {
                var nx = (x - cx) / (double)Math.Max(1, rx);
                var ny = (y - cy) / (double)Math.Max(1, ry);
                if (nx * nx + ny * ny <= 1.0)
                    BlendPixel(x, y, color);
            }
        }

        switch (motif)
        {
            case "dust":
            {
                var step = 46;
                for (var row = 0; row * step < Height; row++)
                {
                    var offset = row % 2 == 0 ? 0 : step / 2;
                    for (var col = -1; col * step < Width; col++)
                        Dot(col * step + offset, row * step, 2, ColorUtil.WithAlpha(accent, 58));
                }

                for (var k = 0; k < 260; k++)
                    BlendPixel(rng.NextInt(Width), rng.NextInt(Height), ColorUtil.WithAlpha(ink, 30));
                break;
            }
            case "grid":
            {
                var step = 96;
                var line = ColorUtil.WithAlpha(accent, 30);
                for (var x = 0; x < Width; x += step)
                for (var y = 0; y < Height; y++)
                {
                    BlendPixel(x, y, line);
                    BlendPixel(x + 1, y, line);
                }

                for (var y = 0; y < Height; y += step)
                for (var x = 0; x < Width; x++)
                {
                    BlendPixel(x, y, line);
                    BlendPixel(x, y + 1, line);
                }

                for (var y = 0; y < Height; y += step)
                for (var x = 0; x < Width; x += step)
                    Dot(x, y, 3, ColorUtil.WithAlpha(accent, 58));
                break;
            }
            case "waves":
            {
                for (var row = 20; row < Height; row += 44)
                {
                    var phase = row * 0.11;
                    var main = ColorUtil.WithAlpha(accent, 42);
                    var echo = ColorUtil.WithAlpha(accent, 22);
                    for (var x = 0; x < Width; x++)
                    {
                        var y = row + (int)Math.Round(Math.Sin(x * 0.018 + phase) * 7);
                        BlendPixel(x, y, main);
                        BlendPixel(x, y + 1, main);
                        BlendPixel(x, y + 9, echo);
                    }
                }

                break;
            }
            case "petals":
            {
                for (var k = 0; k < 85; k++)
                {
                    var cx = rng.NextInt(Width);
                    var cy = rng.NextInt(Height);
                    var rx = rng.NextInt(16) + 8;
                    var ry = rx / 2 + 3;
                    Ellipse(cx, cy, rx, ry, ColorUtil.WithAlpha(accent, (byte)rng.NextInt(44, 80)));
                }

                for (var k = 0; k < 160; k++)
                    Dot(rng.NextInt(Width), rng.NextInt(Height), 1, ColorUtil.WithAlpha(ink, 34));
                break;
            }
            case "stars":
            {
                for (var k = 0; k < 520; k++)
                {
                    var cx = rng.NextInt(Width);
                    var cy = rng.NextInt(Height);
                    var roll = rng.NextInt(100);
                    var color = ColorUtil.WithAlpha(roll < 70 ? accent : ink, (byte)rng.NextInt(55, 140));
                    Dot(cx, cy, roll > 93 ? 3 : rng.NextInt(2) + 1, color);
                    if (roll > 96)
                    {
                        var spark = ColorUtil.WithAlpha(accent, 120);
                        for (var d = -6; d <= 6; d++)
                        {
                            BlendPixel(cx + d, cy, spark);
                            BlendPixel(cx, cy + d, spark);
                        }
                    }
                }

                for (var k = 0; k < 26; k++)
                    Ellipse(rng.NextInt(Width), rng.NextInt(Height), rng.NextInt(60) + 30, rng.NextInt(24) + 12,
                        ColorUtil.WithAlpha(accent, 18));
                break;
            }
            case "grain":
            {
                for (var y = 0; y < Height; y++)
                for (var x = 0; x < Width; x++)
                {
                    var hash = (uint)(x * 374761393 + y * 668265263);
                    hash = (hash ^ (hash >> 13)) * 1274126177;
                    var alpha = (byte)((hash >> 24) % 20);
                    if (alpha > 0)
                        BlendPixel(x, y, ColorUtil.WithAlpha(ink, alpha));
                }

                break;
            }
        }

        return SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8, Width, Height);
    }

    private struct XorShift(uint seed)
    {
        private uint _state = seed;

        public int NextInt(int maxExclusive)
        {
            _state ^= _state << 13;
            _state ^= _state >> 17;
            _state ^= _state << 5;
            return (int)(_state % (uint)maxExclusive);
        }

        public int NextInt(int minInclusive, int maxExclusive) =>
            minInclusive + NextInt(maxExclusive - minInclusive);
    }
}
