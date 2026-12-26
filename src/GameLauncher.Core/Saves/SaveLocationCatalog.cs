using GameLauncher.Core.Metadata;
using GameLauncher.Core.Models;
using Microsoft.Win32;

namespace GameLauncher.Core.Saves;

/// <summary>One discovered save location for a game.</summary>
/// <param name="Path">Expanded absolute path (file or directory).</param>
/// <param name="Label">Human-readable note shown in the UI.</param>
/// <param name="Source">Where the candidate came from: catalog / steam-remote / heuristic.</param>
/// <param name="Exists">Whether the path currently exists on disk.</param>
public sealed record SaveLocationCandidate(string Path, string Label, string Source, bool Exists);

/// <summary>Base folders used to expand catalog templates; injectable for tests.</summary>
public sealed record SaveCatalogRoots(
    string UserProfile,
    string AppData,
    string LocalAppData,
    string LocalLow,
    string Documents,
    string SavedGames,
    string? SteamPath)
{
    public static SaveCatalogRoots Default => CreateDefault();

    private static SaveCatalogRoots CreateDefault()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var savedGamesFolder = Path.Combine(userProfile, "Saved Games");
        return new SaveCatalogRoots(
            userProfile,
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Path.Combine(userProfile, @"AppData\LocalLow"),
            documents,
            Directory.Exists(savedGamesFolder) ? savedGamesFolder : documents,
            DiscoverSteamPath());
    }

    private static string? DiscoverSteamPath()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            return key?.GetValue("SteamPath") as string;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>
/// Ludusavi-style known-save-location lookup. Resolution order:
/// curated catalog (matched by Steam appid or normalized title), Steam
/// userdata remote storage, then existence-gated folder heuristics based on
/// the game title. Only paths that actually exist are ever auto-suggested
/// as "found"; catalog matches that don't exist are still reported so the
/// UI can explain where saves would live.
/// </summary>
public static class SaveLocationCatalog
{
    private sealed record CatalogEntry(
        string? SteamAppId,
        string[] TitleKeys,
        string[] Templates,
        string Label);

    // Templates use %USERPROFILE% / %APPDATA% / %LOCALAPPDATA% / %LOCALLOW% /
    // %DOCUMENTS% / %SAVEDGAMES% tokens (see Expand). Paths were chosen from
    // each game's persist layer; existence checks filter out wrong guesses.
    private static readonly CatalogEntry[] Catalog =
    [
        new("1245620", ["eldenring"], [@"%APPDATA%\EldenRing"], "Elden Ring 存档"),
        new("1091500", ["cyberpunk2077"], [@"%SAVEDGAMES%\CD Projekt Red\Cyberpunk 2077"], "Cyberpunk 2077 存档"),
        new("292030", ["thewitcher3wildhunt", "witcher3"], [@"%DOCUMENTS%\The Witcher 3\gamesaves"], "巫师 3 存档"),
        new("1086940", ["baldursgate3"], [@"%LOCALAPPDATA%\Larian Studios\Baldur's Gate 3\PlayerProfiles"], "博德之门 3 存档"),
        new("413150", ["stardewvalley"], [@"%APPDATA%\StardewValley\Saves"], "星露谷存档"),
        new("1145360", ["hades"], [@"%SAVEDGAMES%\Hades"], "Hades 存档"),
        new("1145350", ["hadesii"], [@"%SAVEDGAMES%\Hades II"], "Hades II 存档"),
        new("367520", ["hollowknight"], [@"%LOCALLOW%\Team Cherry\Hollow Knight"], "空洞骑士存档"),
        new("275850", ["nomanssky"], [@"%APPDATA%\HelloGames\NMS"], "无人深空存档"),
        new("489830", ["skyrimspecialedition"], [@"%DOCUMENTS%\My Games\Skyrim Special Edition\Saves"], "上古卷轴 5 SE 存档"),
        new("72850", ["theskyrim", "skyrim"], [@"%DOCUMENTS%\My Games\Skyrim\Saves"], "上古卷轴 5 存档"),
        new("377160", ["fallout4"], [@"%DOCUMENTS%\My Games\Fallout4\Saves"], "辐射 4 存档"),
        new("105600", ["terraria"], [@"%DOCUMENTS%\My Games\Terraria"], "泰拉瑞亚存档"),
        new("892970", ["valheim"], [@"%LOCALLOW%\IronGate\Valheim"], "Valheim 存档"),
        new("646570", ["slaythespire"], [@"%USERPROFILE%\Documents\SlayTheSpire"], "杀戮尖塔存档"),
        new("379430", ["kingdomcomedeliverance"], [@"%SAVEDGAMES%\kingdomcome"], "天国拯救存档"),
        new("1158310", ["crusaderkingsiii"], [@"%DOCUMENTS%\Paradox Interactive\Crusader Kings III\save games"], "十字军之王 3 存档"),
        new("394360", ["heartsofironiv"], [@"%DOCUMENTS%\Paradox Interactive\Hearts of Iron IV\save games"], "钢铁雄心 4 存档"),
        new("271590", ["grandtheftautov", "gtav"], [@"%DOCUMENTS%\Rockstar Games\GTA V\Profiles"], "GTA V 存档"),
        new("1174180", ["reddeadredemption2"], [@"%DOCUMENTS%\Rockstar Games\Red Dead Redemption 2\Profiles"], "荒野大镖客 2 存档"),
        new("572680", ["watchdoglegion"], [@"%USERPROFILE%\Documents\Watch Dogs Legion"], "看门狗：军团存档"),
        new("504230", ["celeste"], [@"%LOCALAPPDATA%\Celeste\SaveData"], "Celeste 存档"),
        new("268910", ["cuphead"], [@"%APPDATA%\Cuphead"], "茶杯头存档"),
        new("1623730", ["palworld"], [@"%LOCALAPPDATA%\Pal\Saved\SaveGames"], "帕鲁存档"),
        new("1693980", ["deadspace"], [@"%LOCALAPPDATA%\Dead Space"], "Dead Space (2023) 存档"),
        new("1196590", ["deathstranding"], [@"%USERPROFILE%\Documents\KojimaProductions\Death Stranding"], "死亡搁浅存档"),
        new("493520", ["gtfo"], [@"%LOCALAPPDATA%\GTFO"], "GTFO 存档"),
        new("553850", ["helldivers"], [@"%LOCALAPPDATA%\Arrowhead\Helldivers2"], "Helldivers 2 存档"),
    ];

