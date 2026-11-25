namespace GameLauncher.Core.Models;

public static class InstallStatus
{
    public static bool IsPresent(GameRecord game)
    {
        if (FileExists(game.ExecutablePath))
            return true;

        var launchedByStore = game.Platform is GamePlatform.Steam or GamePlatform.Epic or GamePlatform.Gog or GamePlatform.Xbox
            && !string.IsNullOrWhiteSpace(game.PlatformAppId);
        return launchedByStore && DirectoryExists(game.InstallPath);
    }

    private static bool FileExists(string? path)
        => !string.IsNullOrWhiteSpace(path) && File.Exists(path);

    private static bool DirectoryExists(string? path)
        => !string.IsNullOrWhiteSpace(path) && Directory.Exists(path);
}
