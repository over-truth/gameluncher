using GameLauncher.Core.Models;

namespace GameLauncher.Core.Launching;

public static class PlatformLaunch
{
    public static string SteamArguments(string appId, string? extra)
    {
        var id = appId.Trim();
        if (string.IsNullOrWhiteSpace(extra))
            return $"-applaunch {id}";
        return $"-applaunch {id} {extra.Trim()}";
    }

    public static string? EpicUri(string? platformAppId)
    {
        if (string.IsNullOrWhiteSpace(platformAppId))
            return null;
        var parts = platformAppId.Split(':');
        if (parts.Length != 3 || parts.Any(string.IsNullOrWhiteSpace))
            return null;
        var joined = string.Join("%3A", parts.Select(Uri.EscapeDataString));
        return $"com.epicgames.launcher://apps/{joined}?action=launch&silent=true";
    }

    public static string GogUri(string gameId) => $"goggalaxy://openGameView/{gameId.Trim()}";

    public static string Describe(GameRecord game, LaunchProfileRecord profile)
    {
        if (profile.Kind == LaunchKind.Platform)
        {
            return game.Platform switch
            {
                GamePlatform.Steam => $"steam.exe {SteamArguments(game.PlatformAppId ?? "?", profile.Arguments)}",
                GamePlatform.Epic => "通过 Epic 启动器打开。这条路径不会附带下面的自定义参数。",
                GamePlatform.Gog => GogUri(game.PlatformAppId ?? "?"),
                _ => "这个平台没有单独的启动协议，会改为直接运行。",
            };
        }

        var exe = profile.ExecutablePath ?? game.ExecutablePath ?? "（还没指定 exe）";
        return string.IsNullOrWhiteSpace(profile.Arguments) ? exe : $"{exe} {profile.Arguments.Trim()}";
    }
}
