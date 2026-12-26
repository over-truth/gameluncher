using GameLauncher.Core.Models;

namespace GameLauncher.Core.Metadata;

/// <summary>
/// Turns a game's own executable/ico icon into a properly proportioned
/// cover (600x900) and hero (920x430), following the blurred-fill recipe
/// used by cover generators (and Jellyfin-style auto-palette art):
/// dominant-colour base, cover-scaled + heavily blurred icon as backdrop,
/// vertical darkening gradient, then the sharp icon on top — full-bleed for
/// opaque square artwork, fitted+shadowed for transparent glyph icons.
/// Used only when no online source has trustworthy art for a title.
/// </summary>
internal static class IconCoverGenerator
{
    public const int CoverWidth = 600;
    public const int CoverHeight = 900;
    public const int HeroWidth = 920;
    public const int HeroHeight = 430;

    public static bool IsGeneratedIconCover(string? path)
        => !string.IsNullOrWhiteSpace(path)
            && Path.GetFileName(path).Contains("-icon-cover", StringComparison.OrdinalIgnoreCase);

    public static bool IsGeneratedIconHero(string? path)
        => !string.IsNullOrWhiteSpace(path)
            && Path.GetFileName(path).Contains("-icon-hero", StringComparison.OrdinalIgnoreCase);

    public static bool TryGenerateForGame(
        string cacheDirectory,
        GameRecord game,
        bool wantCover,
        bool wantHero,
        out string? coverPath,
        out string? heroPath)
    {
        coverPath = null;
        heroPath = null;
        var icon = IconImage.TryExtractPixelsForGame(game);
        if (icon is null)
            return false;
        var stem = game.Id.ToString("N");
        var generated = false;
        if (wantCover)
        {
            // "-icon-cover2" marks the v2 composition; the substring check in
            // IsGeneratedIconCover still matches it, and the fallback phase
            // regenerates v1 files (without the 2) once.
            var destination = Path.Combine(cacheDirectory, stem + "-icon-cover2.png");
            if (GeneratePortrait(icon, destination))
            {
                coverPath = destination;
                generated = true;
            }
        }

        if (wantHero)
        {
            var destination = Path.Combine(cacheDirectory, stem + "-icon-hero2.png");
            if (GenerateLandscape(icon, destination))
            {
                heroPath = destination;
                generated = true;
            }
        }

        return generated;
    }

    public static bool GeneratePortrait(RgbaImage icon, string destination)
        => Generate(icon, destination, CoverWidth, CoverHeight, maxGlyphWidth: 470, maxGlyphHeight: 520);

    public static bool GenerateLandscape(RgbaImage icon, string destination)
        => Generate(icon, destination, HeroWidth, HeroHeight, maxGlyphWidth: 560, maxGlyphHeight: 300);

