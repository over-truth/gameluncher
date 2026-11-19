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

        if (Has(values, "first-person shooter", "fps", "第一人称射击"))
            return Genre.Fps;
        if (Has(values, "third-person shooter", "tps", "第三人称射击"))
            return Genre.Tps;
        if (Has(values, "action rpg", "arpg", "hack and slash", "hack & slash", "动作角色扮演"))
            return Genre.Arpg;
        if (Has(values, "turn-based tactics", "tactical rpg", "tactics", "战棋"))
            return Genre.Tactics;
        if (Has(values, "life sim", "dating sim", "raising sim", "模拟养成", "养成"))
            return Genre.LifeSim;
        if (Has(values, "city builder", "management", "模拟经营"))
            return Genre.ManagementSim;
        if (Has(values, "card game", "deckbuilder", "deck building", "卡牌"))
            return Genre.Card;
        if (Has(values, "rhythm", "音乐节奏", "节奏"))
            return Genre.Rhythm;
        if (Has(values, "horror", "恐怖"))
            return Genre.Horror;
        if (Has(values, "survival", "sandbox", "生存", "沙盒"))
            return Genre.Survival;
        if (Has(values, "fighting", "格斗"))
            return Genre.Action;
        if (Has(values, "rpg", "角色扮演"))
            return Genre.Rpg;
        if (Has(values, "strategy", "策略"))
            return Genre.Strategy;
        if (Has(values, "racing", "竞速"))
            return Genre.Racing;
        if (Has(values, "sports", "体育"))
            return Genre.Sports;
        if (Has(values, "puzzle", "adventure", "冒险", "解谜"))
            return Genre.Adventure;
        if (Has(values, "simulation", "模拟"))
            return Genre.ManagementSim;
        if (Has(values, "casual", "休闲"))
            return Genre.Casual;
        if (Has(values, "action", "动作", "shooter", "射击"))
            return Genre.Action;
        return Genre.Uncategorized;
    }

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
}
