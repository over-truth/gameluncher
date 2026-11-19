using System.Text.RegularExpressions;

namespace GameLauncher.Core.Metadata;

internal static class SteamCoverLookup
{
    public readonly record struct StoreHit(string AppId, string Name, int Score);

    private static readonly (string Key, string AppId)[] Direct =
    [
        ("blackdesert", "582660"),
        ("fifa23", "1811260"),
        ("secondextinction", "1024380"),
        ("superseducer3", "929660"),
        ("skyrimse", "489830"),
        ("gtav", "271590"),
        ("grandtheftautov", "271590"),
        ("dungeonfighteronline", "495910"),
        ("地下城与勇士", "495910"),
    ];

    private static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    {
        "localgame", "game", "games", "wegame", "wegameapps", "steamapps", "common",
        "binaries", "windowsnoeditor", "programfiles", "programfilesx86", "downloads",
        "download", "epic", "steam", "steamlibrary", "迅雷下载", "telegramdownload",
        "baidunetdiskdownload", "baiduyundownload",
    };

    public static string? DirectAppId(string title, string installPath)
    {
        foreach (var candidate in CandidateKeys(title, installPath))
        {
            foreach (var (key, appId) in Direct)
            {
                if (candidate.Equals(key, StringComparison.Ordinal)
                    || (key.Length >= 6 && candidate.Contains(key, StringComparison.Ordinal)))
                    return appId;
            }
        }

        if (Key(title) == "paralogue" && HasNamedFile(installPath, "Paralogue-Win64-Shipping.exe"))
            return "1685960";
        return null;
    }

    public static string? DirectImage(string title)
        => Key(title).StartsWith("thornsin", StringComparison.Ordinal)
            ? "https://img.itch.zone/aW1nLzEyMzkyOTI3LnBuZw==/original/bo7gR9.png"
            : null;

    public static IEnumerable<string> SearchQueries(string title, string installPath)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in new[] { title }.Concat(ParentNames(installPath)))
        {
            var cleaned = Fold(raw);
            if (cleaned.Length < 3 || !seen.Add(cleaned))
                continue;
            if (Generic.Contains(Key(cleaned)))
                continue;
            yield return cleaned;
            if (seen.Count >= 4)
                yield break;
        }
    }

    public static StoreHit? Best(string query, IEnumerable<(string AppId, string Name, string Type)> items)
    {
        StoreHit? best = null;
        foreach (var item in items)
        {
            if (!item.Type.Equals("app", StringComparison.OrdinalIgnoreCase))
                continue;
            var score = Score(query, item.Name);
            if (score < 92)
                continue;
            if (best is null || score > best.Value.Score || (score == best.Value.Score && item.Name.Length < best.Value.Name.Length))
                best = new StoreHit(item.AppId, item.Name, score);
        }

        return best;
    }

    public static int Score(string query, string candidate)
    {
        if (IsAddon(candidate))
            return 0;
        var left = Key(query);
        var right = Key(candidate);
        if (left.Length < 3 || right.Length < 3)
            return 0;
        if (left == right)
            return 100;
        if (Tokens(query).SetEquals(Tokens(candidate)) && Tokens(query).Count >= 2)
            return 97;
        if (left.Length >= 6 && right.StartsWith(left, StringComparison.Ordinal))
            return 92;
        return 0;
    }

    public static string Key(string raw)
        => new(Fold(raw).Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    public static string Fold(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "";
        var text = Regex.Replace(raw, "(?<=[a-z])(?=[A-Z])", " ");
        text = Regex.Replace(text, @"\bXIII\b", "13", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"[^\p{L}\p{N}]+", " ");
        var tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (tokens.Count > 0 && tokens[0].Equals("9DM", StringComparison.OrdinalIgnoreCase))
            tokens.RemoveAt(0);
        tokens.RemoveAll(token => token.Equals("CHS", StringComparison.OrdinalIgnoreCase) || token.Equals("HD", StringComparison.OrdinalIgnoreCase));
        for (var index = 0; index < tokens.Count; index++)
        {
            if (!Regex.IsMatch(tokens[index], "^v\\d+$", RegexOptions.IgnoreCase))
                continue;
            tokens.RemoveRange(index, tokens.Count - index);
            break;
        }

        if (tokens.Count >= 2 && tokens[^1] == "0" && tokens[^2].All(char.IsDigit))
            tokens.RemoveAt(tokens.Count - 1);
        return string.Join(' ', tokens);
    }

    private static IEnumerable<string> CandidateKeys(string title, string installPath)
    {
        yield return Key(title);
        foreach (var name in ParentNames(installPath))
            yield return Key(name);
    }

    private static IEnumerable<string> ParentNames(string installPath)
    {
        if (string.IsNullOrWhiteSpace(installPath))
            yield break;
        var current = installPath;
        for (var depth = 0; depth < 3; depth++)
        {
            var name = Path.GetFileName(current.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!string.IsNullOrWhiteSpace(name))
                yield return name;
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrWhiteSpace(parent) || parent == current)
                yield break;
            current = parent;
        }
    }

    private static HashSet<string> Tokens(string raw)
        => Fold(raw).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(token => token.ToLowerInvariant()).ToHashSet();

    private static bool IsAddon(string name)
    {
        var text = " " + Regex.Replace(name.ToLowerInvariant(), @"[^\p{L}\p{N}]+", " ") + " ";
        string[] words = ["soundtrack", "demo", "bonus", "bundle", "expansion", "documentary", "creations", "deluxe", "gald", "ost", "dlc", "pack", "playtest"];
        if (words.Any(word => text.Contains($" {word} ", StringComparison.Ordinal)))
            return true;
        return text.Contains(" season pass ", StringComparison.Ordinal)
               || text.Contains(" character pass ", StringComparison.Ordinal);
    }

    private static bool HasNamedFile(string root, string fileName)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            return false;
        var pending = new Queue<(string Path, int Depth)>();
        pending.Enqueue((root, 0));
        while (pending.Count > 0)
        {
            var (directory, depth) = pending.Dequeue();
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(directory, fileName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if (files.Any())
                return true;
            if (depth >= 4)
                continue;
            try
            {
                foreach (var child in Directory.EnumerateDirectories(directory))
                    pending.Enqueue((child, depth + 1));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return false;
    }
}
