using Windows.UI;

namespace GameLauncher.Theming;

/// <summary>Small, allocation-free color helpers used to derive skin tokens.</summary>
public static class ColorUtil
{
    public static Color? ParseHex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
            return null;
        var text = hex.Trim().TrimStart('#');
        if (text.Length == 6 && int.TryParse(text, System.Globalization.NumberStyles.HexNumber, null, out var rgb))
            return Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        if (text.Length == 8 && int.TryParse(text, System.Globalization.NumberStyles.HexNumber, null, out var argb))
            return Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
        return null;
    }

    public static string ToHex(Color color) =>
        $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";

    public static Color WithAlpha(Color color, byte alpha) =>
        Color.FromArgb(alpha, color.R, color.G, color.B);

    public static byte AlphaOf(double opacity) =>
        (byte)Math.Round(Math.Clamp(opacity, 0.0, 1.0) * 255.0);

    public static Color Blend(Color from, Color to, double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        return Color.FromArgb(
            from.A,
            (byte)Math.Round(from.R + (to.R - from.R) * t),
            (byte)Math.Round(from.G + (to.G - from.G) * t),
            (byte)Math.Round(from.B + (to.B - from.B) * t));
    }

    /// <summary>Additive lighten (+) / darken (-) that preserves hue better than blending to white/black.</summary>
    public static Color Shift(Color color, int delta) =>
        Color.FromArgb(color.A,
            (byte)Math.Clamp(color.R + delta, 0, 255),
            (byte)Math.Clamp(color.G + delta, 0, 255),
            (byte)Math.Clamp(color.B + delta, 0, 255));

    public static double RelativeLuminance(Color color)
    {
        static double Channel(byte value)
        {
            var v = value / 255.0;
            return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }

    public static double ContrastRatio(Color first, Color second)
    {
        var l1 = RelativeLuminance(first);
        var l2 = RelativeLuminance(second);
        var lighter = Math.Max(l1, l2);
        var darker = Math.Min(l1, l2);
        return (lighter + 0.05) / (darker + 0.05);
    }

    /// <summary>Warm near-black or white, whichever reads better on top of the accent.</summary>
    public static Color OnAccentFor(Color accent)
    {
        var dark = Color.FromArgb(255, 26, 18, 6);
        var light = Color.FromArgb(255, 255, 255, 255);
        return ContrastRatio(dark, accent) >= ContrastRatio(light, accent) ? dark : light;
    }

    /// <summary>
    /// Brings an arbitrary accent (extracted from artwork, hand-picked, or from an
    /// imported pack) into the luminance window where text remains legible in BOTH
    /// directions: dark text on the accent AND the accent as text on the skin
    /// background. Hue is preserved; only HSL lightness (and extreme saturation)
    /// is adjusted. Dark skins target relative luminance 0.34 (both directions
    /// roughly 6-7:1); light skins target 0.135 (white text on the accent and
    /// accent-as-text on the light background both clear 4.5:1).
    /// </summary>
    public static Color NormalizeAccent(Color color, bool isLight)
    {
        var (hue, saturation, _) = RgbToHsl(color);
        saturation = Math.Clamp(saturation, 0.10, 0.92);
        var target = isLight ? 0.135 : 0.34;

        var lo = 0.02;
        var hi = 0.98;
        for (var i = 0; i < 28; i++)
        {
            var mid = (lo + hi) / 2.0;
            var candidate = HslToRgb(hue, saturation, mid);
            if (RelativeLuminance(candidate) < target)
                lo = mid;
            else
                hi = mid;
        }

        return HslToRgb(hue, saturation, (lo + hi) / 2.0);
    }

    private static (double Hue, double Saturation, double Lightness) RgbToHsl(Color color)
    {
        var r = color.R / 255.0;
        var g = color.G / 255.0;
        var b = color.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var lightness = (max + min) / 2.0;
        if (max == min)
            return (0.0, 0.0, lightness);

        var delta = max - min;
        var saturation = lightness > 0.5
            ? delta / (2.0 - max - min)
            : delta / (max + min);
        var hue = max switch
        {
            var m when m == r => (g - b) / delta + (g < b ? 6.0 : 0.0),
            var m when m == g => (b - r) / delta + 2.0,
            _ => (r - g) / delta + 4.0,
        };
        return (hue * 60.0, saturation, lightness);
    }

    private static Color HslToRgb(double hue, double saturation, double lightness)
    {
        var chroma = (1.0 - Math.Abs(2.0 * lightness - 1.0)) * saturation;
        var x = chroma * (1.0 - Math.Abs((hue / 60.0) % 2.0 - 1.0));
        var m = lightness - chroma / 2.0;

        var (r, g, b) = hue switch
        {
            < 60 => (chroma, x, 0.0),
            < 120 => (x, chroma, 0.0),
            < 180 => (0.0, chroma, x),
            < 240 => (0.0, x, chroma),
            < 300 => (x, 0.0, chroma),
            _ => (chroma, 0.0, x),
        };

        return Color.FromArgb(255,
            (byte)Math.Round((r + m) * 255.0),
            (byte)Math.Round((g + m) * 255.0),
            (byte)Math.Round((b + m) * 255.0));
    }
}
