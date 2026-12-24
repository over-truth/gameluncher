using GameLauncher.Core.Data;
using GameLauncher.Core.Models;

namespace GameLauncher.Core.Scanning;

public static class LibraryMaintenance
{
    /// <returns>True when any record was deleted or updated.</returns>
    public static bool Repair(LibraryRepository library)
    {
        var changed = false;
        foreach (var game in library.ListGames().ToList())
        {
            if (ToolFilter.IsInstalledTool(game.Title, game.InstallPath))
            {
                library.DeleteGame(game.Id);
                changed = true;
            }
        }

        foreach (var game in library.ListGames().ToList())
        {
            if (!string.IsNullOrWhiteSpace(game.PlatformAppId))
                continue;
            var appId = SteamCatalog.FindAppId(game.InstallPath);
            if (!string.IsNullOrWhiteSpace(appId))
            {
                library.UpdateIdentity(game.Id, GamePlatform.Steam, appId);
                changed = true;
            }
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
            {
                library.DeleteGame(extra.Id);
                changed = true;
            }
        }

        return changed;
    }
}
