using GameLauncher.Core.Data;
using GameLauncher.Core.Models;

namespace GameLauncher.Core.Scanning;

public static class LibraryMaintenance
{
    public static void Repair(LibraryRepository library)
    {
        foreach (var game in library.ListGames().ToList())
        {
            if (ToolFilter.IsInstalledTool(game.Title, game.InstallPath))
                library.DeleteGame(game.Id);
        }

        foreach (var game in library.ListGames().ToList())
        {
            if (!string.IsNullOrWhiteSpace(game.PlatformAppId))
                continue;
            var appId = SteamCatalog.FindAppId(game.InstallPath);
            if (!string.IsNullOrWhiteSpace(appId))
                library.UpdateIdentity(game.Id, GamePlatform.Steam, appId);
        }

        foreach (var group in library.ListGames()
                     .Where(game => !string.IsNullOrWhiteSpace(game.PlatformAppId))
                     .GroupBy(game => game.PlatformAppId!, StringComparer.OrdinalIgnoreCase))
        {
            var ranked = group
                .OrderByDescending(game => !string.IsNullOrWhiteSpace(game.CoverPath))
                .ThenBy(game => game.InstallPath.Length)
                .ToList();
            foreach (var extra in ranked.Skip(1))
                library.DeleteGame(extra.Id);
        }
    }
}
