using GameLauncher.Core.Data;
using GameLauncher.Core.Metadata;
using GameLauncher.Core.Models;
using GameLauncher.Core.Scanning;

namespace GameLauncher.Core.Storage;

public sealed record DuplicateGroup(
    string Key,
    string DisplayTitle,
    GameRecord RecommendedPrimary,
    IReadOnlyList<GameRecord> Duplicates);

public sealed record LibraryHealthReport(
    int TotalGames,
    IReadOnlyList<GameRecord> MissingGames,
    IReadOnlyList<DuplicateGroup> DuplicateGroups,
    IReadOnlyList<GameRecord> MissingArtworkGames);

public static class LibraryHealthService
{
    public static LibraryHealthReport Analyze(LibraryRepository library)
    {
        var games = library.ListGames().Where(game => !game.IsHidden).ToList();

        var missing = games
            .Where(game => !InstallStatus.IsPresent(game))
            .OrderBy(game => game.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var duplicateGroups = new List<DuplicateGroup>();
        foreach (var group in games
                     .Select(game => (Game: game, Key: SteamCoverLookup.Key(game.Title)))
                     .Where(item => item.Key.Length >= 3)
                     .GroupBy(item => item.Key, StringComparer.OrdinalIgnoreCase))
        {
            var members = group.Select(item => item.Game).ToList();
            if (members.Count <= 1)
                continue;

            var ordered = members.OrderBy(game => game, GameRankComparer.Instance).ToList();
            duplicateGroups.Add(new DuplicateGroup(
                group.Key,
                ordered[0].Title,
                ordered[0],
                ordered.Skip(1).ToList()));
        }

        duplicateGroups = duplicateGroups
            .OrderByDescending(group => group.Duplicates.Count)
            .ThenBy(group => group.DisplayTitle, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var missingArtwork = games
            .Where(game => string.IsNullOrWhiteSpace(game.CoverPath))
            .OrderBy(game => game.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        return new LibraryHealthReport(games.Count, missing, duplicateGroups, missingArtwork);
    }

    public static IReadOnlyList<DetectedGame> FindNewPlatformGames(LibraryRepository library, ScanBatch batch)
    {
        var existing = library.ListGames();
        var knownPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var knownAppIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var game in existing)
        {
            if (!string.IsNullOrWhiteSpace(game.InstallPath))
                knownPaths.Add(PathNormalizer.Normalize(game.InstallPath));
            if (!string.IsNullOrWhiteSpace(game.PlatformAppId))
                knownAppIds.Add(game.PlatformAppId);
        }

        var fresh = new List<DetectedGame>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenAppIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in batch.Games)
        {
            var path = string.IsNullOrWhiteSpace(candidate.InstallPath)
                ? ""
                : PathNormalizer.Normalize(candidate.InstallPath);
            var hasPath = path.Length > 0 && knownPaths.Contains(path);
            var hasAppId = !string.IsNullOrWhiteSpace(candidate.PlatformAppId)
                           && knownAppIds.Contains(candidate.PlatformAppId);
            if (hasPath || hasAppId)
                continue;

            if (!seenPaths.Add(path) && path.Length > 0)
                continue;
            if (!string.IsNullOrWhiteSpace(candidate.PlatformAppId) && !seenAppIds.Add(candidate.PlatformAppId))
                continue;

            fresh.Add(candidate);
        }

        return fresh;
    }

    private sealed class GameRankComparer : IComparer<GameRecord>
    {
        public static GameRankComparer Instance { get; } = new();

        public int Compare(GameRecord? left, GameRecord? right)
        {
            if (ReferenceEquals(left, right))
                return 0;
            if (left is null)
                return 1;
            if (right is null)
                return -1;

            var present = InstallStatus.IsPresent(right).CompareTo(InstallStatus.IsPresent(left));
            if (present != 0)
                return present;

            var playTime = right.PlayTimeSeconds.CompareTo(left.PlayTimeSeconds);
            if (playTime != 0)
                return playTime;

            var hasCover = (!string.IsNullOrWhiteSpace(right.CoverPath)).CompareTo(!string.IsNullOrWhiteSpace(left.CoverPath));
            if (hasCover != 0)
                return hasCover;

            var steam = (right.Platform == GamePlatform.Steam).CompareTo(left.Platform == GamePlatform.Steam);
            if (steam != 0)
                return steam;

            return left.AddedAt.CompareTo(right.AddedAt);
        }
    }
}
