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
    Fps = 1,
    Tps = 2,
    Action = 3,
    Arpg = 4,
    Rpg = 5,
    Strategy = 6,
    Tactics = 7,
    ManagementSim = 8,
    LifeSim = 9,
    Adventure = 10,
    Survival = 11,
    Racing = 12,
    Sports = 13,
    Card = 14,
    Rhythm = 15,
    Horror = 16,
    Casual = 17,
}

public enum LaunchKind
{
    Platform = 0,
    Executable = 1,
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
