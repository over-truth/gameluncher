using GameLauncher.Core.Models;

namespace GameLauncher.Core.Scanning;

internal static class DetectionMerger
{
    public static List<DetectedGame> Merge(IEnumerable<DetectedGame> games)
    {
        var map = new Dictionary<string, DetectedGame>(StringComparer.OrdinalIgnoreCase);
        foreach (var game in games)
        {
            var normalized = game with { InstallPath = PathNormalizer.Normalize(game.InstallPath) };
            var key = normalized.InstallPath;
            if (!map.TryGetValue(key, out var existing))
            {
                map[key] = normalized;
                continue;
            }

            map[key] = Prefer(existing, normalized);
        }

        return map.Values
            .OrderBy(game => game.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static DetectedGame Prefer(DetectedGame left, DetectedGame right)
    {
        var primary = Score(left) >= Score(right) ? left : right;
        var other = ReferenceEquals(primary, left) ? right : left;
        return primary with
        {
            ExecutablePath = primary.ExecutablePath ?? other.ExecutablePath,
            WorkingDirectory = primary.WorkingDirectory ?? other.WorkingDirectory,
            PlatformAppId = primary.PlatformAppId ?? other.PlatformAppId,
            Arguments = string.IsNullOrWhiteSpace(primary.Arguments) ? other.Arguments : primary.Arguments,
            Title = string.IsNullOrWhiteSpace(primary.Title) ? other.Title : primary.Title,
            Genre = primary.Genre == Genre.Uncategorized ? other.Genre : primary.Genre,
        };
    }

    private static int Score(DetectedGame game)
    {
        var score = game.Confidence == DetectionConfidence.High ? 10 : 0;
        if (!string.IsNullOrWhiteSpace(game.PlatformAppId))
            score += 5;
        if (game.Platform is not GamePlatform.Unknown and not GamePlatform.Standalone)
            score += 3;
        if (!string.IsNullOrWhiteSpace(game.ExecutablePath))
            score += 1;
        return score;
    }
}
