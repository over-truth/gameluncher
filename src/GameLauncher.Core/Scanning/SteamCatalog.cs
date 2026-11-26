using GameLauncher.Core.Models;
using Microsoft.Win32;

namespace GameLauncher.Core.Scanning;

public static class SteamCatalog
{
    private const string RedistributableAppId = "228980";

    public static string? SteamRoot()
    {
        var registryCandidates = new List<string?>();

        using (var userKey = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
            registryCandidates.Add(userKey?.GetValue("SteamPath") as string);

        foreach (var subKey in new[] { @"SOFTWARE\WOW6432Node\Valve\Steam", @"SOFTWARE\Valve\Steam" })
        {
            using var localKey = Registry.LocalMachine.OpenSubKey(subKey);
            registryCandidates.Add(localKey?.GetValue("InstallPath") as string);
        }

        foreach (var candidate in registryCandidates)
        {
            var path = Normalize(candidate);
            if (path is not null)
                return path;
        }

        foreach (var candidate in new[] { @"C:\Program Files (x86)\Steam", @"C:\Program Files\Steam" })
        {
            var path = Normalize(candidate);
            if (path is null)
                continue;
            try
            {
                if (File.Exists(Path.Combine(path, "steam.exe")))
                    return path;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
            {
            }
        }

        return null;
    }

    private static string? Normalize(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
            return null;
        var path = candidate.Replace('/', Path.DirectorySeparatorChar);
        try
        {
            return Directory.Exists(path) ? path : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    public static string? SteamExe()
    {
        var root = SteamRoot();
        if (root is null)
            return null;
        var exe = Path.Combine(root, "steam.exe");
        return File.Exists(exe) ? exe : null;
    }

    internal static SourceScan Scan()
    {
        var root = SteamRoot();
        if (root is null || !Directory.Exists(root))
            return SourceScan.Empty;

        var errors = new List<string>();
        var libraries = ReadLibraries(root, errors);
        var games = new List<DetectedGame>();
        foreach (var library in libraries)
        {
            var steamApps = Path.Combine(library, "steamapps");
            if (!Directory.Exists(steamApps))
                continue;

            IEnumerable<string> manifests;
            try
            {
                manifests = Directory.EnumerateFiles(steamApps, "appmanifest_*.acf").ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add($"Steam 库 {steamApps} 读不了：{ex.Message}");
                continue;
            }

            foreach (var manifest in manifests)
            {
                try
                {
                    var game = ReadManifest(manifest, steamApps);
                    if (game is not null)
                        games.Add(game);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
                {
                    errors.Add($"Steam 清单 {Path.GetFileName(manifest)}：{ex.Message}");
                }
            }
        }

        return new SourceScan(games, errors);
    }

    private static DetectedGame? ReadManifest(string manifestPath, string steamApps)
    {
        var root = VdfParser.Parse(File.ReadAllText(manifestPath));
        var state = root.Child("AppState") ?? root;
        var appId = state.Get("appid");
        var name = state.Get("name");
        var installDir = state.Get("installdir");
        if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(installDir))
            return null;
        if (appId == RedistributableAppId || name.Contains("Redistributable", StringComparison.OrdinalIgnoreCase))
            return null;

        var flags = state.Get("StateFlags");
        if (int.TryParse(flags, out var flagValue) && (flagValue & 4) == 0)
            return null;

        var installPath = Path.Combine(steamApps, "common", installDir);
        if (!Directory.Exists(installPath))
            return null;

        return new DetectedGame
        {
            Title = name,
            Platform = GamePlatform.Steam,
            InstallPath = installPath,
            PlatformAppId = appId,
            Confidence = DetectionConfidence.High,
        };
    }

    private static List<string> ReadLibraries(string steamRoot, List<string> errors)
    {
        var libraries = new List<string> { steamRoot };
        foreach (var relative in new[] { Path.Combine("steamapps", "libraryfolders.vdf"), Path.Combine("config", "libraryfolders.vdf") })
        {
            var file = Path.Combine(steamRoot, relative);
            if (!File.Exists(file))
                continue;

            try
            {
                var root = VdfParser.Parse(File.ReadAllText(file));
                var folders = root.Child("libraryfolders") ?? root;
                foreach (var child in folders.Children.Values)
                {
                    var path = child.Value ?? child.Get("path");
                    if (string.IsNullOrWhiteSpace(path))
                        continue;
                    libraries.Add(path.Replace('/', Path.DirectorySeparatorChar));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add($"Steam 库列表 {file}：{ex.Message}");
            }
        }

        return libraries
            .Select(PathNormalizer.Normalize)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(Directory.Exists)
            .ToList();
    }

    public static DetectedGame WithSteamIdentity(DetectedGame game)
    {
        if (!string.IsNullOrWhiteSpace(game.PlatformAppId) && game.Platform == GamePlatform.Steam)
            return game;
        var appId = FindAppId(game.InstallPath);
        if (appId is null || appId == RedistributableAppId)
            return game;
        return game with
        {
            Platform = GamePlatform.Steam,
            PlatformAppId = appId,
            Confidence = DetectionConfidence.High,
        };
    }

    public static string? FindAppId(string installPath)
    {
        try
        {
            var current = new DirectoryInfo(installPath);
            while (current?.Parent is not null)
            {
                if (current.Parent.Name.Equals("common", StringComparison.OrdinalIgnoreCase)
                    && current.Parent.Parent?.Name.Equals("steamapps", StringComparison.OrdinalIgnoreCase) == true)
                    return ReadInstallDir(current.Parent.Parent.FullName, current.Name);
                current = current.Parent;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }

        return null;
    }

    private static readonly Dictionary<string, Dictionary<string, string>> InstallDirs = new(StringComparer.OrdinalIgnoreCase);

    private static string? ReadInstallDir(string steamApps, string folderName)
    {
        if (!InstallDirs.TryGetValue(steamApps, out var map))
        {
            map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(steamApps))
            {
                foreach (var manifest in Directory.EnumerateFiles(steamApps, "appmanifest_*.acf"))
                {
                    try
                    {
                        var state = VdfParser.Parse(File.ReadAllText(manifest)).Child("AppState");
                        var folder = state?.Get("installdir");
                        var appId = state?.Get("appid");
                        if (!string.IsNullOrWhiteSpace(folder) && !string.IsNullOrWhiteSpace(appId))
                            map[folder] = appId;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                    }
                }
            }

            InstallDirs[steamApps] = map;
        }

        return map.TryGetValue(folderName, out var id) ? id : null;
    }
}

internal sealed record SourceScan(IReadOnlyList<DetectedGame> Games, IReadOnlyList<string> Errors)
{
    public static SourceScan Empty { get; } = new([], []);
}
