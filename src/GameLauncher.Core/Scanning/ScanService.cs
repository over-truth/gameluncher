using GameLauncher.Core.Models;

namespace GameLauncher.Core.Scanning;

public sealed class ScanService
{
    public Task<ScanBatch> ScanPlatformsAsync(CancellationToken cancellationToken = default)
        => Task.Run(ScanPlatforms, cancellationToken);

    public Task<ScanBatch> ScanFoldersAsync(
        IReadOnlyList<string> roots,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
        => Task.Run(() => new FolderScanner().Scan(roots, progress, cancellationToken), cancellationToken);

    private static ScanBatch ScanPlatforms()
    {
        var games = new List<DetectedGame>();
        var errors = new List<string>();
        Collect(games, errors, SteamCatalog.Scan());
        Collect(games, errors, EpicCatalog.Scan());
        Collect(games, errors, GogCatalog.Scan());
        Collect(games, errors, XboxCatalog.Scan());
        return new ScanBatch
        {
            Games = DetectionMerger.Merge(games),
            Errors = errors,
        };
    }

    private static void Collect(List<DetectedGame> games, List<string> errors, SourceScan scan)
    {
        games.AddRange(scan.Games);
        errors.AddRange(scan.Errors);
    }
}