    private static bool Generate(RgbaImage icon, string destination, int canvasWidth, int canvasHeight, int maxGlyphWidth, int maxGlyphHeight)
    {
        if (icon.Width <= 0 || icon.Height <= 0 || icon.Rgba.Length < icon.Width * icon.Height * 4)
            return false;
        var premultiplied = ToPremultiplied(icon);

        // Base canvas: dominant colour, luminance-normalised so the backdrop
        // reads as a deliberate wash instead of a muddy average grey.
        var (baseR, baseG, baseB) = NormalizeLuminance(DominantColor(icon));
        var canvas = new byte[canvasWidth * canvasHeight * 4];
        for (var index = 0; index < canvas.Length; index += 4)
        {
            canvas[index] = baseR;
            canvas[index + 1] = baseG;
            canvas[index + 2] = baseB;
            canvas[index + 3] = 255;
        }

        // Backdrop: icon cover-scaled at half strength, then blurred via a
        // tiny downscale + box blur + upscale round-trip (the cheap,
        // reliably smooth way to get a large-radius blur).
        var backdrop = ResizeCover(premultiplied, icon.Width, icon.Height, canvasWidth, canvasHeight);
        Composite(canvas, canvasWidth, canvasHeight, backdrop, canvasWidth, canvasHeight, 0, 0, alphaScale: 0.55);
        var smallWidth = 120;
        var smallHeight = Math.Max(1, (int)Math.Round(120.0 * canvasHeight / canvasWidth));
        var small = Resize(canvas, canvasWidth, canvasHeight, smallWidth, smallHeight);
        small = BoxBlur(BoxBlur(small, smallWidth, smallHeight, radius: 2), smallWidth, smallHeight, radius: 2);
        canvas = Resize(small, smallWidth, smallHeight, canvasWidth, canvasHeight);

        // Vertical gradient: lighter at top, darker at bottom, so the
        // subject reads as lit key art rather than a flat wash.
        for (var y = 0; y < canvasHeight; y++)
        {
            var factor = 0.88 + (0.55 - 0.88) * (canvasHeight <= 1 ? 0 : (double)y / (canvasHeight - 1));
            var row = y * canvasWidth * 4;
            for (var x = 0; x < canvasWidth; x++)
            {
                var index = row + x * 4;
                canvas[index] = (byte)(canvas[index] * factor);
                canvas[index + 1] = (byte)(canvas[index + 1] * factor);
                canvas[index + 2] = (byte)(canvas[index + 2] * factor);
            }
        }

        var bounds = ComputeAlphaBounds(icon);
        var isArtwork = bounds is not null
            && bounds.Value.Coverage >= 0.90
            && bounds.Value.Width >= icon.Width * 0.7
            && bounds.Value.Aspect is >= 0.7 and <= 1.4;

        if (isArtwork && bounds is not null)
        {
            // Opaque square-ish art (most modern 256px icons): present it at
            // full bleed on the long axis, blurred backdrop fills the rest.
            if (canvasHeight >= canvasWidth)
            {
                var fgH = Math.Max(1, (int)Math.Round(icon.Height * (double)canvasWidth / icon.Width));
                if (fgH <= canvasHeight)
                {
                    var foreground = Resize(premultiplied, icon.Width, icon.Height, canvasWidth, fgH);
                    Composite(canvas, canvasWidth, canvasHeight, foreground, canvasWidth, fgH, 0, (canvasHeight - fgH) / 2, alphaScale: 1.0);
                }
                else
                {
                    var foreground = ResizeCover(premultiplied, icon.Width, icon.Height, canvasWidth, canvasHeight);
                    Composite(canvas, canvasWidth, canvasHeight, foreground, canvasWidth, canvasHeight, 0, 0, alphaScale: 1.0);
                }
            }
            else
            {
                var fgW = Math.Max(1, (int)Math.Round(icon.Width * (double)canvasHeight / icon.Height));
                if (fgW <= canvasWidth)
                {
                    var foreground = Resize(premultiplied, icon.Width, icon.Height, fgW, canvasHeight);
                    Composite(canvas, canvasWidth, canvasHeight, foreground, fgW, canvasHeight, (canvasWidth - fgW) / 2, 0, alphaScale: 1.0);
                }
                else
                {
                    var foreground = ResizeCover(premultiplied, icon.Width, icon.Height, canvasWidth, canvasHeight);
                    Composite(canvas, canvasWidth, canvasHeight, foreground, canvasWidth, canvasHeight, 0, 0, alphaScale: 1.0);
                }
            }
        }
        else
        {
            // Glyph/logo icon with transparency: fit the visible bounds into
            // the glyph box, center them, and ground it with a soft shadow.
            var bbox = bounds ?? new AlphaBounds(0, 0, icon.Width, icon.Height, 1, 1);
            var scale = Math.Min(maxGlyphWidth / (double)Math.Max(1, bbox.Width), maxGlyphHeight / (double)Math.Max(1, bbox.Height));
            var fgW = Math.Max(1, (int)Math.Round(icon.Width * scale));
            var fgH = Math.Max(1, (int)Math.Round(icon.Height * scale));
            var foreground = Resize(premultiplied, icon.Width, icon.Height, fgW, fgH);
            var bboxScaledW = Math.Max(1, (int)Math.Round(bbox.Width * scale));
            var bboxScaledH = Math.Max(1, (int)Math.Round(bbox.Height * scale));
            var posX = (canvasWidth - bboxScaledW) / 2 - (int)Math.Round(bbox.X * scale);
            var posY = (canvasHeight - bboxScaledH) / 2 - (int)Math.Round(bbox.Y * scale);

            var shadow = BuildShadow(foreground, fgW, fgH);
            Composite(canvas, canvasWidth, canvasHeight, shadow, fgW, fgH, posX, posY + Math.Max(6, fgH / 40), alphaScale: 0.42);
            Composite(canvas, canvasWidth, canvasHeight, foreground, fgW, fgH, posX, posY, alphaScale: 1.0);
        }

        return IconImage.TryWritePngRgba(destination, canvasWidth, canvasHeight, canvas);
    }

