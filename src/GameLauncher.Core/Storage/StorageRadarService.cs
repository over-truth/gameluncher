using GameLauncher.Core.Data;
using GameLauncher.Core.Models;

namespace GameLauncher.Core.Storage;

public sealed record DriveStorageInfo(
    string Root,
    string Label,
    long TotalBytes,
    long FreeBytes,
    long GamesBytes,
    int GameCount);

public sealed record GameStorageEntry(GameRecord Game, long Bytes, bool IsDustyLarge);

public sealed record StorageRadarReport(
    long TotalGameBytes,
    int MeasuredGames,
    int UnmeasuredGames,
    IReadOnlyList<DriveStorageInfo> Drives,
    IReadOnlyList<GameStorageEntry> LargestGames,
    IReadOnlyList<GameStorageEntry> DustyLargeGames);

public sealed record StorageScanProgress(int Completed, int Total, string CurrentTitle);

public static class StorageRadarService
{
    public const long DustyThresholdBytes = 10L * 1024 * 1024 * 1024;
    public const int DustyDays = 60;

    private const int TopCount = 15;
    private const int RescanDays = 7;

    public static StorageRadarReport BuildReport(LibraryRepository library, DateTimeOffset? nowOverride = null)
    {
        var now = nowOverride ?? DateTimeOffset.Now;
        var games = library.ListGames().Where(game => !game.IsHidden).ToList();

        var entries = games
            .Select(game =>
            {
                var bytes = game.DiskSizeBytes > 0 ? game.DiskSizeBytes : 0;
                var stale = game.LastPlayedAt is null
                            || (now - game.LastPlayedAt.Value).TotalDays >= DustyDays;
                return new GameStorageEntry(game, bytes, bytes >= DustyThresholdBytes && stale);
            })
            .ToList();

        var drives = new List<DriveStorageInfo>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady || drive.DriveType != DriveType.Fixed)
                    continue;

                var root = drive.RootDirectory.FullName;
                var owned = entries
                    .Where(entry => entry.Game.InstallPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                drives.Add(new DriveStorageInfo(
                    root,
                    drive.VolumeLabel,
                    drive.TotalSize,
                    drive.AvailableFreeSpace,
                    owned.Sum(entry => entry.Bytes),
                    owned.Count));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        drives = drives
            .OrderByDescending(drive => drive.GamesBytes)
            .ThenBy(drive => drive.Root, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var largest = entries
            .Where(entry => entry.Bytes > 0)
            .OrderByDescending(entry => entry.Bytes)
            .Take(TopCount)
            .ToList();

        var dusty = entries
            .Where(entry => entry.IsDustyLarge)
            .OrderByDescending(entry => entry.Bytes)
            .Take(TopCount)
            .ToList();

        return new StorageRadarReport(
            entries.Sum(entry => entry.Bytes),
            entries.Count(entry => entry.Bytes > 0),
            entries.Count(entry => entry.Bytes <= 0),
            drives,
            largest,
            dusty);
    }

    public static Task<StorageRadarReport> MeasureAllAsync(
        LibraryRepository library,
        bool forceRescan = false,
        IProgress<StorageScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
        => Task.Run(() => MeasureAll(library, forceRescan, progress, cancellationToken), cancellationToken);

    private static StorageRadarReport MeasureAll(
        LibraryRepository library,
        bool forceRescan,
        IProgress<StorageScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.Now;
        var targets = library.ListGames()
            .Where(game => !game.IsHidden)
            .Where(game =>
            {
                if (!SafeDirectoryExists(game.InstallPath))
                    return false;
                return forceRescan
                       || game.DiskSizeBytes <= 0
                       || game.DiskSizeUpdatedAt is null
                       || (now - game.DiskSizeUpdatedAt.Value).TotalDays >= RescanDays;
            })
            .ToList();

        var total = targets.Count;
        var completed = 0;
        foreach (var game in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bytes = ComputeDirectoryBytes(game.InstallPath, cancellationToken);
            library.UpdateDiskSize(game.Id, bytes, DateTimeOffset.Now);
            completed++;
            progress?.Report(new StorageScanProgress(completed, total, game.Title));
        }

        return BuildReport(library);
    }

    public static long ComputeDirectoryBytes(string rootPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
            return 0;

        cancellationToken.ThrowIfCancellationRequested();

        string start;
        try
        {
            var info = new DirectoryInfo(rootPath);
            if (!info.Exists)
                return 0;
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                return 0;
            start = info.FullName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return 0;
        }

        long total = 0;
        var pending = new Stack<string>();
        pending.Push(start);

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = pending.Pop();

            DirectoryInfo current;
            try
            {
                current = new DirectoryInfo(directory);
                if ((current.Attributes & FileAttributes.ReparsePoint) != 0)
                    continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            try
            {
                foreach (var file in current.EnumerateFiles())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        total += file.Length;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            try
            {
                foreach (var child in current.EnumerateDirectories())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        if ((child.Attributes & FileAttributes.ReparsePoint) != 0)
                            continue;
                        pending.Push(child.FullName);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return total;
    }

    private static bool SafeDirectoryExists(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        try
        {
            return Directory.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}
