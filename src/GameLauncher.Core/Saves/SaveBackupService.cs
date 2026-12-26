using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using GameLauncher.Core.Models;

namespace GameLauncher.Core.Saves;

public sealed class SaveBackupService
{
    private const string SingleFileMarker = "__file__";
    private const string ManifestEntryName = "manifest.json";
    private readonly string _rootDirectory;

    public SaveBackupService(string rootDirectory)
    {
        _rootDirectory = rootDirectory;
        Directory.CreateDirectory(rootDirectory);
    }

    public string GameBackupDirectory(Guid gameId)
        => Path.Combine(_rootDirectory, gameId.ToString("N"));

    /// <summary>Existing locations this backup would capture: explicit path first, then catalog finds.</summary>
    public IReadOnlyList<string> ResolveBackupLocations(GameRecord game)
        => SaveLocationCatalog.ResolveBackupPaths(game);

    /// <summary>Catalog/heuristic candidates that exist on disk, for the smart-detect UI.</summary>
    public IReadOnlyList<SaveLocationCandidate> ResolveExistingCandidates(GameRecord game)
        => SaveLocationCatalog.ResolveExisting(game);

    public SaveBackupInfo Backup(GameRecord game, string? note = null, int maxKeep = 15)
    {
        var locations = ResolveBackupLocations(game);
        if (locations.Count == 0)
        {
            throw new InvalidOperationException(
                !string.IsNullOrWhiteSpace(game.SavePath)
                    ? "设置的存档路径不存在，也没有在已知存档位置中找到现有存档。"
                    : "还没给这款游戏设置存档目录或文件，也没有智能识别到现有存档。可以在存档页点「智能识别存档位置」试试。");
        }

        // The classic single-location layout is kept when the one location
        // is the user's explicit SavePath, so every archive produced before
        // multi-location support still restores through the same code path.
        // Catalog-only backups go through the manifest format instead, which
        // remembers the original absolute paths for restore.
        var isExplicitSingle = locations.Count == 1
            && !string.IsNullOrWhiteSpace(game.SavePath)
            && string.Equals(Path.GetFullPath(locations[0]), Path.GetFullPath(game.SavePath), StringComparison.OrdinalIgnoreCase);
        return isExplicitSingle
            ? BackupSingle(game, locations[0], note, maxKeep)
            : BackupLocations(game, locations, note, maxKeep);
    }

    public SaveBackupInfo BackupLocations(
        GameRecord game,
        IReadOnlyList<string> locations,
        string? note = null,
        int maxKeep = 15)
    {
        var existing = locations
            .Where(path => Directory.Exists(path) || File.Exists(path))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (existing.Count == 0)
            throw new InvalidOperationException("没有找到任何实际存在的存档位置，无法备份。");

        var dir = GameBackupDirectory(game.Id);
        Directory.CreateDirectory(dir);
        var zipPath = NewBackupPath(dir, note);

        var manifest = new BackupManifest
        {
            Version = 1,
            Locations = existing
                .Select((path, index) => new ManifestLocation
                {
                    Index = index,
                    Kind = Directory.Exists(path) ? "dir" : "file",
                    OriginalPath = path,
                })
                .ToList(),
        };

        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var manifestEntry = archive.CreateEntry(ManifestEntryName, CompressionLevel.Optimal);
            using (var stream = manifestEntry.Open())
                JsonSerializer.Serialize(stream, manifest);

            for (var index = 0; index < existing.Count; index++)
            {
                var source = existing[index];
                var prefix = LocationPrefix(index);
                if (Directory.Exists(source))
                {
                    var any = false;
                    foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
                    {
                        any = true;
                        var relative = Path.GetRelativePath(source, file).Replace('\\', '/');
                        archive.CreateEntryFromFile(file, prefix + relative, CompressionLevel.Optimal);
                    }

                    if (!any)
                        archive.CreateEntry(prefix);
                }
                else
                {
                    archive.CreateEntryFromFile(
                        source,
                        prefix + SingleFileMarker + "/" + Path.GetFileName(source),
                        CompressionLevel.Optimal);
                }
            }
        }

