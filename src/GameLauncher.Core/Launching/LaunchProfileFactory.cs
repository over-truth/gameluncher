using GameLauncher.Core.Models;

namespace GameLauncher.Core.Launching;

internal static class LaunchProfileFactory
{
    public static List<LaunchProfileRecord> Create(Guid gameId, DetectedGame game)
    {
        var profiles = new List<LaunchProfileRecord>();
        if (game.Platform is GamePlatform.Steam or GamePlatform.Epic or GamePlatform.Gog &&
            !string.IsNullOrWhiteSpace(game.PlatformAppId))
        {
            profiles.Add(new LaunchProfileRecord
            {
                Id = Guid.NewGuid(),
                GameId = gameId,
                Name = game.Platform switch
                {
                    GamePlatform.Steam => "通过 Steam 启动",
                    GamePlatform.Epic => "通过 Epic 启动",
                    _ => "通过 GOG 启动",
                },
                Kind = LaunchKind.Platform,
                Arguments = game.Platform == GamePlatform.Steam ? game.Arguments ?? "" : "",
                IsDefault = game.Platform is GamePlatform.Steam or GamePlatform.Epic,
            });
        }

        if (!string.IsNullOrWhiteSpace(game.ExecutablePath))
        {
            var preferDirect = game.Platform is GamePlatform.Gog or GamePlatform.Xbox or GamePlatform.Standalone or GamePlatform.Unknown;
            profiles.Add(new LaunchProfileRecord
            {
                Id = Guid.NewGuid(),
                GameId = gameId,
                Name = "直接运行",
                Kind = LaunchKind.Executable,
                Arguments = game.Arguments ?? "",
                ExecutablePath = game.ExecutablePath,
                WorkingDirectory = game.WorkingDirectory ?? Path.GetDirectoryName(game.ExecutablePath),
                IsDefault = preferDirect || profiles.Count == 0,
            });
        }

        if (profiles.Count == 0)
        {
            profiles.Add(new LaunchProfileRecord
            {
                Id = Guid.NewGuid(),
                GameId = gameId,
                Name = "直接运行",
                Kind = LaunchKind.Executable,
                Arguments = "",
                WorkingDirectory = game.InstallPath,
                IsDefault = true,
            });
        }

        if (profiles.Count(profile => profile.IsDefault) != 1)
        {
            var preferred = game.Platform is GamePlatform.Gog or GamePlatform.Xbox or GamePlatform.Standalone or GamePlatform.Unknown
                ? profiles.FirstOrDefault(profile => profile.Kind == LaunchKind.Executable) ?? profiles[0]
                : profiles.FirstOrDefault(profile => profile.Kind == LaunchKind.Platform) ?? profiles[0];
            foreach (var profile in profiles)
                profile.IsDefault = ReferenceEquals(profile, preferred);
        }

        return profiles;
    }
}
