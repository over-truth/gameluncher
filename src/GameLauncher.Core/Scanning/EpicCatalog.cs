using System.Text.Json;
using GameLauncher.Core.Models;

namespace GameLauncher.Core.Scanning;

internal static class EpicCatalog
{
    public static SourceScan Scan()
    {
        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic",
            "EpicGamesLauncher",
            "Data",
            "Manifests");
        if (!Directory.Exists(directory))
            return SourceScan.Empty;

        var games = new List<DetectedGame>();
        var errors = new List<string>();
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(directory, "*.item").ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SourceScan([], [$"Epic 清单目录读不了：{ex.Message}"]);
        }

        foreach (var file in files)
        {
            try
            {
                var game = ReadManifest(file);
                if (game is not null)
                    games.Add(game);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                errors.Add($"Epic 清单 {Path.GetFileName(file)}：{ex.Message}");
            }
        }

        return new SourceScan(games, errors);
    }

    public static DetectedGame? ReadManifest(string manifestPath)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var root = document.RootElement;
        if (Bool(root, "bIsIncompleteInstall"))
            return null;

        var install = String(root, "InstallLocation");
        var title = String(root, "DisplayName");
        var executable = String(root, "LaunchExecutable");
        if (string.IsNullOrWhiteSpace(install) || string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(executable))
            return null;
        if (!Directory.Exists(install))
            return null;

        var exePath = Path.IsPathRooted(executable)
            ? executable
            : Path.GetFullPath(Path.Combine(install, executable));
        var ns = String(root, "CatalogNamespace");
        var catalogId = String(root, "CatalogItemId");
        var appName = String(root, "AppName");
        string? platformId = null;
        if (!string.IsNullOrWhiteSpace(ns) && !string.IsNullOrWhiteSpace(catalogId) && !string.IsNullOrWhiteSpace(appName))
            platformId = $"{ns}:{catalogId}:{appName}";

        return new DetectedGame
        {
            Title = title,
            Platform = GamePlatform.Epic,
            InstallPath = install,
            ExecutablePath = File.Exists(exePath) ? exePath : null,
            WorkingDirectory = File.Exists(exePath) ? Path.GetDirectoryName(exePath) : install,
            PlatformAppId = platformId,
            Arguments = String(root, "LaunchCommand"),
            Confidence = DetectionConfidence.High,
        };
    }

    private static string? String(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool Bool(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
