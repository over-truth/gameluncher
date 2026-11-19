using System.Xml.Linq;
using GameLauncher.Core.Models;

namespace GameLauncher.Core.Scanning;

internal static class XboxCatalog
{
    public static SourceScan Scan()
    {
        var games = new List<DetectedGame>();
        var errors = new List<string>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (!drive.IsReady || drive.DriveType != DriveType.Fixed)
                continue;

            var root = Path.Combine(drive.RootDirectory.FullName, "XboxGames");
            if (!Directory.Exists(root))
                continue;

            IEnumerable<string> folders;
            try
            {
                folders = Directory.EnumerateDirectories(root).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add($"Xbox 目录 {root}：{ex.Message}");
                continue;
            }

            foreach (var folder in folders)
            {
                var config = Path.Combine(folder, "MicrosoftGame.config");
                if (!File.Exists(config))
                    config = Path.Combine(folder, "Content", "MicrosoftGame.config");
                if (!File.Exists(config))
                    continue;

                try
                {
                    var game = ReadConfig(config, folder);
                    if (game is not null)
                        games.Add(game);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
                {
                    errors.Add($"Xbox 配置 {folder}：{ex.Message}");
                }
            }
        }

        return new SourceScan(games, errors);
    }

    public static DetectedGame? ReadConfig(string configPath, string? installOverride = null)
    {
        var document = XDocument.Load(configPath);
        var root = document.Root;
        if (root is null || !string.Equals(root.Name.LocalName, "Game", StringComparison.OrdinalIgnoreCase))
            return null;

        var configDir = Path.GetDirectoryName(configPath)!;
        var install = installOverride ?? (string.Equals(Path.GetFileName(configDir), "Content", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(configDir) ?? configDir
            : configDir);

        var visuals = root.Elements().FirstOrDefault(element => element.Name.LocalName == "ShellVisuals");
        var title = visuals?.Attribute("DefaultDisplayName")?.Value;
        if (string.IsNullOrWhiteSpace(title))
            title = Path.GetFileName(install);

        var identity = root.Elements().FirstOrDefault(element => element.Name.LocalName == "Identity");
        var appId = identity?.Attribute("Name")?.Value;

        var executable = root.Descendants()
            .Where(element => element.Name.LocalName == "Executable")
            .OrderByDescending(element => string.Equals((string?)element.Attribute("Id"), "Game", StringComparison.OrdinalIgnoreCase))
            .Select(element => (string?)element.Attribute("Name"))
            .FirstOrDefault(name => !string.IsNullOrWhiteSpace(name));

        string? exePath = null;
        if (!string.IsNullOrWhiteSpace(executable))
        {
            var relative = executable.Replace('/', Path.DirectorySeparatorChar);
            var candidates = new[]
            {
                Path.GetFullPath(Path.Combine(configDir, relative)),
                Path.GetFullPath(Path.Combine(install, relative)),
            };
            exePath = candidates.FirstOrDefault(File.Exists);
        }

        return new DetectedGame
        {
            Title = title,
            Platform = GamePlatform.Xbox,
            InstallPath = install,
            ExecutablePath = exePath,
            WorkingDirectory = exePath is null ? install : Path.GetDirectoryName(exePath),
            PlatformAppId = appId,
            Confidence = DetectionConfidence.High,
        };
    }
}