    private readonly record struct AlphaBounds(int X, int Y, int Width, int Height, double Coverage, double Aspect);

    private static AlphaBounds? ComputeAlphaBounds(RgbaImage icon)
    {
        var minX = icon.Width;
        var minY = icon.Height;
        var maxX = -1;
        var maxY = -1;
        var visible = 0;
        for (var y = 0; y < icon.Height; y++)
        {
            for (var x = 0; x < icon.Width; x++)
            {
                if (icon.Rgba[(y * icon.Width + x) * 4 + 3] <= 16)
                    continue;
                visible++;
                if (x < minX) minX = x;
                if (y < minY) minY = y;
                if (x > maxX) maxX = x;
                if (y > maxY) maxY = y;
            }
        }

        if (maxX < 0)
            return null;
        var width = maxX - minX + 1;
        var height = maxY - minY + 1;
        return new AlphaBounds(minX, minY, width, height, (double)visible / (width * height), (double)width / height);
    }

    private static byte[] BuildShadow(byte[] foregroundPremultiplied, int width, int height)
    {
        var silhouette = new byte[width * height * 4];
        for (var index = 0; index + 3 < silhouette.Length; index += 4)
            silhouette[index + 3] = foregroundPremultiplied[index + 3];
        // Blur cheaply at quarter size, then scale back up.
        var quarterW = Math.Max(1, width / 4);
        var quarterH = Math.Max(1, height / 4);
        var small = Resize(silhouette, width, height, quarterW, quarterH);
        small = BoxBlur(small, quarterW, quarterH, radius: 2);
        return Resize(small, quarterW, quarterH, width, height);
    }

    private static (byte R, byte G, byte B) DominantColor(RgbaImage icon)
    {
        var buckets = new Dictionary<int, (long Count, long R, long G, long B)>();
        for (var index = 0; index + 3 < icon.Rgba.Length; index += 4)
        {
            if (icon.Rgba[index + 3] < 128)
                continue;
            var r = icon.Rgba[index];
            var g = icon.Rgba[index + 1];
            var b = icon.Rgba[index + 2];
            var key = ((r >> 4) << 8) | ((g >> 4) << 4) | (b >> 4);
            var current = buckets.GetValueOrDefault(key);
            buckets[key] = (current.Count + 1, current.R + r, current.G + g, current.B + b);
        }

        (byte R, byte G, byte B)? best = null;
        var bestScore = -1.0;
        foreach (var bucket in buckets.Values)
        {
            if (bucket.Count == 0)
                continue;
            var r = (byte)(bucket.R / bucket.Count);
            var g = (byte)(bucket.G / bucket.Count);
            var b = (byte)(bucket.B / bucket.Count);
            var max = Math.Max(r, Math.Max(g, b));
            var min = Math.Min(r, Math.Min(g, b));
            var saturation = max == 0 ? 0 : (double)(max - min) / max;
            var score = bucket.Count * (0.55 + 0.45 * saturation);
            if (score > bestScore)
            {
                bestScore = score;
                best = (r, g, b);
            }
        }

        return best ?? AverageColor(icon);
    }

    private static (byte R, byte G, byte B) NormalizeLuminance((byte R, byte G, byte B) color)
    {
        var luminance = 0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B;
        if (luminance < 1)
            luminance = 1;
        var factor = luminance < 18
            ? Math.Min(2.2, 18 / luminance)
            : luminance > 110 ? 110 / luminance : 1.0;
        return (
            (byte)Math.Clamp(color.R * factor, 0, 255),
            (byte)Math.Clamp(color.G * factor, 0, 255),
            (byte)Math.Clamp(color.B * factor, 0, 255));
    }

