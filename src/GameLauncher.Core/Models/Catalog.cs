namespace GameLauncher.Core.Models;

public enum GamePlatform
{
    Unknown = 0,
    Steam = 1,
    Epic = 2,
    Gog = 3,
    Xbox = 4,
    Standalone = 5,
}

public enum Genre
{
    Uncategorized = 0,
    Shooter = 1,
    Action = 2,
    RolePlaying = 3,
    Strategy = 4,
    Simulation = 5,
    Adventure = 6,
    Sports = 7,
    Casual = 8,
    Survival = 9,
}

public enum LaunchKind
{
    Platform = 0,
    Executable = 1,
}

public enum PlayStatus
{
    None = 0,
    Playing = 1,
    Backlog = 2,
    OnHold = 3,
    Completed = 4,
    Dropped = 5,
}

public enum DetectionConfidence
{
    High = 0,
    Low = 1,
}

public enum LibraryAddResult
{
    Added,
    Updated,
}