    public static IReadOnlyList<SaveLocationCandidate> ResolveCandidates(GameRecord game, SaveCatalogRoots? roots = null)
    {
        roots ??= SaveCatalogRoots.Default;
        var results = new List<SaveLocationCandidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string path, string label, string source)
        {
            var full = Path.GetFullPath(path);
            if (!seen.Add(full))
                return;
            var exists = Directory.Exists(full) || File.Exists(full);
            results.Add(new SaveLocationCandidate(full, label, source, exists));
        }

        // 1) Curated catalog, matched by appid first, then by title key.
        foreach (var entry in Catalog)
        {
            var byAppId = !string.IsNullOrWhiteSpace(entry.SteamAppId)
                && string.Equals(entry.SteamAppId, game.PlatformAppId?.Trim(), StringComparison.OrdinalIgnoreCase);
            var titleKey = SteamCoverLookup.Key(game.Title);
            var byTitle = entry.TitleKeys.Any(key =>
                titleKey.Equals(key, StringComparison.Ordinal)
                || (key.Length >= 6 && titleKey.Contains(key, StringComparison.Ordinal)));
            if (!byAppId && !byTitle)
                continue;
            foreach (var template in entry.Templates)
                Add(Expand(template, roots), entry.Label, "catalog");
        }

        // 2) Steam remote storage: <Steam>/userdata/<account>/<appid>/remote
        if (!string.IsNullOrWhiteSpace(game.PlatformAppId) && !string.IsNullOrWhiteSpace(roots.SteamPath))
        {
            var userdata = Path.Combine(roots.SteamPath, "userdata");
            if (Directory.Exists(userdata))
            {
                foreach (var account in Directory.EnumerateDirectories(userdata))
                {
                    var remote = Path.Combine(account, game.PlatformAppId.Trim(), "remote");
                    if (Directory.Exists(remote))
                        Add(remote, "Steam 云存档缓存", "steam-remote");
                }
            }
        }

        // 3) Heuristics from the title (existence is what makes them trustworthy).
        var title = game.Title.Trim();
        if (title.Length > 0)
        {
            Add(Path.Combine(roots.SavedGames, title), $"Saved Games\\{title}", "heuristic");
            Add(Path.Combine(roots.Documents, "My Games", title), $"My Games\\{title}", "heuristic");
            Add(Path.Combine(roots.Documents, title, "Saves"), $"{title}\\Saves", "heuristic");
            Add(Path.Combine(roots.LocalAppData, title, "Saved Games"), $"{title}\\Saved Games", "heuristic");
            Add(Path.Combine(roots.AppData, title, "Saves"), $"{title} 存档", "heuristic");
        }

        return results;
    }

    public static IReadOnlyList<SaveLocationCandidate> ResolveExisting(GameRecord game, SaveCatalogRoots? roots = null)
        => ResolveCandidates(game, roots).Where(candidate => candidate.Exists).ToList();

    /// <summary>
    /// Backup locations for a game: the user's explicit path first (if it
    /// exists), then every other discovered existing location, de-duplicated.
    /// </summary>
    public static IReadOnlyList<string> ResolveBackupPaths(GameRecord game, SaveCatalogRoots? roots = null)
    {
        var paths = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Push(string path)
        {
            var full = Path.GetFullPath(path);
            if (seen.Add(full))
                paths.Add(full);
        }

        if (!string.IsNullOrWhiteSpace(game.SavePath) && (Directory.Exists(game.SavePath) || File.Exists(game.SavePath)))
            Push(game.SavePath);
        foreach (var candidate in ResolveExisting(game, roots))
            Push(candidate.Path);
        return paths;
    }

    internal static string Expand(string template, SaveCatalogRoots roots)
    {
        var expanded = template
            .Replace("%USERPROFILE%", roots.UserProfile, StringComparison.OrdinalIgnoreCase)
            .Replace("%APPDATA%", roots.AppData, StringComparison.OrdinalIgnoreCase)
            .Replace("%LOCALAPPDATA%", roots.LocalAppData, StringComparison.OrdinalIgnoreCase)
            .Replace("%LOCALLOW%", roots.LocalLow, StringComparison.OrdinalIgnoreCase)
            .Replace("%DOCUMENTS%", roots.Documents, StringComparison.OrdinalIgnoreCase)
            .Replace("%SAVEDGAMES%", roots.SavedGames, StringComparison.OrdinalIgnoreCase);
        return Path.GetFullPath(expanded);
    }
}
