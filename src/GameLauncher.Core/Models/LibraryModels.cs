namespace GameLauncher.Core.Models;

public sealed class GameRecord
{
    public Guid Id { get; set; }
    public string Title { get; set; } = "";
    public GamePlatform Platform { get; set; }
    public Genre Genre { get; set; }
    public string InstallPath { get; set; } = "";
    public string? ExecutablePath { get; set; }
    public string? WorkingDirectory { get; set; }
    public string? PlatformAppId { get; set; }
    public string? CoverPath { get; set; }
    public string? HeroPath { get; set; }
    public string? LogoPath { get; set; }
    public string? Summary { get; set; }
    public bool IsHidden { get; set; }
    public DateTimeOffset AddedAt { get; set; }
    public DateTimeOffset? LastPlayedAt { get; set; }
    public long PlayTimeSeconds { get; set; }
    public bool IsFavorite { get; set; }
    public int SortOrder { get; set; }
    public string? Folder { get; set; }
    public PlayStatus PlayStatus { get; set; }
    public string? ProgressNote { get; set; }
    public List<string> Tags { get; set; } = [];
    public string? SavePath { get; set; }
    public bool AutoBackupSaves { get; set; }
    public bool MetadataLocked { get; set; }
    public string? BgmPath { get; set; }
    public string? ScreenshotsPath { get; set; }
    public string? Developer { get; set; }
    public int? ReleaseYear { get; set; }
    public string? IgdbId { get; set; }
    public string? SteamGridId { get; set; }
    public long DiskSizeBytes { get; set; }
    public DateTimeOffset? DiskSizeUpdatedAt { get; set; }
    public List<LaunchProfileRecord> Profiles { get; set; } = [];

    public LaunchProfileRecord? DefaultProfile => Profiles.FirstOrDefault(profile => profile.IsDefault) ?? Profiles.FirstOrDefault();
}

public sealed record PlaySession(Guid GameId, DateTimeOffset StartedAt, long Seconds);

public sealed class SmartShelfRecord
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string? Query { get; set; }
    public GamePlatform? Platform { get; set; }
    public Genre? Genre { get; set; }
    public PlayStatus? PlayStatus { get; set; }
    public string? Tag { get; set; }
    public bool FavoritesOnly { get; set; }
    public bool UnplayedOnly { get; set; }
    public int SortOrder { get; set; }
}

public sealed record SaveBackupInfo(
    string FilePath,
    string FileName,
    DateTimeOffset CreatedAt,
    long SizeBytes,
    string? Note);

public sealed class LaunchProfileRecord
{
    public Guid Id { get; set; }
    public Guid GameId { get; set; }
    public string Name { get; set; } = "";
    public LaunchKind Kind { get; set; }
    public string Arguments { get; set; } = "";
    public string? ExecutablePath { get; set; }
    public string? WorkingDirectory { get; set; }
    public bool IsDefault { get; set; }
    public string? PreLaunchCommand { get; set; }
    public string? PostExitCommand { get; set; }
}

public sealed record ScanProgress(string CurrentPath, int Found, int Visited);

public sealed class ScanBatch
{
    public required IReadOnlyList<DetectedGame> Games { get; init; }
    public required IReadOnlyList<string> Errors { get; init; }
}
