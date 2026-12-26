using System.IO.Compression;
using System.Runtime.InteropServices;
using GameLauncher.Core.Models;

namespace GameLauncher.Core.Metadata;

/// <summary>Straight-alpha RGBA pixels, top-down row order.</summary>
internal sealed record RgbaImage(int Width, int Height, byte[] Rgba);

internal static class IconImage
{
    private const int ExtractSize = 256;

    public static string? ExtractBest(string installPath, string destination)
    {
        var best = FindBestIcoFile(installPath);
        if (best is null || !TryExtract(best, destination))
            return null;
        return destination;
    }

    private static string? FindBestIcoFile(string? installPath)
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

        return best;
    }

    /// <summary>
    /// Best-effort pixel extraction for cover generation, in trust order:
    /// the game's own executable (embedded icon), the best loose .ico, then
    /// other plausible executables under the install folder.
    /// </summary>
    public static RgbaImage? TryExtractPixelsForGame(GameRecord game)
    {
        foreach (var candidate in CandidateSources(game))
        {
            if (TryExtractPixelsFromFile(candidate, out var image) && image is not null && HasCoverage(image))
                return image;
        }

        return null;
    }

    private static IEnumerable<string> CandidateSources(GameRecord game)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? Yield(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || !seen.Add(Path.GetFullPath(path)))
                return null;
            return path;
        }

        if (Yield(game.ExecutablePath) is { } exe)
            yield return exe;
        if (Yield(FindBestIcoFile(game.InstallPath)) is { } ico)
            yield return ico;
        foreach (var extra in RankExeCandidates(game))
        {
            if (Yield(extra) is { } path)
                yield return path;
        }
    }

    private static readonly string[] ExeNameDenylist =
    [
        "setup", "install", "uninstall", "update", "updater", "crash", "dxwebsetup",
        "vcredist", "prereq", "helper", "runner", "crashpad", "cef", "subprocess",
        "redist", "dotnet", "directx",
    ];

    private static IReadOnlyList<string> RankExeCandidates(GameRecord game)
    {
        if (string.IsNullOrWhiteSpace(game.InstallPath) || !Directory.Exists(game.InstallPath))
            return [];
        var titleKey = SteamCoverLookup.Key(game.Title);
        var scored = new List<(long Score, string Path)>();
        var pending = new Queue<(string Path, int Depth)>();
        pending.Enqueue((game.InstallPath, 0));
        while (pending.Count > 0)
        {
            var (directory, depth) = pending.Dequeue();
            try
            {
                foreach (var file in Directory.EnumerateFiles(directory, "*.exe"))
                {
                    var name = Path.GetFileNameWithoutExtension(file);
                    var lowered = name.ToLowerInvariant();
                    if (ExeNameDenylist.Any(word => lowered.Contains(word, StringComparison.Ordinal)))
                        continue;
                    long score = Math.Max(0, 20 - depth * 6);
                    var fileKey = SteamCoverLookup.Key(name);
                    if (titleKey.Length >= 4 && fileKey.Contains(titleKey, StringComparison.Ordinal))
                        score += 100;
                    else if (titleKey.Length >= 4 && titleKey.Contains(fileKey, StringComparison.Ordinal) && fileKey.Length >= 4)
                        score += 60;
                    if (lowered.Contains("game", StringComparison.Ordinal) || lowered.Contains("shipping", StringComparison.Ordinal))
                        score += 30;
                    try
                    {
                        score += Math.Min(20, new FileInfo(file).Length / (1024 * 1024));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                    }

                    scored.Add((score, file));
                }

                if (depth >= 2)
                    continue;
                foreach (var child in Directory.EnumerateDirectories(directory))
                {
                    var folder = Path.GetFileName(child);
                    if (folder is "Content" or "Paks" or "Engine" or "Plugins" or "redist" or "_CommonRedist" or "CommonRedist" or "Support")
                        continue;
                    pending.Enqueue((child, depth + 1));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return scored.OrderByDescending(item => item.Score).Take(4).Select(item => item.Path).ToList();
    }

    public static bool TryExtractPixelsFromFile(string path, out RgbaImage? image)
    {
        image = null;
        try
        {
            // Native-resolution frames first (PE resources / .ico entries):
            // ExtractIconEx can only hand us a 32px frame, which is where the
            // pixelation in generated covers came from.
            if (string.Equals(Path.GetExtension(path), ".ico", StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseIcoBmpPixels(path, out image))
                    return true;
            }
            else if (TryExtractPeIconPixels(path, out image))
            {
                return true;
            }

            if (TryDrawJumboIcon(path, out image))
                return true;
            return TryDrawAssociatedIcon(path, out image);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or ExternalException
            or EntryPointNotFoundException or DllNotFoundException)
        {
            return false;
        }
    }

    private static bool HasCoverage(RgbaImage image)
    {
        var total = 0;
        var visible = 0;
        for (var index = 3; index < image.Rgba.Length; index += 4)
        {
            total++;
            if (image.Rgba[index] > 16)
                visible++;
        }

        return total > 0 && visible > total / 100;
    }

    private static bool TryParseIcoBmpPixels(string icoPath, out RgbaImage? image)
    {
        image = null;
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
            if (width * height > bestArea)
            {
                best = entry;
                bestArea = width * height;
            }
        }

        if (best < 0)
            return false;
        var imageWidth = blob[best] == 0 ? 256 : blob[best];
        var imageHeight = blob[best + 1] == 0 ? 256 : blob[best + 1];
        var size = BitConverter.ToInt32(blob, best + 8);
        var offset = BitConverter.ToInt32(blob, best + 12);
        if (size < 40 || offset < 0 || offset + size > blob.Length)
            return false;
        if (blob[offset] == 0x89 && blob[offset + 1] == 0x50)
            return PngDecoder.TryDecode(blob.AsSpan(offset, size).ToArray(), out image);
        var headerSize = BitConverter.ToInt32(blob, offset);
        var bitCount = BitConverter.ToInt16(blob, offset + 14);
        if (headerSize < 40 || bitCount != 32)
            return false;
        var pixelStart = offset + headerSize;
        var pixelBytes = imageWidth * imageHeight * 4;
        if (pixelStart + pixelBytes > blob.Length)
            return false;
        var rgba = new byte[pixelBytes];
        for (var y = 0; y < imageHeight; y++)
        {
            var sourceRow = (imageHeight - 1 - y) * imageWidth * 4;
            var targetRow = y * imageWidth * 4;
            for (var x = 0; x < imageWidth; x++)
            {
                var source = pixelStart + sourceRow + x * 4;
                var target = targetRow + x * 4;
                rgba[target] = blob[source + 2];
                rgba[target + 1] = blob[source + 1];
                rgba[target + 2] = blob[source];
                rgba[target + 3] = blob[source + 3];
            }
        }

        image = new RgbaImage(imageWidth, imageHeight, rgba);
        return true;
    }

    /// <summary>
    /// Parses the PE resource section and extracts the largest RT_ICON frame
    /// of the first icon groups — the native 256x256 PNG frame when present,
    /// no GDI scaling involved. Stream-based: only headers and the chosen
    /// icon payload are read, never the whole (possibly huge) game exe.
    /// </summary>
    private static bool TryExtractPeIconPixels(string path, out RgbaImage? image)
    {
        image = null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length < 128)
                return false;

            byte[]? ReadAt(long offset, int count)
            {
                if (offset < 0 || count < 0 || offset + count > stream.Length)
                    return null;
                var buffer = new byte[count];
                stream.Seek(offset, SeekOrigin.Begin);
                stream.ReadExactly(buffer);
                return buffer;
            }

            static ushort U16(byte[] bytes, int offset) => BitConverter.ToUInt16(bytes, offset);
            static uint U32(byte[] bytes, int offset) => BitConverter.ToUInt32(bytes, offset);

            var dos = ReadAt(0, 64);
            if (dos is null || dos[0] != (byte)'M' || dos[1] != (byte)'Z')
                return false;
            var peOffset = BitConverter.ToInt32(dos, 0x3c);
            if (peOffset <= 0 || peOffset + 24 > stream.Length)
                return false;
            var coff = ReadAt(peOffset, 24);
            if (coff is null || U32(coff, 0) != 0x4550)
                return false;
            var sectionCount = U16(coff, 6);
            var optionalSize = U16(coff, 20);
            var optional = ReadAt(peOffset + 24, optionalSize);
            if (optional is null || optional.Length < 96)
                return false;
            var dataDirStart = U16(optional, 0) switch
            {
                0x10b => 96,
                0x20b => 112,
                _ => -1,
            };
            if (dataDirStart < 0 || U32(optional, dataDirStart - 4) <= 2 || optional.Length < dataDirStart + 24)
                return false;
            var resourceRva = U32(optional, dataDirStart + 16);
            if (resourceRva == 0)
                return false;

            var sections = new List<(uint VirtualSize, uint VirtualAddress, uint RawSize, uint RawPointer)>();
            var sectionTableOffset = peOffset + 24 + optionalSize;
            for (var index = 0; index < Math.Min((int)sectionCount, 96); index++)
            {
                var section = ReadAt(sectionTableOffset + index * 40L, 40);
                if (section is null)
                    break;
                sections.Add((U32(section, 8), U32(section, 12), U32(section, 16), U32(section, 20)));
            }

            long RvaToOffset(uint rva)
            {
                foreach (var section in sections)
                {
                    var span = Math.Max(section.VirtualSize, section.RawSize);
                    if (rva >= section.VirtualAddress && rva < (ulong)section.VirtualAddress + span)
                        return section.RawPointer + (rva - section.VirtualAddress);
                }

                return -1;
            }

            var resourceBase = RvaToOffset(resourceRva);
            if (resourceBase < 0)
                return false;

            List<(uint Id, bool IsDir, uint Offset)> ReadDirectory(uint offsetFromBase)
            {
                var entries = new List<(uint, bool, uint)>();
                var header = ReadAt(resourceBase + offsetFromBase, 16);
                if (header is null)
                    return entries;
                var count = U16(header, 12) + U16(header, 14);
                if (count == 0 || count > 4096)
                    return entries;
                var raw = ReadAt(resourceBase + offsetFromBase + 16, count * 8);
                if (raw is null)
                    return entries;
                for (var index = 0; index < count; index++)
                {
                    var nameField = U32(raw, index * 8);
                    var dataField = U32(raw, index * 8 + 4);
                    entries.Add((nameField & 0x7FFFFFFF, (dataField & 0x80000000) != 0, dataField & 0x7FFFFFFF));
                }

                return entries;
            }

            (uint Rva, uint Size)? ReadDataEntry(uint offsetFromBase)
            {
                var raw = ReadAt(resourceBase + offsetFromBase, 16);
                return raw is null ? null : (U32(raw, 0), U32(raw, 4));
            }

            (uint Rva, uint Size)? FirstLeaf(uint dirOffset, int depth = 0)
            {
                if (depth > 5)
                    return null;
                var entries = ReadDirectory(dirOffset);
                if (entries.Count == 0)
                    return null;
                var first = entries[0];
                return first.IsDir ? FirstLeaf(first.Offset, depth + 1) : ReadDataEntry(first.Offset);
            }

            var rootEntries = ReadDirectory(0);
            (uint Id, bool IsDir, uint Offset)? iconType = null;
            (uint Id, bool IsDir, uint Offset)? groupType = null;
            foreach (var entry in rootEntries)
            {
                if (!entry.IsDir)
                    continue;
                if (entry.Id == 3 && iconType is null)
                    iconType = entry;
                if (entry.Id == 14 && groupType is null)
                    groupType = entry;
            }

            if (iconType is not { } iconTypeEntry || groupType is not { } groupTypeEntry)
                return false;

            var iconMap = new Dictionary<uint, (uint Rva, uint Size)>();
            foreach (var entry in ReadDirectory(iconTypeEntry.Offset))
            {
                var leaf = entry.IsDir ? FirstLeaf(entry.Offset) : ReadDataEntry(entry.Offset);
                if (leaf is { } found)
                    iconMap[entry.Id] = found;
            }

            if (iconMap.Count == 0)
                return false;

            foreach (var group in ReadDirectory(groupTypeEntry.Offset).Where(entry => entry.IsDir).Take(3))
            {
                var groupLeaf = FirstLeaf(group.Offset);
                if (groupLeaf is not { } groupLocation)
                    continue;
                var groupOffset = RvaToOffset(groupLocation.Rva);
                var groupBytes = groupOffset < 0
                    ? null
                    : ReadAt(groupOffset, (int)Math.Min(groupLocation.Size, 65536));
                if (groupBytes is null || groupBytes.Length < 6)
                    continue;
                var frameCount = U16(groupBytes, 4);
                if (frameCount == 0 || frameCount > 64)
                    continue;
                var frames = new List<(int Width, int Height, int Bits, uint IconId)>();
                for (var index = 0; index < frameCount; index++)
                {
                    var entryOffset = 6 + index * 14;
                    if (entryOffset + 14 > groupBytes.Length)
                        break;
                    var frameWidth = groupBytes[entryOffset] == 0 ? 256 : groupBytes[entryOffset];
                    var frameHeight = groupBytes[entryOffset + 1] == 0 ? 256 : groupBytes[entryOffset + 1];
                    frames.Add((frameWidth, frameHeight, U16(groupBytes, entryOffset + 6), U16(groupBytes, entryOffset + 12)));
                }

                foreach (var frame in frames.OrderByDescending(f => f.Width * f.Height).ThenByDescending(f => f.Bits))
                {
                    if (!iconMap.TryGetValue(frame.IconId, out var iconLocation))
                        continue;
                    var payloadOffset = RvaToOffset(iconLocation.Rva);
                    if (payloadOffset < 0)
                        continue;
                    var payload = ReadAt(payloadOffset, (int)Math.Min(iconLocation.Size, 2 * 1024 * 1024));
                    if (payload is null || payload.Length < 16)
                        continue;
                    if (payload[0] == 0x89 && payload[1] == 0x50 && payload[2] == 0x4E && payload[3] == 0x47)
                    {
                        if (PngDecoder.TryDecode(payload, out image))
                            return true;
                        continue;
                    }

                    if (TryConvertDibFrame(payload, frame.Width, frame.Height, out image))
                        return true;
                }
            }

            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OverflowException or EndOfStreamException)
        {
            image = null;
            return false;
        }
    }

    private static bool TryConvertDibFrame(byte[] payload, int width, int height, out RgbaImage? image)
    {
        image = null;
        if (payload.Length < 40 || width <= 0 || height <= 0)
            return false;
        var headerSize = BitConverter.ToInt32(payload, 0);
        var bits = BitConverter.ToUInt16(payload, 14);
        if (headerSize < 40 || headerSize >= payload.Length)
            return false;
        if (bits == 32)
        {
            var pixelBytes = width * height * 4;
            if (headerSize + pixelBytes > payload.Length)
                return false;
            var rgba = new byte[pixelBytes];
            for (var y = 0; y < height; y++)
            {
                var sourceRow = headerSize + (height - 1 - y) * width * 4;
                var targetRow = y * width * 4;
                for (var x = 0; x < width; x++)
                {
                    var source = sourceRow + x * 4;
                    var target = targetRow + x * 4;
                    rgba[target] = payload[source + 2];
                    rgba[target + 1] = payload[source + 1];
                    rgba[target + 2] = payload[source];
                    rgba[target + 3] = payload[source + 3];
                }
            }

            image = new RgbaImage(width, height, rgba);
            return true;
        }

        if (bits == 24)
        {
            var rowBytes = width * 3;
            if (headerSize + rowBytes * height > payload.Length)
                return false;
            var rgba = new byte[width * height * 4];
            for (var y = 0; y < height; y++)
            {
                var sourceRow = headerSize + (height - 1 - y) * rowBytes;
                var targetRow = y * width * 4;
                for (var x = 0; x < width; x++)
                {
                    var source = sourceRow + x * 3;
                    var target = targetRow + x * 4;
                    rgba[target] = payload[source + 2];
                    rgba[target + 1] = payload[source + 1];
                    rgba[target + 2] = payload[source];
                    rgba[target + 3] = 255;
                }
            }

            image = new RgbaImage(width, height, rgba);
            return true;
        }

        return false;
    }

    private static bool TryDrawAssociatedIcon(string path, out RgbaImage? image)
    {
        image = null;
        var extracted = ExtractIconEx(path, 0, out var largeIcon, out var smallIcon, 1);
        if (extracted == 0)
            return false;
        var icon = largeIcon != IntPtr.Zero ? largeIcon : smallIcon;
        if (icon == IntPtr.Zero)
        {
            if (smallIcon != IntPtr.Zero)
                DestroyIcon(smallIcon);
            return false;
        }

        try
        {
            return TryDrawIconNative(icon, out image);
        }
        finally
        {
            DestroyIcon(icon);
            if (largeIcon != IntPtr.Zero && smallIcon != IntPtr.Zero)
                DestroyIcon(smallIcon);
        }
    }

    /// <summary>Draws an HICON at its native size (avoids GDI stretching a 32px frame to 256).</summary>
    private static bool TryDrawIconNative(IntPtr icon, out RgbaImage? image)
    {
        image = null;
        var size = ExtractSize;
        if (GetIconInfo(icon, out var info))
        {
            try
            {
                if (info.hbmColor != IntPtr.Zero
                    && GetObject(info.hbmColor, Marshal.SizeOf<BITMAP>(), out var bitmap)
                    && bitmap.bmWidth > 0)
                    size = bitmap.bmWidth;
            }
            finally
            {
                if (info.hbmMask != IntPtr.Zero)
                    DeleteObject(info.hbmMask);
                if (info.hbmColor != IntPtr.Zero)
                    DeleteObject(info.hbmColor);
            }
        }

        return TryDrawIconAtSize(icon, size, out image);
    }

    /// <summary>
    /// Jumbo shell image list: returns the file's 256x256 frame when the exe
    /// has one, instead of ExtractIconEx's 32x32 large icon.
    /// </summary>
    private static bool TryDrawJumboIcon(string path, out RgbaImage? image)
    {
        image = null;
        IntPtr icon = IntPtr.Zero;
        object? comObject = null;
        try
        {
            if (SHGetFileInfo(path, 0, out var fileInfo, (uint)Marshal.SizeOf<SHFILEINFO>(), 0x4000) == IntPtr.Zero)
                return false;
            var iid = new Guid("46EB5926-582E-11D0-B65B-00A0C92E7BFF");
            if (SHGetImageList(4, ref iid, out var ppv) != 0 || ppv == IntPtr.Zero)
                return false;
            comObject = Marshal.GetObjectForIUnknown(ppv);
            if (comObject is not ImageListCom list)
                return false;
            if (list.GetIcon(fileInfo.iIcon, 1, out icon) != 0 || icon == IntPtr.Zero)
                return false;
            return TryDrawIconNative(icon, out image);
        }
        catch (Exception ex) when (ex is ExternalException or InvalidCastException or ArgumentException or EntryPointNotFoundException or DllNotFoundException)
        {
            return false;
        }
        finally
        {
            if (icon != IntPtr.Zero)
                DestroyIcon(icon);
            if (comObject is not null)
                Marshal.ReleaseComObject(comObject);
        }
    }

    private static bool TryDrawIconAtSize(IntPtr icon, int size, out RgbaImage? image)
    {
        image = null;
        IntPtr screenDc = IntPtr.Zero;
        IntPtr memoryDc = IntPtr.Zero;
        IntPtr dib = IntPtr.Zero;
        IntPtr headerBlock = IntPtr.Zero;
        IntPtr oldObject = IntPtr.Zero;
        IntPtr bits = IntPtr.Zero;
        try
        {
            screenDc = GetDC(IntPtr.Zero);
            memoryDc = CreateCompatibleDC(screenDc);
            if (memoryDc == IntPtr.Zero)
                return false;
            headerBlock = Marshal.AllocHGlobal(40);
            for (var index = 0; index < 40; index++)
                Marshal.WriteByte(headerBlock, index, 0);
            Marshal.WriteInt32(headerBlock, 0, 40);
            Marshal.WriteInt32(headerBlock, 4, size);
            Marshal.WriteInt32(headerBlock, 8, -size); // negative height = top-down
            Marshal.WriteInt16(headerBlock, 12, 1);
            Marshal.WriteInt16(headerBlock, 14, 32);
            dib = CreateDIBSection(memoryDc, headerBlock, 0, out bits, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero || bits == IntPtr.Zero)
                return false;
            var pixelBytes = size * size * 4;
            oldObject = SelectObject(memoryDc, dib);
            // GDI does not write a meaningful alpha channel when drawing onto
            // a transparent DIB, so draw twice — over opaque black and opaque
            // white — and recover alpha from the difference:
            //   overBlack = a*fg, overWhite = a*fg + (1-a)*255.
            byte[]? DrawOnFill(byte fill)
            {
                var pattern = new byte[pixelBytes];
                for (var index = 0; index < pixelBytes; index += 4)
                {
                    pattern[index] = fill;
                    pattern[index + 1] = fill;
                    pattern[index + 2] = fill;
                    pattern[index + 3] = 255;
                }

                Marshal.Copy(pattern, 0, bits, pixelBytes);
                if (!DrawIconEx(memoryDc, 0, 0, icon, size, size, 0, IntPtr.Zero, 0x0003))
                    return null;
                // Read the section directly: GetDIBits with a negative
                // (top-down) height in the header zeroes the buffer instead
                // of copying into it, which cost us the drawn pixels.
                var pixels = new byte[pixelBytes];
                Marshal.Copy(bits, pixels, 0, pixelBytes);
                return pixels;
            }

            var overBlack = DrawOnFill(0);
            var overWhite = overBlack is null ? null : DrawOnFill(255);
            if (overBlack is null || overWhite is null)
                return false;
            var rgba = new byte[pixelBytes];
            for (var index = 0; index < pixelBytes; index += 4)
            {
                // Channel order in the DIB is BGRA; difference is per-channel anyway.
                var diffB = overWhite[index] - overBlack[index];
                var diffG = overWhite[index + 1] - overBlack[index + 1];
                var diffR = overWhite[index + 2] - overBlack[index + 2];
                var alpha = (byte)(255 - (diffB + diffG + diffR) / 3);
                if (alpha <= 0)
                    continue;
                rgba[index] = Unpremultiply(overBlack[index + 2], alpha);
                rgba[index + 1] = Unpremultiply(overBlack[index + 1], alpha);
                rgba[index + 2] = Unpremultiply(overBlack[index], alpha);
                rgba[index + 3] = alpha;
            }

            image = new RgbaImage(size, size, rgba);
            return true;
        }
        finally
        {
            if (oldObject != IntPtr.Zero && memoryDc != IntPtr.Zero)
                SelectObject(memoryDc, oldObject);
            if (dib != IntPtr.Zero)
                DeleteObject(dib);
            if (memoryDc != IntPtr.Zero)
                DeleteDC(memoryDc);
            if (screenDc != IntPtr.Zero)
                ReleaseDC(IntPtr.Zero, screenDc);
            if (headerBlock != IntPtr.Zero)
                Marshal.FreeHGlobal(headerBlock);
        }
    }

    private static byte Unpremultiply(byte premultiplied, byte alpha)
        => (byte)Math.Min(255, premultiplied * 255 / Math.Max(1, (int)alpha));

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint ExtractIconEx(string fileName, int index, out IntPtr largeIcon, out IntPtr smallIcon, uint iconCount);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SHGetFileInfo(string path, uint attributes, out SHFILEINFO info, uint size, uint flags);

    [DllImport("shell32.dll", SetLastError = true)]
    private static extern int SHGetImageList(int imageList, ref Guid riid, out IntPtr ppvObj);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetIconInfo(IntPtr icon, out ICONINFO info);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetObject(IntPtr obj, int count, out BITMAP bitmap);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        [MarshalAs(UnmanagedType.Bool)]
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int bmType;
        public int bmWidth;
        public int bmHeight;
        public int bmWidthBytes;
        public ushort bmPlanes;
        public ushort bmBitsPixel;
        public IntPtr bmBits;
    }

    [ComImport]
    [Guid("46EB5926-582E-11D0-B65B-00A0C92E7BFF")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ImageListCom
    {
        [PreserveSig]
        int GetImageCount(out int count);

        [PreserveSig]
        int GetIcon(int index, uint flags, out IntPtr icon);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int width, int height, uint step, IntPtr brush, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int ReleaseDC(IntPtr window, IntPtr dc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr dc);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr dc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateDIBSection(IntPtr dc, IntPtr header, uint usage, out IntPtr bits, IntPtr section, uint offset);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr obj);

    /// <summary>Writes straight-alpha RGBA pixels (top-down) as PNG.</summary>
    public static bool TryWritePngRgba(string destination, int width, int height, ReadOnlySpan<byte> rgbaTopDown)
    {
        try
        {
            var expected = width * height * 4;
            if (rgbaTopDown.Length < expected)
                return false;
            var raw = new byte[height * (1 + width * 4)];
            for (var y = 0; y < height; y++)
            {
                var target = y * (1 + width * 4);
                raw[target] = 0;
                rgbaTopDown.Slice(y * width * 4, width * 4).CopyTo(raw.AsSpan(target + 1));
            }

            using var output = File.Create(destination);
            output.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
            WriteChunk(output, "IHDR", Ihdr(width, height));
            WriteChunk(output, "IDAT", Zlib(raw));
            WriteChunk(output, "IEND", []);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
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
