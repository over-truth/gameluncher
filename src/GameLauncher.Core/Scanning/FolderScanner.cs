using GameLauncher.Core.Models;

namespace GameLauncher.Core.Scanning;

internal sealed class FolderScanner
{
    public const int MaxDepth = 7;

    public ScanBatch Scan(IReadOnlyList<string> roots, IProgress<ScanProgress>? progress, CancellationToken cancellationToken)
    {
        var games = new System.Collections.Concurrent.ConcurrentBag<DetectedGame>();
        var errors = new System.Collections.Concurrent.ConcurrentBag<string>();
        var groups = roots
            .Where(root => !string.IsNullOrWhiteSpace(root))
            .GroupBy(root =>
            {
                try
                {
                    return Path.GetPathRoot(Path.GetFullPath(root)) ?? "";
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    return "";
                }
            });

        var visited = 0;
        var found = 0;
        try
        {
            Parallel.ForEach(groups, new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, groups.Count()),
            CancellationToken = cancellationToken,
        }, group =>
        {
            foreach (var root in group)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!Directory.Exists(root))
                {
                    errors.Add($"找不到文件夹：{root}");
                    continue;
                }

                Walk(root, 0, isRoot: true);
            }

            void Walk(string directory, int depth, bool isRoot)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!isRoot && !GameFolderInspector.ShouldEnter(directory))
                    return;

                var count = Interlocked.Increment(ref visited);
                if (count % 40 == 0)
                    progress?.Report(new ScanProgress(directory, Volatile.Read(ref found), count));

                DetectedGame? detected;
                try
                {
                    detected = GameFolderInspector.Inspect(directory);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    errors.Add($"{directory}：{ex.Message}");
                    detected = null;
                }

                if (detected is not null)
                {
                    games.Add(detected);
                    Interlocked.Increment(ref found);
                    return;
                }

                if (depth >= MaxDepth)
                    return;

                IEnumerable<string> children;
                try
                {
                    children = Directory.EnumerateDirectories(directory);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return;
                }

                foreach (var child in children)
                    Walk(child, depth + 1, isRoot: false);
            }
        });
        }
        catch (AggregateException ex) when (ex.Flatten().InnerExceptions.All(inner => inner is OperationCanceledException))
        {
            throw new OperationCanceledException();
        }

        progress?.Report(new ScanProgress("", found, visited));
        return new ScanBatch
        {
            Games = DetectionMerger.Merge(games.Select(SteamCatalog.WithSteamIdentity)),
            Errors = errors.ToList(),
        };
    }
}
