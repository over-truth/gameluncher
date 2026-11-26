using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using GameLauncher.Core.Models;

namespace GameLauncher.Core.Saves;

public sealed class SaveBackupService
{
    private const string SingleFileMarker = "__file__";
    private readonly string _rootDirectory;

    public SaveBackupService(string rootDirectory)
    {
        _rootDirectory = rootDirectory;
        Directory.CreateDirectory(rootDirectory);
    }

    public string GameBackupDirectory(Guid gameId)
        => Path.Combine(_rootDirectory, gameId.ToString("N"));

    public SaveBackupInfo Backup(GameRecord game, string? note = null, int maxKeep = 15)
    {
        if (string.IsNullOrWhiteSpace(game.SavePath))
            throw new InvalidOperationException("还没给这款游戏设置存档目录或文件。");

        var isDir = Directory.Exists(game.SavePath);
        var isFile = !isDir && File.Exists(game.SavePath);
        if (!isDir && !isFile)
            throw new InvalidOperationException("设置的存档路径不存在。");

        var dir = GameBackupDirectory(game.Id);
        Directory.CreateDirectory(dir);

        var stamp = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        var cleanNote = SanitizeNote(note);
        var fileName = string.IsNullOrEmpty(cleanNote) ? $"{stamp}.zip" : $"{stamp}_{cleanNote}.zip";
        var zipPath = Path.Combine(dir, fileName);

        if (isDir)
        {
            ZipFile.CreateFromDirectory(game.SavePath, zipPath, CompressionLevel.Optimal, includeBaseDirectory: false);
        }
        else
        {
            using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
            archive.CreateEntryFromFile(game.SavePath, SingleFileMarker + "/" + Path.GetFileName(game.SavePath), CompressionLevel.Optimal);
        }

        Prune(dir, maxKeep);
        var info = new FileInfo(zipPath);
        return ParseInfo(info);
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
        if (string.IsNullOrWhiteSpace(game.SavePath))
            throw new InvalidOperationException("还没给这款游戏设置存档路径。");
        if (!File.Exists(backupZipPath))
            throw new FileNotFoundException("找不到指定的备份文件。", backupZipPath);

        // Safety snapshot of current save before overwriting.
        if (Directory.Exists(game.SavePath) || File.Exists(game.SavePath))
        {
            try
            {
                Backup(game, "还原前安全快照", maxKeep: 20);
            }
            catch (IOException)
            {
            }
        }

        using var archive = ZipFile.OpenRead(backupZipPath);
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

    public void DeleteBackup(string backupZipPath)
    {
        if (File.Exists(backupZipPath))
            File.Delete(backupZipPath);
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
