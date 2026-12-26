using System.IO.Compression;

namespace GameLauncher.Core.Metadata;

/// <summary>
/// Minimal PNG decoder for icon frames (the 256x256 PNG-compressed entries
/// Vista+ icons carry). Supports the color types and bit depths icon tools
/// actually emit (gray/RGB/palette/gray-alpha/RGBA at 1/2/4/8/16-bit,
/// non-interlaced). Anything else returns false so callers can fall back to
/// GDI drawing. Output is straight-alpha RGBA, top-down.
/// </summary>
internal static class PngDecoder
{
    public static bool TryDecode(byte[] png, out RgbaImage? image)
    {
        image = null;
        try
        {
            return TryDecodeInner(png, out image);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or OverflowException)
        {
            image = null;
            return false;
        }
    }

    private static bool TryDecodeInner(byte[] png, out RgbaImage? image)
    {
        image = null;
        if (png.Length < 8 || png[0] != 137 || png[1] != 80 || png[2] != 78 || png[3] != 71)
            return false;
        var width = 0;
        var height = 0;
        var bitDepth = 0;
        var colorType = -1;
        var interlace = 0;
        byte[]? palette = null;
        byte[]? transparency = null;
        using var compressed = new MemoryStream();
        var position = 8;
        var seenHeader = false;
        while (position + 8 <= png.Length)
        {
            var length = ReadBigEndian(png, position);
            var type = System.Text.Encoding.ASCII.GetString(png, position + 4, 4);
            if (length < 0 || position + 12 + length > png.Length)
                return false;
            var chunk = png.AsSpan(position + 8, length);
            switch (type)
            {
                case "IHDR":
                    if (length < 13)
                        return false;
                    width = ReadBigEndian(chunk, 0);
                    height = ReadBigEndian(chunk, 4);
                    bitDepth = chunk[8];
                    colorType = chunk[9];
                    interlace = chunk[12];
                    seenHeader = true;
                    break;
                case "PLTE":
                    palette = chunk.ToArray();
                    break;
                case "tRNS":
                    transparency = chunk.ToArray();
                    break;
                case "IDAT":
                    compressed.Write(chunk);
                    break;
                case "IEND":
                    position = png.Length;
                    break;
            }

            if (type == "IEND")
                break;
            position += 12 + length;
        }

        if (!seenHeader || width <= 0 || height <= 0 || interlace != 0 || width > 4096 || height > 4096)
            return false;
        var channels = colorType switch
        {
            0 => 1,
            2 => 3,
            3 => 1,
            4 => 2,
            6 => 4,
            _ => -1,
        };
        if (channels < 0)
            return false;
        if (bitDepth is not (1 or 2 or 4 or 8 or 16))
            return false;
        if (colorType == 3 && palette is null)
            return false;

        byte[] raw;
        using (var zlib = new ZLibStream(new MemoryStream(compressed.ToArray()), CompressionMode.Decompress))
        using (var decompressed = new MemoryStream())
        {
            zlib.CopyTo(decompressed);
            raw = decompressed.ToArray();
        }

        var bitsPerPixel = channels * bitDepth;
        var rowBytes = (width * bitsPerPixel + 7) / 8;
        var filterBytesPerPixel = Math.Max(1, (channels * bitDepth + 7) / 8);
        if (raw.Length < height * (1 + rowBytes))
            return false;

        var unfiltered = new byte[height * rowBytes];
        for (var y = 0; y < height; y++)
        {
            var filterType = raw[y * (1 + rowBytes)];
            var rowStart = y * (1 + rowBytes) + 1;
            var targetRow = y * rowBytes;
            var previousRow = (y - 1) * rowBytes;
            for (var x = 0; x < rowBytes; x++)
            {
                var value = raw[rowStart + x];
                var left = x >= filterBytesPerPixel ? unfiltered[targetRow + x - filterBytesPerPixel] : 0;
                var up = y > 0 ? unfiltered[previousRow + x] : 0;
                var upLeft = y > 0 && x >= filterBytesPerPixel ? unfiltered[previousRow + x - filterBytesPerPixel] : 0;
                var reconstructed = filterType switch
                {
                    0 => value,
                    1 => value + left,
                    2 => value + up,
                    3 => value + (left + up) / 2,
                    4 => value + Paeth(left, up, upLeft),
                    _ => -1,
                };
                if (reconstructed < 0)
                    return false;
                unfiltered[targetRow + x] = (byte)(reconstructed & 0xFF);
            }
        }

        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var samples = Sample(unfiltered, y * rowBytes, x, channels, bitDepth);
                if (samples is null)
                    return false;
                var target = (y * width + x) * 4;
                switch (colorType)
                {
                    case 0:
                    {
                        var gray = ScaleSample(samples[0], bitDepth);
                        rgba[target] = gray;
                        rgba[target + 1] = gray;
                        rgba[target + 2] = gray;
                        rgba[target + 3] = transparency is { Length: >= 2 }
                            && samples[0] == ((transparency[0] << 8) | transparency[1])
                            ? (byte)0
                            : (byte)255;
                        break;
                    }
                    case 2:
                    {
                        rgba[target] = ScaleSample(samples[0], bitDepth);
                        rgba[target + 1] = ScaleSample(samples[1], bitDepth);
                        rgba[target + 2] = ScaleSample(samples[2], bitDepth);
                        rgba[target + 3] = transparency is { Length: >= 6 }
                            && samples[0] == ((transparency[0] << 8) | transparency[1])
                            && samples[1] == ((transparency[2] << 8) | transparency[3])
                            && samples[2] == ((transparency[4] << 8) | transparency[5])
                            ? (byte)0
                            : (byte)255;
                        break;
                    }
                    case 3:
                    {
                        var paletteIndex = samples[0];
                        var paletteOffset = paletteIndex * 3;
                        if (paletteOffset + 2 >= palette!.Length)
                            return false;
                        rgba[target] = palette[paletteOffset];
                        rgba[target + 1] = palette[paletteOffset + 1];
                        rgba[target + 2] = palette[paletteOffset + 2];
                        rgba[target + 3] = transparency is not null && paletteIndex < transparency.Length
                            ? transparency[paletteIndex]
                            : (byte)255;
                        break;
                    }
                    case 4:
                    {
                        var gray = ScaleSample(samples[0], bitDepth);
                        rgba[target] = gray;
                        rgba[target + 1] = gray;
                        rgba[target + 2] = gray;
                        rgba[target + 3] = ScaleSample(samples[1], bitDepth);
                        break;
                    }
                    case 6:
                    {
                        rgba[target] = ScaleSample(samples[0], bitDepth);
                        rgba[target + 1] = ScaleSample(samples[1], bitDepth);
                        rgba[target + 2] = ScaleSample(samples[2], bitDepth);
                        rgba[target + 3] = ScaleSample(samples[3], bitDepth);
                        break;
                    }
                }
            }
        }

        image = new RgbaImage(width, height, rgba);
        return true;
    }

    private static int[]? Sample(byte[] row, int rowOffset, int x, int channels, int bitDepth)
    {
        var samples = new int[channels];
        if (bitDepth == 16)
        {
            var byteIndex = rowOffset + x * channels * 2;
            if (byteIndex + channels * 2 > row.Length)
                return null;
            for (var channel = 0; channel < channels; channel++)
                samples[channel] = (row[byteIndex + channel * 2] << 8) | row[byteIndex + channel * 2 + 1];
            return samples;
        }

        if (bitDepth == 8)
        {
            var byteIndex = rowOffset + x * channels;
            if (byteIndex + channels > row.Length)
                return null;
            for (var channel = 0; channel < channels; channel++)
                samples[channel] = row[byteIndex + channel];
            return samples;
        }

        // Sub-byte depths only occur for single-channel (gray/palette) images.
        var bitPosition = x * bitDepth;
        var byteIndexSub = rowOffset + bitPosition / 8;
        if (byteIndexSub >= row.Length)
            return null;
        var shift = 8 - bitDepth - (bitPosition % 8);
        var mask = (1 << bitDepth) - 1;
        samples[0] = (row[byteIndexSub] >> shift) & mask;
        return samples;
    }

    private static byte ScaleSample(int sample, int bitDepth) => bitDepth switch
    {
        16 => (byte)(sample >> 8),
        8 => (byte)sample,
        _ => (byte)(sample * 255 / ((1 << bitDepth) - 1)),
    };

    private static int Paeth(int left, int up, int upLeft)
    {
        var estimate = left + up - upLeft;
        var distanceLeft = Math.Abs(estimate - left);
        var distanceUp = Math.Abs(estimate - up);
        var distanceUpLeft = Math.Abs(estimate - upLeft);
        if (distanceLeft <= distanceUp && distanceLeft <= distanceUpLeft)
            return left;
        return distanceUp <= distanceUpLeft ? up : upLeft;
    }

    private static int ReadBigEndian(ReadOnlySpan<byte> data, int offset)
        => (data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3];
}