    private static (byte R, byte G, byte B) AverageColor(RgbaImage icon)
    {
        long red = 0, green = 0, blue = 0, count = 0;
        for (var index = 0; index + 3 < icon.Rgba.Length; index += 4)
        {
            if (icon.Rgba[index + 3] < 128)
                continue;
            red += icon.Rgba[index];
            green += icon.Rgba[index + 1];
            blue += icon.Rgba[index + 2];
            count++;
        }

        if (count == 0)
            return (58, 58, 66);
        return ((byte)(red / count), (byte)(green / count), (byte)(blue / count));
    }

    /// <summary>Separable box blur with edge clamping, over all 4 premultiplied channels.</summary>
    private static byte[] BoxBlur(byte[] source, int width, int height, int radius)
    {
        if (radius <= 0 || width <= 0 || height <= 0)
            return (byte[])source.Clone();
        var window = 2 * radius + 1;

        var horizontal = new byte[source.Length];
        for (var y = 0; y < height; y++)
        {
            var row = y * width * 4;
            long s0 = 0, s1 = 0, s2 = 0, s3 = 0;
            for (var i = -radius; i <= radius; i++)
            {
                var x = Math.Clamp(i, 0, width - 1);
                var index = row + x * 4;
                s0 += source[index];
                s1 += source[index + 1];
                s2 += source[index + 2];
                s3 += source[index + 3];
            }

            for (var x = 0; x < width; x++)
            {
                var index = row + x * 4;
                horizontal[index] = (byte)(s0 / window);
                horizontal[index + 1] = (byte)(s1 / window);
                horizontal[index + 2] = (byte)(s2 / window);
                horizontal[index + 3] = (byte)(s3 / window);
                var subtractX = Math.Clamp(x - radius, 0, width - 1);
                var addX = Math.Clamp(x + radius + 1, 0, width - 1);
                s0 += source[row + addX * 4] - source[row + subtractX * 4];
                s1 += source[row + addX * 4 + 1] - source[row + subtractX * 4 + 1];
                s2 += source[row + addX * 4 + 2] - source[row + subtractX * 4 + 2];
                s3 += source[row + addX * 4 + 3] - source[row + subtractX * 4 + 3];
            }
        }

        var result = new byte[source.Length];
        for (var x = 0; x < width; x++)
        {
            long s0 = 0, s1 = 0, s2 = 0, s3 = 0;
            for (var i = -radius; i <= radius; i++)
            {
                var y = Math.Clamp(i, 0, height - 1);
                var index = (y * width + x) * 4;
                s0 += horizontal[index];
                s1 += horizontal[index + 1];
                s2 += horizontal[index + 2];
                s3 += horizontal[index + 3];
            }

            for (var y = 0; y < height; y++)
            {
                var index = (y * width + x) * 4;
                result[index] = (byte)(s0 / window);
                result[index + 1] = (byte)(s1 / window);
                result[index + 2] = (byte)(s2 / window);
                result[index + 3] = (byte)(s3 / window);
                var subtractY = Math.Clamp(y - radius, 0, height - 1);
                var addY = Math.Clamp(y + radius + 1, 0, height - 1);
                s0 += horizontal[(addY * width + x) * 4] - horizontal[(subtractY * width + x) * 4];
                s1 += horizontal[(addY * width + x) * 4 + 1] - horizontal[(subtractY * width + x) * 4 + 1];
                s2 += horizontal[(addY * width + x) * 4 + 2] - horizontal[(subtractY * width + x) * 4 + 2];
                s3 += horizontal[(addY * width + x) * 4 + 3] - horizontal[(subtractY * width + x) * 4 + 3];
            }
        }

        return result;
    }

    /// <summary>Straight RGBA → premultiplied RGBA for correct alpha blending while resizing.</summary>
    private static byte[] ToPremultiplied(RgbaImage icon)
    {
        var result = new byte[icon.Rgba.Length];
        for (var index = 0; index + 3 < icon.Rgba.Length; index += 4)
        {
            var alpha = icon.Rgba[index + 3];
            if (alpha == 255)
            {
                result[index] = icon.Rgba[index];
                result[index + 1] = icon.Rgba[index + 1];
                result[index + 2] = icon.Rgba[index + 2];
                result[index + 3] = 255;
            }
            else if (alpha > 0)
            {
                result[index] = (byte)(icon.Rgba[index] * alpha / 255);
                result[index + 1] = (byte)(icon.Rgba[index + 1] * alpha / 255);
                result[index + 2] = (byte)(icon.Rgba[index + 2] * alpha / 255);
                result[index + 3] = alpha;
            }
        }

        return result;
    }

