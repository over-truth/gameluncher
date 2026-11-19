using System.Text.Json;
using GameLauncher.Core.Models;
using Microsoft.Win32;

namespace GameLauncher.Core.Scanning;

internal static class GogCatalog
{
    public static SourceScan Scan()
    {
        var games = new Dictionary<string, DetectedGame>(StringComparer.OrdinalIgnoreCase);
        var errors = new List<string>();
        ReadHive(RegistryView.Registry32, games, errors);
        ReadHive(RegistryView.Registry64, games, errors);
        return new SourceScan(games.Values.ToList(), errors);
    }

    public static DetectedGame? ReadInfoFile(string infoPath)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(infoPath));
        var root = document.RootElement;
        var install = Path.GetDirectoryName(infoPath);
        if (string.IsNullOrWhiteSpace(install))
            return null;

        var title = String(root, "name") ?? Path.GetFileName(install);
        var gameId = String(root, "gameId");
        string? exe = null;
        string? arguments = null;
        string? working = null;
        if (root.TryGetProperty("playTasks", out var tasks) && tasks.ValueKind == JsonValueKind.Array)
        {
            JsonElement? chosen = null;
            foreach (var task in tasks.EnumerateArray())
            {
                var category = String(task, "category");
                if (!string.Equals(category, "game", StringComparison.OrdinalIgnoreCase))
                    continue;
                chosen ??= task;
                if (task.TryGetProperty("isPrimary", out var primary) && primary.ValueKind == JsonValueKind.True)
                {
                    chosen = task;
                    break;
                }
            }

            if (chosen is JsonElement taskElement)
            {
                var relative = String(taskElement, "path");
                if (!string.IsNullOrWhiteSpace(relative))
                {
                    exe = Path.IsPathRooted(relative) ? relative : Path.GetFullPath(Path.Combine(install, relative));
                }

                arguments = String(taskElement, "arguments");
                var work = String(taskElement, "workingDir");
                working = string.IsNullOrWhiteSpace(work) || work == "."
                    ? (exe is null ? install : Path.GetDirectoryName(exe))
                    : Path.IsPathRooted(work) ? work : Path.GetFullPath(Path.Combine(install, work));
            }
        }

        return new DetectedGame
        {
            Title = title,
            Platform = GamePlatform.Gog,
            InstallPath = install,
            ExecutablePath = exe is not null && File.Exists(exe) ? exe : null,
            WorkingDirectory = working ?? install,
            PlatformAppId = gameId,
            Arguments = arguments,
            Confidence = DetectionConfidence.High,
        };
    }

    private static void ReadHive(RegistryView view, Dictionary<string, DetectedGame> games, List<string> errors)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var root = baseKey.OpenSubKey(@"SOFTWARE\GOG.com\Games");
            if (root is null)
                return;

            foreach (var subName in root.GetSubKeyNames())
            {
                using var gameKey = root.OpenSubKey(subName);
                if (gameKey is null)
                    continue;
                var game = ReadKey(gameKey, subName);
                if (game is null)
                    continue;
                games[PathNormalizer.Normalize(game.InstallPath)] = game;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            errors.Add($"GOG 注册表：{ex.Message}");
        }
    }

    private static DetectedGame? ReadKey(RegistryKey key, string fallbackId)
    {
        var install = key.GetValue("path") as string;
        var title = key.GetValue("gameName") as string;
        if (string.IsNullOrWhiteSpace(install) || !Directory.Exists(install))
            return null;

        string? info = null;
        try
        {
            info = Directory.EnumerateFiles(install, "goggame-*.info").FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            info = null;
        }

        if (info is not null)
        {
            try
            {
                var fromInfo = ReadInfoFile(info);
                if (fromInfo is not null)
                    return fromInfo;
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                // 注册表里的字段仍然可用。
            }
        }

        var exeValue = key.GetValue("exe") as string;
        string? exe = null;
        if (!string.IsNullOrWhiteSpace(exeValue))
        {
            exe = Path.IsPathRooted(exeValue) ? exeValue : Path.GetFullPath(Path.Combine(install, exeValue));
            if (!File.Exists(exe))
                exe = null;
        }

        var work = key.GetValue("workingDir") as string;
        var arguments = key.GetValue("launchCommand") as string ?? key.GetValue("launchParam") as string;
        var gameId = key.GetValue("gameID") as string ?? fallbackId;

        return new DetectedGame
        {
            Title = string.IsNullOrWhiteSpace(title) ? Path.GetFileName(install) : title,
            Platform = GamePlatform.Gog,
            InstallPath = install,
            ExecutablePath = exe,
            WorkingDirectory = string.IsNullOrWhiteSpace(work) ? install : work,
            PlatformAppId = gameId,
            Arguments = arguments,
            Confidence = DetectionConfidence.High,
        };
    }

    private static string? String(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
