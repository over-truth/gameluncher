namespace GameLauncher.Core.Metadata;

public static class ImageSize
{
    public static bool IsWide(string? path)
    {
        var (width, height) = ReadFile(path);
        return width > 0 && height > 0 && width > height * 1.15;
    }

    public static bool IsPortrait(string? path)
    {
        var (width, height) = ReadFile(path);
        return width > 0 && height > width;
    }

    private static (int Width, int Height) ReadFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return (0, 0);
        return Read(path);
    }

    private static (int Width, int Height) Read(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var header = new byte[32];
            var read = stream.Read(header, 0, header.Length);
            if (read >= 24 && header[0] == 0x89 && header[1] == 0x50)
                return (ReadBig(header, 16), ReadBig(header, 20));
            if (read >= 4 && header[0] == 0xFF && header[1] == 0xD8)
                return JpegSize(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (0, 0);
        }

        return (0, 0);
    }

    private static (int Width, int Height) JpegSize(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.ReadByte() != 0xFF || stream.ReadByte() != 0xD8)
            return (0, 0);
        while (stream.Position < stream.Length)
        {
            if (stream.ReadByte() != 0xFF)
                continue;
            var marker = stream.ReadByte();
            if (marker is < 0 or 0xD9 or 0xDA)
                break;
            var length = (stream.ReadByte() << 8) + stream.ReadByte();
            if (length < 2)
                break;
            if (marker is 0xC0 or 0xC1 or 0xC2)
            {
                stream.ReadByte();
                var height = (stream.ReadByte() << 8) + stream.ReadByte();
                var width = (stream.ReadByte() << 8) + stream.ReadByte();
                return (width, height);
            }

            stream.Position += length - 2;
        }

        return (0, 0);
    }

    private static int ReadBig(byte[] bytes, int offset)
        => (bytes[offset] << 24) | (bytes[offset + 1] << 16) | (bytes[offset + 2] << 8) | bytes[offset + 3];
}
