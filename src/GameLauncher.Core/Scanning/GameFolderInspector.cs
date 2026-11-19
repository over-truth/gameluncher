using GameLauncher.Core.Models;

namespace GameLauncher.Core.Scanning;

internal static class GameFolderInspector
{
    private static readonly HashSet<string> SkipNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "windows", "$recycle.bin", "system volume information", "recovery", "perflogs",
        "programdata", "msocache", "windowsapps", "winsxs", "assembly", "installer",
        "node_modules", ".git", ".vs", ".svn", "appdata", "packages", "nuget",
        "config.msi", "$windows.~bt", "$winreagent", "system32", "syswow64",
        "microsoft.net", "reference assemblies", "temp", "tmp", "_commonredist",
        "redist", "directx", "dotnetfx", "vcredist", "easyanticheat",
    };

    private static readonly HashSet<string> BinNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "binaries", "win64", "win32", "x64", "x86", "bin64", "retail", "wingdk",
    };

    private static readonly string[] ProbeRelative =
    [
        "Binaries/Win64",
        "Binaries/WinGDK",
        "bin",
        "bin/x64",
        "bin/Win64",
        "x64",
        "Win64",
        "Retail",
    ];

    public static bool ShouldEnter(string directory)
    {
        var name = Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(name) || SkipNames.Contains(name) || name[0] is '.' or '$')
            return false;
        if (name.EndsWith("_Data", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Plugins", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Plugin", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Engine", StringComparison.OrdinalIgnoreCase)
            || ToolFilter.IsToolName(name))
            return false;
        if (directory.Contains(@"\Windows Kits\", StringComparison.OrdinalIgnoreCase)
            || directory.Contains(@"\Microsoft Visual Studio\", StringComparison.OrdinalIgnoreCase)
            || directory.Contains(@"\Microsoft Office\", StringComparison.OrdinalIgnoreCase))
            return false;

        try
        {
            var attributes = File.GetAttributes(directory);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
                return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        return true;
    }

    public static DetectedGame? Inspect(string directory)
    {
        try
        {
            var direct = InspectExact(directory);
            if (direct is not null)
                return direct;

            foreach (var relative in ProbeRelative)
            {
                var nested = Path.Combine(directory, relative.Replace('/', Path.DirectorySeparatorChar));
                if (!Directory.Exists(nested))
                    continue;
                var found = InspectExact(nested, directory);
                if (found is null)
                    continue;
                return Adopt(found, directory);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return null;
    }

    private static DetectedGame Adopt(DetectedGame found, string parent)
    {
        var manifestNamed = found.Platform is GamePlatform.Gog or GamePlatform.Xbox or GamePlatform.Epic
            || found.Platform == GamePlatform.Steam && !string.IsNullOrWhiteSpace(found.PlatformAppId);
        return found with
        {
            InstallPath = parent,
            Title = manifestNamed ? found.Title : CleanTitle(Path.GetFileName(parent)),
            WorkingDirectory = found.WorkingDirectory ?? parent,
        };
    }

    private static DetectedGame? InspectExact(string directory, string? installRoot = null)
    {
        var namedFolder = installRoot ?? directory;
        if (ToolFilter.IsInstalledTool(Path.GetFileName(namedFolder), namedFolder))
            return null;
        var entries = Capture(directory);
        if (entries is null)
            return null;

        var gogInfo = entries.Files.FirstOrDefault(file =>
        {
            var name = Path.GetFileName(file);
            return name.StartsWith("goggame-", StringComparison.OrdinalIgnoreCase) &&
                   name.EndsWith(".info", StringComparison.OrdinalIgnoreCase);
        });
        if (gogInfo is not null)
        {
            try
            {
                var gog = GogCatalog.ReadInfoFile(gogInfo);
                if (gog is not null)
                    return gog;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                // 继续用目录名兜底。
            }
        }

        var xboxConfig = entries.Files.FirstOrDefault(file =>
            string.Equals(Path.GetFileName(file), "MicrosoftGame.config", StringComparison.OrdinalIgnoreCase));
        if (xboxConfig is not null)
        {
            try
            {
                var xbox = XboxCatalog.ReadConfig(xboxConfig);
                if (xbox is not null)
                    return xbox;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
            {
            }
        }

        if (entries.Directories.Any(dir => string.Equals(Path.GetFileName(dir), ".egstore", StringComparison.OrdinalIgnoreCase)))
        {
            var exe = PickExe(entries.Files, directory);
            return Standalone(directory, exe, GamePlatform.Epic, null, DetectionConfidence.High);
        }

        var steamAppId = entries.Files.FirstOrDefault(file =>
            string.Equals(Path.GetFileName(file), "steam_appid.txt", StringComparison.OrdinalIgnoreCase));
        var steamApi = entries.Files.Any(file =>
        {
            var name = Path.GetFileName(file);
            return name.Equals("steam_api64.dll", StringComparison.OrdinalIgnoreCase) ||
                   name.Equals("steam_api.dll", StringComparison.OrdinalIgnoreCase);
        });
        if (steamAppId is not null || steamApi)
        {
            string? appId = null;
            if (steamAppId is not null)
            {
                try
                {
                    appId = File.ReadAllText(steamAppId).Trim();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    appId = null;
                }
            }

            var exe = PickExe(entries.Files, namedFolder);
            var confidence = string.IsNullOrWhiteSpace(appId) && exe is null
                ? DetectionConfidence.Low
                : DetectionConfidence.High;
            return Standalone(namedFolder, exe, GamePlatform.Steam, appId, confidence);
        }

        var picked = PickExe(entries.Files, namedFolder);
        if (picked is null || ToolFilter.IsToolName(Path.GetFileNameWithoutExtension(picked)))
            return null;

        var folder = Path.GetFileName(namedFolder);
        if (IsContainerName(folder))
            return null;

        var matched = NamesMatch(Path.GetFileNameWithoutExtension(picked), folder);
        var payload = ClassifyPayload(namedFolder, entries, directory);
        var inSteamLibrary = IsDirectChildOf(namedFolder, "common") && IsDirectChildOf(Path.GetDirectoryName(namedFolder) ?? "", "steamapps");
        var inWeGame = IsDirectChildOf(namedFolder, "WeGameApps");
        if (!matched && payload != PayloadKind.Strong && !inSteamLibrary && !inWeGame)
            return null;
        if (payload == PayloadKind.None && !inSteamLibrary && !inWeGame)
            return null;

        var rank = payload == PayloadKind.Strong || inSteamLibrary || inWeGame
            ? DetectionConfidence.High
            : DetectionConfidence.Low;
        return Standalone(namedFolder, picked, GamePlatform.Standalone, null, rank);
    }

    private enum PayloadKind { None, Weak, Strong }

    private static PayloadKind ClassifyPayload(string root, Snapshot exeEntries, string exeDirectory)
    {
        var kind = PayloadOf(exeEntries);
        if (kind == PayloadKind.Strong)
            return kind;
        if (!string.Equals(PathNormalizer.Normalize(root), PathNormalizer.Normalize(exeDirectory), StringComparison.OrdinalIgnoreCase))
        {
            var rootEntries = Capture(root);
            if (rootEntries is not null)
                kind = Max(kind, PayloadOf(rootEntries));
        }

        return kind;
    }

    private static PayloadKind PayloadOf(Snapshot entries)
    {
        if (entries.Directories.Any(dir => Path.GetFileName(dir).EndsWith("_Data", StringComparison.OrdinalIgnoreCase))
            || entries.Files.Any(file => Path.GetFileName(file).Contains("Shipping", StringComparison.OrdinalIgnoreCase)))
            return PayloadKind.Strong;
        if (entries.Directories.Any(dir => IsContentFolder(Path.GetFileName(dir))))
            return PayloadKind.Weak;
        return PayloadKind.None;
    }

    private static bool IsContentFolder(string name)
        => name.Equals("Content", StringComparison.OrdinalIgnoreCase)
           || name.Equals("Paks", StringComparison.OrdinalIgnoreCase)
           || name.Equals("Movies", StringComparison.OrdinalIgnoreCase)
           || name.Equals("Engine", StringComparison.OrdinalIgnoreCase);

    private static PayloadKind Max(PayloadKind left, PayloadKind right) => (PayloadKind)Math.Max((int)left, (int)right);

    private static bool IsDirectChildOf(string directory, string parentName)
    {
        var parent = Path.GetDirectoryName(directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return parent is not null && Path.GetFileName(parent).Equals(parentName, StringComparison.OrdinalIgnoreCase);
    }

    private static DetectedGame Standalone(
        string directory,
        string? exe,
        GamePlatform platform,
        string? appId,
        DetectionConfidence confidence)
    {
        var install = directory;
        if (BinNames.Contains(Path.GetFileName(directory)))
        {
            var parent = Path.GetDirectoryName(directory);
            if (!string.IsNullOrEmpty(parent))
                install = parent;
        }

        var title = CleanTitle(Path.GetFileName(install));
        if (string.IsNullOrWhiteSpace(title))
            title = CleanTitle(Path.GetFileName(directory));

        return new DetectedGame
        {
            Title = title,
            Platform = platform,
            InstallPath = install,
            ExecutablePath = exe,
            WorkingDirectory = exe is null ? install : Path.GetDirectoryName(exe),
            PlatformAppId = string.IsNullOrWhiteSpace(appId) ? null : appId,
            Confidence = confidence,
        };
    }

    private static Snapshot? Capture(string directory)
    {
        try
        {
            var files = new List<string>();
            var directories = new List<string>();
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                if (Directory.Exists(entry))
                    directories.Add(entry);
                else
                    files.Add(entry);
            }

            return new Snapshot(files, directories);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? PickExe(IReadOnlyList<string> files, string directory)
    {
        var exes = files
            .Where(file => file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            .Where(file => !IsIgnoredExecutable(Path.GetFileName(file)))
            .ToList();
        if (exes.Count == 0)
            return null;

        var folder = Path.GetFileName(directory);
        var match = exes.FirstOrDefault(file => NamesMatch(Path.GetFileNameWithoutExtension(file), folder));
        if (match is not null)
            return match;

        var shipping = exes.FirstOrDefault(file =>
            Path.GetFileName(file).Contains("Shipping", StringComparison.OrdinalIgnoreCase));
        if (shipping is not null)
            return shipping;

        if (exes.Count == 1)
            return exes[0];

        return exes.OrderByDescending(SafeLength).First();
    }

    private static bool IsIgnoredExecutable(string fileName)
    {
        var name = fileName.ToLowerInvariant();
        string[] blocked =
        [
            "unins", "uninstall", "setup", "redist", "vcredist", "dxsetup",
            "crashhandler", "crashreport", "crashsender", "unitycrashhandler",
            "easyanticheat", "eac_launcher", "battleye", "touchup", "createdump",
            "notification_helper", "steamerror",
        ];
        return blocked.Any(name.Contains);
    }

    private static bool IsContainerName(string name)
        => name.Equals("steamapps", StringComparison.OrdinalIgnoreCase)
           || name.Equals("common", StringComparison.OrdinalIgnoreCase)
           || name.Equals("XboxGames", StringComparison.OrdinalIgnoreCase)
           || name.Equals("Epic Games", StringComparison.OrdinalIgnoreCase)
           || name.Equals("Program Files", StringComparison.OrdinalIgnoreCase)
           || name.Equals("Program Files (x86)", StringComparison.OrdinalIgnoreCase);

    internal static bool NamesMatch(string exeName, string folderName)
    {
        var left = Key(exeName);
        var right = Key(folderName);
        if (left.Length < 2 || right.Length < 2)
            return false;
        return left.Contains(right, StringComparison.Ordinal) || right.Contains(left, StringComparison.Ordinal);
    }

    internal static string CleanTitle(string folder)
    {
        var chars = folder.Select(ch => ch is '_' or '.' ? ' ' : ch).ToArray();
        var text = new string(chars);
        while (text.Contains("  ", StringComparison.Ordinal))
            text = text.Replace("  ", " ", StringComparison.Ordinal);
        return text.Trim();
    }

    private static string Key(string value)
    {
        var chars = value.Where(char.IsLetterOrDigit).ToArray();
        return new string(chars).ToLowerInvariant();
    }

    private static long SafeLength(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private sealed record Snapshot(List<string> Files, List<string> Directories);
}