    /// <summary>Scales so the source covers the target, center-cropping the overflow.</summary>
    private static byte[] ResizeCover(byte[] source, int sourceW, int sourceH, int targetW, int targetH)
    {
        var scale = Math.Max((double)targetW / sourceW, (double)targetH / sourceH);
        var scaledW = Math.Max(targetW, (int)Math.Round(sourceW * scale));
        var scaledH = Math.Max(targetH, (int)Math.Round(sourceH * scale));
        var scaled = Resize(source, sourceW, sourceH, scaledW, scaledH);
        var offsetX = (scaledW - targetW) / 2;
        var offsetY = (scaledH - targetH) / 2;
        var result = new byte[targetW * targetH * 4];
        for (var y = 0; y < targetH; y++)
        {
            var sourceRow = ((y + offsetY) * scaledW + offsetX) * 4;
            var targetRow = y * targetW * 4;
            Array.Copy(scaled, sourceRow, result, targetRow, targetW * 4);
        }

        return result;
    }

    private static byte[] Resize(byte[] source, int sourceW, int sourceH, int targetW, int targetH)
    {
        if (sourceW == targetW && sourceH == targetH)
            return (byte[])source.Clone();
        var result = new byte[targetW * targetH * 4];
        for (var y = 0; y < targetH; y++)
        {
            var sourceY = Math.Clamp((y + 0.5) * sourceH / targetH - 0.5, 0, sourceH - 1);
            var y0 = (int)Math.Floor(sourceY);
            var y1 = Math.Min(sourceH - 1, y0 + 1);
            var fractionY = sourceY - y0;
            for (var x = 0; x < targetW; x++)
            {
                var sourceX = Math.Clamp((x + 0.5) * sourceW / targetW - 0.5, 0, sourceW - 1);
                var x0 = (int)Math.Floor(sourceX);
                var x1 = Math.Min(sourceW - 1, x0 + 1);
                var fractionX = sourceX - x0;
                var target = (y * targetW + x) * 4;
                for (var channel = 0; channel < 4; channel++)
                {
                    var top = source[(y0 * sourceW + x0) * 4 + channel] * (1 - fractionX)
                        + source[(y0 * sourceW + x1) * 4 + channel] * fractionX;
                    var bottom = source[(y1 * sourceW + x0) * 4 + channel] * (1 - fractionX)
                        + source[(y1 * sourceW + x1) * 4 + channel] * fractionX;
                    result[target + channel] = (byte)Math.Round(top * (1 - fractionY) + bottom * fractionY);
                }
            }
        }

        return result;
    }

    /// <summary>Alpha-composites premultiplied source over the (opaque) canvas at an offset.</summary>
    private static void Composite(
        byte[] canvas, int canvasW, int canvasHeight,
        byte[] sourcePremultiplied, int sourceW, int sourceH,
        int offsetX, int offsetY, double alphaScale)
    {
        for (var y = 0; y < sourceH; y++)
        {
            var canvasY = offsetY + y;
            if (canvasY < 0 || canvasY >= canvasHeight)
                continue;
            for (var x = 0; x < sourceW; x++)
            {
                var canvasX = offsetX + x;
                if (canvasX < 0 || canvasX >= canvasW)
                    continue;
                var sourceIndex = (y * sourceW + x) * 4;
                var alpha = sourcePremultiplied[sourceIndex + 3] * alphaScale / 255.0;
                if (alpha <= 0.003)
                    continue;
                var target = (canvasY * canvasW + canvasX) * 4;
                for (var channel = 0; channel < 3; channel++)
                {
                    canvas[target + channel] = (byte)Math.Round(
                        sourcePremultiplied[sourceIndex + channel] * alphaScale
                        + canvas[target + channel] * (1 - alpha));
                }
            }
        }
    }
}
