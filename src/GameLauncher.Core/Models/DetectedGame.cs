namespace GameLauncher.Core.Models;

public sealed record DetectedGame
{
    public required string Title { get; init; }
    public required GamePlatform Platform { get; init; }
    public required string InstallPath { get; init; }
    public string? ExecutablePath { get; init; }
    public string? WorkingDirectory { get; init; }
    public string? PlatformAppId { get; init; }
    public string? Arguments { get; init; }
    public DetectionConfidence Confidence { get; init; }
    public Genre Genre { get; init; }
}
