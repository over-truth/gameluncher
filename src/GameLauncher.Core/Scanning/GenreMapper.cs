using GameLauncher.Core.Models;

namespace GameLauncher.Core.Scanning;

public static class GenreMapper
{
    public static Genre FromLabels(IEnumerable<string> labels)
    {
        var values = labels
            .Where(label => !string.IsNullOrWhiteSpace(label))
            .Select(label => label.Trim())
            .ToArray();

        if (Has(values, "first-person shooter", "third-person shooter", "fps", "tps", "第一人称射击", "第三人称射击", "shooter", "射击"))
            return Genre.Shooter;
        if (Has(values, "racing", "竞速", "sports", "体育"))
            return Genre.Sports;
        if (Has(values, "survival", "horror", "生存", "恐怖", "sandbox", "沙盒"))
            return Genre.Survival;
        // RPG/Action outrank Casual: Steam's zh category "Steam 集换式卡牌"
        // (trading cards) otherwise misfiles every action RPG as Casual.
        if (Has(values, "role-playing", "role playing", "rpg", "角色扮演", "jrpg"))
            return Genre.RolePlaying;
        if (Has(values, "fighting", "格斗", "hack and slash", "hack & slash", "souls-like", "soulslike", "动作"))
            return Genre.Action;
        if (Has(values, "card game", "deckbuilder", "deck building", "卡牌", "rhythm", "音乐节奏", "节奏", "match-3", "match 3", "三消", "casual", "休闲"))
            return Genre.Casual;
        if (Has(values, "life sim", "dating sim", "raising sim", "模拟养成", "养成", "city builder", "management", "模拟经营", "simulation", "模拟"))
            return Genre.Simulation;
        if (Has(values, "moba", "multiplayer online battle arena", "turn-based tactics", "tactical", "tactics", "战棋", "strategy", "策略"))
            return Genre.Strategy;
        if (Has(values, "puzzle", "adventure", "冒险", "解谜", "visual novel", "视觉小说"))
            return Genre.Adventure;
        if (Has(values, "action"))
            return Genre.Action;
        return Genre.Uncategorized;
    }

    public static Genre FromTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return Genre.Uncategorized;

        var text = title.Trim().ToLowerInvariant();
        var compact = Compact(text);

        if (HasText(text, compact, "far cry", "farcry", "穿越火线", "crossfire", "second extinction", "secondextinction"))
            return Genre.Shooter;
        if (HasText(text, compact, "forza", "fifa"))
            return Genre.Sports;
        if (HasText(text, compact, "noobs want to live", "noobswanttolive"))
            return Genre.Survival;
        if (compact is "mirror")
            return Genre.Casual;
        if (HasText(text, compact, "super seducer", "superseducer", "milkman", "fallen doll", "fallendoll", "paralogue"))
            return Genre.Simulation;
        if (HasText(text, compact, "纳迪亚", "treasure of nadia"))
            return Genre.Adventure;
        if (HasText(text, compact, "romance of the three kingdoms", "三国志", "英雄联盟", "league of legends"))
            return Genre.Strategy;
        if (HasText(text, compact, "witcher", "skyrim", "black desert", "blackdesert", "expedition 33", "tales of arise") || compact is "arise")
            return Genre.RolePlaying;
        if (HasText(text, compact, "bloody spell", "pirate warriors", "sekiro", "地下城与勇士", "thornsin", "grand theft auto") || compact is "gtav" or "gta5")
            return Genre.Action;
        return Genre.Uncategorized;
    }

    // Values stored before genres were folded into the current set:
    // 1 FPS, 2 TPS, 3 Action, 4 ARPG, 5 RPG, 6 Strategy, 7 Tactics,
    // 8 Management, 9 Life sim, 10 Adventure, 11 Survival, 12 Racing,
    // 13 Sports, 14 Card, 15 Rhythm, 16 Horror, 17 Casual.
    public static Genre FromLegacy(int value) => value switch
    {
        0 => Genre.Uncategorized,
        1 or 2 => Genre.Shooter,
        3 or 4 => Genre.Action,
        5 => Genre.RolePlaying,
        6 or 7 => Genre.Strategy,
        8 or 9 => Genre.Simulation,
        10 => Genre.Adventure,
        11 or 16 => Genre.Survival,
        12 or 13 => Genre.Sports,
        14 or 15 or 17 => Genre.Casual,
        _ => Genre.Uncategorized,
    };

    private static bool Has(IReadOnlyList<string> labels, params string[] keys)
    {
        foreach (var label in labels)
        {
            foreach (var key in keys)
            {
                if (label.Contains(key, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        return false;
    }

    private static bool HasText(string text, string compact, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (text.Contains(key, StringComparison.OrdinalIgnoreCase))
                return true;
            var folded = Compact(key);
            if (folded.Length >= 4 && compact.Contains(folded, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static string Compact(string value)
    {
        var buffer = new char[value.Length];
        var count = 0;
        foreach (var ch in value)
        {
            if (char.IsLetterOrDigit(ch))
                buffer[count++] = char.ToLowerInvariant(ch);
        }

        return new string(buffer, 0, count);
    }
}
