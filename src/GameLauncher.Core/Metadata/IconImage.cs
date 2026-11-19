using System.IO.Compression;

namespace GameLauncher.Core.Metadata;

internal static class IconImage
{
    public static string? ExtractBest(string installPath, string destination)
    {
        if (string.IsNullOrWhiteSpace(installPath) || !Directory.Exists(installPath))
            return null;
        string? best = null;
        var bestRank = 0L;
        var pending = new Queue<(string Path, int Depth)>();
        pending.Enqueue((installPath, 0));
        while (pending.Count > 0)
        {
            var (directory, depth) = pending.Dequeue();
            try
            {
                foreach (var file in Directory.EnumerateFiles(directory, "*.ico"))
                {
                    var rank = new FileInfo(file).Length;
                    var name = Path.GetFileNameWithoutExtension(file);
                    if (name.Contains("game", StringComparison.OrdinalIgnoreCase) || name.Contains("icon", StringComparison.OrdinalIgnoreCase))
                        rank += 50_000;
                    if (rank > bestRank)
                    {
                        best = file;
                        bestRank = rank;
                    }
                }

                if (depth >= 3)
                    continue;
                foreach (var child in Directory.EnumerateDirectories(directory))
                {
                    var folder = Path.GetFileName(child);
                    if (folder is "Content" or "Paks" or "Engine" or "Plugins" or "redist")
                        continue;
                    pending.Enqueue((child, depth + 1));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        if (best is null || !TryExtract(best, destination))
            return null;
        return destination;
    }

    public static bool TryExtract(string icoPath, string destination)
    {
        try
        {
            var blob = File.ReadAllBytes(icoPath);
            if (blob.Length < 22 || blob[0] != 0 || blob[1] != 0 || blob[2] != 1 || blob[3] != 0)
                return false;
            var count = blob[4] | (blob[5] << 8);
            var best = -1;
            var bestArea = 0;
            for (var index = 0; index < count; index++)
            {
                var entry = 6 + index * 16;
                if (entry + 16 > blob.Length)
                    break;
                var width = blob[entry] == 0 ? 256 : blob[entry];
                var height = blob[entry + 1] == 0 ? 256 : blob[entry + 1];
                var area = width * height;
                if (area > bestArea)
                {
                    best = entry;
                    bestArea = area;
                }
            }

            if (best < 0)
                return false;
            var imageWidth = blob[best] == 0 ? 256 : blob[best];
            var imageHeight = blob[best + 1] == 0 ? 256 : blob[best + 1];
            var size = BitConverter.ToInt32(blob, best + 8);
            var offset = BitConverter.ToInt32(blob, best + 12);
            if (size <= 0 || offset < 0 || offset + size > blob.Length)
                return false;
            if (blob[offset] == 0x89 && blob[offset + 1] == 0x50)
            {
                File.WriteAllBytes(destination, blob.AsSpan(offset, size).ToArray());
                return true;
            }

            if (size < 40)
                return false;
            var headerSize = BitConverter.ToInt32(blob, offset);
            var bitCount = BitConverter.ToInt16(blob, offset + 14);
            if (headerSize < 40 || bitCount != 32)
                return false;
            var pixelStart = offset + headerSize;
            var pixelBytes = imageWidth * imageHeight * 4;
            if (pixelStart + pixelBytes > blob.Length)
                return false;
            WritePng(destination, imageWidth, imageHeight, blob.AsSpan(pixelStart, pixelBytes));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static void WritePng(string destination, int width, int height, ReadOnlySpan<byte> bgraBottomUp)
    {
        var raw = new byte[height * (1 + width * 4)];
        for (var y = 0; y < height; y++)
        {
            var sourceRow = (height - 1 - y) * width * 4;
            var target = y * (1 + width * 4);
            raw[target] = 0;
            for (var x = 0; x < width; x++)
            {
                var source = sourceRow + x * 4;
                var pixel = target + 1 + x * 4;
                raw[pixel] = bgraBottomUp[source + 2];
                raw[pixel + 1] = bgraBottomUp[source + 1];
                raw[pixel + 2] = bgraBottomUp[source];
                raw[pixel + 3] = bgraBottomUp[source + 3];
            }
        }

        using var output = File.Create(destination);
        output.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        WriteChunk(output, "IHDR", Ihdr(width, height));
        WriteChunk(output, "IDAT", Zlib(raw));
        WriteChunk(output, "IEND", []);
    }

    private static byte[] Ihdr(int width, int height)
    {
        var header = new byte[13];
        WriteBig(header, 0, (uint)width);
        WriteBig(header, 4, (uint)height);
        header[8] = 8;
        header[9] = 6;
        return header;
    }

    private static byte[] Zlib(byte[] raw)
    {
        using var compressed = new MemoryStream();
        compressed.WriteByte(0x78);
        compressed.WriteByte(0x01);
        using (var deflate = new DeflateStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            deflate.Write(raw);
        var adler = Adler(raw);
        compressed.WriteByte((byte)(adler >> 24));
        compressed.WriteByte((byte)(adler >> 16));
        compressed.WriteByte((byte)(adler >> 8));
        compressed.WriteByte((byte)adler);
        return compressed.ToArray();
    }

    private static void WriteChunk(Stream output, string type, byte[] data)
    {
        Span<byte> length = stackalloc byte[4];
        WriteBig(length, 0, (uint)data.Length);
        output.Write(length);
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        output.Write(typeBytes);
        output.Write(data);
        var signed = new byte[typeBytes.Length + data.Length];
        typeBytes.CopyTo(signed, 0);
        data.CopyTo(signed, typeBytes.Length);
        Span<byte> crc = stackalloc byte[4];
        WriteBig(crc, 0, Crc(signed));
        output.Write(crc);
    }

    private static uint Adler(byte[] data)
    {
        uint a = 1;
        uint b = 0;
        foreach (var value in data)
        {
            a = (a + value) % 65521;
            b = (b + a) % 65521;
        }

        return (b << 16) | a;
    }

    private static uint Crc(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        }

        return ~crc;
    }

    private static void WriteBig(Span<byte> target, int offset, uint value)
    {
        target[offset] = (byte)(value >> 24);
        target[offset + 1] = (byte)(value >> 16);
        target[offset + 2] = (byte)(value >> 8);
        target[offset + 3] = (byte)value;
    }
}
