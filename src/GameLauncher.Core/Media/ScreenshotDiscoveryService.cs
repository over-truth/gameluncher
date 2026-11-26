using GameLauncher.Core.Metadata;
using GameLauncher.Core.Models;
using GameLauncher.Core.Scanning;

namespace GameLauncher.Core.Media;

public sealed record ScreenshotItem(string FilePath, DateTimeOffset TakenAt, string Source, long SizeBytes);

public static class ScreenshotDiscoveryService
{
    private const string CustomSource = "自定义";
    private const string SteamSource = "Steam";
    private const string CaptureSource = "系统捕获";

    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png",
        ".jpg",
        ".jpeg",
        ".webp",
    };

    public static IReadOnlyList<ScreenshotItem> Discover(
        GameRecord game,
        string? steamRootOverride = null,
        string? capturesDirOverride = null,
        int maxCount = 60)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<ScreenshotItem>();

        void Collect(string directory, string source, bool recursiveOneLevel, bool skipThumbnails)
        {
            try
            {
                if (!Directory.Exists(directory))
                    return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;
            }

            var pending = new Queue<(string Path, int Depth)>();
            pending.Enqueue((directory, 0));
            while (pending.Count > 0)
            {
                var (current, depth) = pending.Dequeue();
                if (skipThumbnails
                    && Path.GetFileName(current.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                        .Equals("thumbnails", StringComparison.OrdinalIgnoreCase))
                    continue;

                IEnumerable<string> files;
                try
                {
                    files = Directory.EnumerateFiles(current).ToList();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                foreach (var file in files)
                {
                    if (!Extensions.Contains(Path.GetExtension(file)))
                        continue;
                    Add(file, items, seen, source);
                }

                if (!recursiveOneLevel || depth >= 1)
                    continue;

                IEnumerable<string> children;
                try
                {
                    children = Directory.EnumerateDirectories(current).ToList();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                foreach (var child in children)
                {
                    if (skipThumbnails
                        && Path.GetFileName(child).Equals("thumbnails", StringComparison.OrdinalIgnoreCase))
                        continue;
                    pending.Enqueue((child, depth + 1));
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(game.ScreenshotsPath) && SafeExists(game.ScreenshotsPath))
            Collect(game.ScreenshotsPath, CustomSource, recursiveOneLevel: true, skipThumbnails: true);

        if (!string.IsNullOrWhiteSpace(game.PlatformAppId))
        {
            var steamRoot = steamRootOverride ?? SteamCatalog.SteamRoot();
            if (!string.IsNullOrWhiteSpace(steamRoot) && SafeExists(steamRoot))
            {
                var userdata = Path.Combine(steamRoot, "userdata");
                foreach (var userDir in SafeDirectories(userdata))
                {
                    var screenshots = Path.Combine(userDir, "760", "remote", game.PlatformAppId, "screenshots");
                    Collect(screenshots, SteamSource, recursiveOneLevel: false, skipThumbnails: true);
                }
            }
        }

        var titleKey = SteamCoverLookup.Key(game.Title);
        var folderKey = string.IsNullOrWhiteSpace(game.InstallPath)
            ? ""
            : SteamCoverLookup.Key(Path.GetFileName(game.InstallPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
        if (titleKey.Length >= 4 || folderKey.Length >= 4)
        {
            var capturesDir = capturesDirOverride
                              ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Captures");
            if (SafeExists(capturesDir))
            {
                foreach (var file in SafeFiles(capturesDir))
                {
                    if (!Extensions.Contains(Path.GetExtension(file)))
                        continue;
                    var fileKey = SteamCoverLookup.Key(Path.GetFileNameWithoutExtension(file));
                    var matched = (titleKey.Length >= 4 && fileKey.Contains(titleKey, StringComparison.Ordinal))
                                  || (folderKey.Length >= 4 && fileKey.Contains(folderKey, StringComparison.Ordinal));
                    if (matched)
                        Add(file, items, seen, CaptureSource);
                }
            }
        }

        return items
            .OrderByDescending(item => item.TakenAt)
            .Take(Math.Max(0, maxCount))
            .ToList();
    }

    private static void Add(string filePath, List<ScreenshotItem> items, HashSet<string> seen, string source)
    {
        string full;
        try
        {
            full = Path.GetFullPath(filePath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return;
        }

        if (!seen.Add(full))
            return;

        try
        {
            var info = new FileInfo(full);
            if (!info.Exists)
                return;
            items.Add(new ScreenshotItem(full, new DateTimeOffset(info.LastWriteTime), source, info.Length));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static bool SafeExists(string path)
    {
        try
        {
            return Directory.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static IEnumerable<string> SafeDirectories(string path)
    {
        try
        {
            return Directory.Exists(path) ? Directory.EnumerateDirectories(path).ToList() : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static IEnumerable<string> SafeFiles(string path)
    {
        try
        {
            return Directory.EnumerateFiles(path).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