        Prune(dir, maxKeep);
        return ParseInfo(new FileInfo(zipPath));
    }

    public IReadOnlyList<SaveBackupInfo> ListBackups(Guid gameId)
    {
        var dir = GameBackupDirectory(gameId);
        if (!Directory.Exists(dir))
            return [];

        return new DirectoryInfo(dir)
            .EnumerateFiles("*.zip")
            .Select(ParseInfo)
            .OrderByDescending(item => item.CreatedAt)
            .ToList();
    }

    public void Restore(GameRecord game, string backupZipPath)
    {
        if (!File.Exists(backupZipPath))
            throw new FileNotFoundException("找不到指定的备份文件。", backupZipPath);

        using var archive = ZipFile.OpenRead(backupZipPath);
        var manifestEntry = archive.Entries.FirstOrDefault(entry =>
            string.Equals(entry.FullName, ManifestEntryName, StringComparison.OrdinalIgnoreCase));
        if (manifestEntry is not null)
        {
            RestoreFromManifest(game, archive, manifestEntry);
            return;
        }

        if (string.IsNullOrWhiteSpace(game.SavePath))
            throw new InvalidOperationException("还没给这款游戏设置存档路径。");

        // Safety snapshot of current save before overwriting.
        if (Directory.Exists(game.SavePath) || File.Exists(game.SavePath))
        {
            try
            {
                Backup(game, "还原前安全快照", maxKeep: 20);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        var singleEntry = archive.Entries.FirstOrDefault(e => e.FullName.StartsWith(SingleFileMarker + "/", StringComparison.Ordinal));
        if (singleEntry is not null)
        {
            var targetFile = Directory.Exists(game.SavePath)
                ? Path.Combine(game.SavePath, Path.GetFileName(singleEntry.FullName))
                : game.SavePath;
            var parent = Path.GetDirectoryName(targetFile);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);
            singleEntry.ExtractToFile(targetFile, overwrite: true);
            return;
        }

        Directory.CreateDirectory(game.SavePath);
        var fullTargetRoot = Path.GetFullPath(game.SavePath);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
            {
                var subDir = Path.GetFullPath(Path.Combine(fullTargetRoot, entry.FullName));
                if (subDir.StartsWith(fullTargetRoot, StringComparison.OrdinalIgnoreCase))
                    Directory.CreateDirectory(subDir);
                continue;
            }

            var destination = Path.GetFullPath(Path.Combine(fullTargetRoot, entry.FullName));
            if (!destination.StartsWith(fullTargetRoot, StringComparison.OrdinalIgnoreCase))
                continue;
            var parent = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);
            entry.ExtractToFile(destination, overwrite: true);
        }
    }

    private void RestoreFromManifest(GameRecord game, ZipArchive archive, ZipArchiveEntry manifestEntry)
    {
        BackupManifest? manifest;
        using (var stream = manifestEntry.Open())
            manifest = JsonSerializer.Deserialize<BackupManifest>(stream);
        if (manifest?.Locations is null || manifest.Locations.Count == 0)
            throw new InvalidOperationException("这个备份文件损坏或格式不兼容，无法还原。");

        try
        {
            // Snapshot exactly the locations this archive is about to
            // overwrite (from its own manifest), not a fresh discovery pass.
            var snapshotPaths = manifest.Locations
                .Select(location => location.OriginalPath)
                .Where(path => Directory.Exists(path) || File.Exists(path))
                .ToList();
            if (snapshotPaths.Count > 0)
                BackupLocations(game, snapshotPaths, "还原前安全快照", maxKeep: 20);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        foreach (var location in manifest.Locations)
        {
            var prefix = LocationPrefix(location.Index);
            if (string.Equals(location.Kind, "file", StringComparison.OrdinalIgnoreCase))
            {
                var entry = archive.Entries.FirstOrDefault(item =>
                    item.FullName.StartsWith(prefix + SingleFileMarker + "/", StringComparison.Ordinal));
                if (entry is null)
                    continue;
                var parent = Path.GetDirectoryName(location.OriginalPath);
                if (!string.IsNullOrEmpty(parent))
                    Directory.CreateDirectory(parent);
                entry.ExtractToFile(location.OriginalPath, overwrite: true);
                continue;
            }

            Directory.CreateDirectory(location.OriginalPath);
            var root = Path.GetFullPath(location.OriginalPath);
            foreach (var entry in archive.Entries)
            {
                if (!entry.FullName.StartsWith(prefix, StringComparison.Ordinal)
                    || string.Equals(entry.FullName, prefix, StringComparison.Ordinal))
                    continue;
                var relative = entry.FullName[prefix.Length..];
                if (relative.StartsWith(SingleFileMarker + "/", StringComparison.Ordinal))
                    continue;
                var destination = Path.GetFullPath(Path.Combine(root, relative.Replace('/', '\\')));
                if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (string.IsNullOrEmpty(entry.Name))
                {
                    Directory.CreateDirectory(destination);
                    continue;
                }

                var parent = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(parent))
                    Directory.CreateDirectory(parent);
                entry.ExtractToFile(destination, overwrite: true);
            }
        }
    }

    public void DeleteBackup(string backupZipPath)
    {
        if (File.Exists(backupZipPath))
            File.Delete(backupZipPath);
    }

    private SaveBackupInfo BackupSingle(GameRecord game, string sourcePath, string? note, int maxKeep)
    {
        var dir = GameBackupDirectory(game.Id);
        Directory.CreateDirectory(dir);
        var zipPath = NewBackupPath(dir, note);

        if (Directory.Exists(sourcePath))
        {
            ZipFile.CreateFromDirectory(sourcePath, zipPath, CompressionLevel.Optimal, includeBaseDirectory: false);
        }
        else
        {
            using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
            archive.CreateEntryFromFile(sourcePath, SingleFileMarker + "/" + Path.GetFileName(sourcePath), CompressionLevel.Optimal);
        }

        Prune(dir, maxKeep);
        return ParseInfo(new FileInfo(zipPath));
    }

    private static string NewBackupPath(string dir, string? note)
    {
        var stamp = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        var cleanNote = SanitizeNote(note);
        var fileName = string.IsNullOrEmpty(cleanNote) ? $"{stamp}.zip" : $"{stamp}_{cleanNote}.zip";
        return Path.Combine(dir, fileName);
    }

    private static string LocationPrefix(int index) => $"loc{index}/";

    private sealed class BackupManifest
    {
        public int Version { get; set; } = 1;
        public List<ManifestLocation> Locations { get; set; } = [];
    }

    private sealed class ManifestLocation
    {
        public int Index { get; set; }
        public string Kind { get; set; } = "dir";
        public string OriginalPath { get; set; } = "";
    }

    private static void Prune(string dir, int maxKeep)
    {
        if (maxKeep <= 0)
            return;
        var files = new DirectoryInfo(dir)
            .EnumerateFiles("*.zip")
            .OrderByDescending(file => file.Name, StringComparer.Ordinal)
            .Skip(maxKeep)
            .ToList();
        foreach (var file in files)
        {
            try
            {
                file.Delete();
            }
            catch (IOException)
            {
            }
        }
    }

    private static SaveBackupInfo ParseInfo(FileInfo file)
    {
        var stem = Path.GetFileNameWithoutExtension(file.Name);
        var underscore = stem.IndexOf('_');
        var timePart = underscore >= 0 ? stem[..underscore] : stem;
        var note = underscore >= 0 && underscore + 1 < stem.Length ? stem[(underscore + 1)..] : null;
        if (!DateTimeOffset.TryParseExact(
                timePart,
                ["yyyyMMdd-HHmmss-fff", "yyyyMMdd-HHmmss"],
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal,
                out var created))
        {
            created = new DateTimeOffset(file.LastWriteTime);
        }

        return new SaveBackupInfo(file.FullName, file.Name, created, file.Length, note);
    }

    private static string SanitizeNote(string? note)
    {
        if (string.IsNullOrWhiteSpace(note))
            return "";
        var cleaned = Regex.Replace(note.Trim(), @"[\\/:*?""<>|\s]+", "-").Trim('-');
        return cleaned.Length > 24 ? cleaned[..24] : cleaned;
    }
}
