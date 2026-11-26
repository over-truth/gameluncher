using System.Globalization;
using System.Text;

namespace GameLauncher.Core.Search;

public static class PinyinSearch
{
    private static readonly CompareInfo ZhCompare = CultureInfo.GetCultureInfo("zh-CN").CompareInfo;

    // Boundary characters sorted in zh-CN Pinyin collation order (A..Z, excluding I/U/V).
    // Each entry is the earliest-collating common character for that Pinyin initial.
    private static readonly (char Initial, string Boundary)[] Boundaries =
    [
        ('a', "啊"),
        ('b', "八"),
        ('c', "嚓"),
        ('d', "哒"),
        ('e', "妸"),
        ('f', "发"),
        ('g', "旮"),
        ('h', "哈"),
        ('j', "丌"),
        ('k', "咔"),
        ('l', "垃"),
        ('m', "妈"),
        ('n', "拿"),
        ('o', "噢"),
        ('p', "趴"),
        ('q', "七"),
        ('r', "呥"),
        ('s', "撒"),
        ('t', "他"),
        ('w', "屲"),
        ('x', "夕"),
        ('y', "丫"),
        ('z', "帀"),
    ];

    public static string Initials(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";

        var sb = new StringBuilder(text.Length);
        var prevWasLatinOrDigit = false;
        var prevWasLower = false;

        foreach (var ch in text)
        {
            if (IsCjk(ch))
            {
                var initial = CjkInitial(ch);
                if (initial != '\0')
                    sb.Append(initial);
                prevWasLatinOrDigit = false;
                prevWasLower = false;
            }
            else if (char.IsAsciiLetter(ch))
            {
                var isUpper = char.IsUpper(ch);
                if (!prevWasLatinOrDigit || (isUpper && prevWasLower))
                    sb.Append(char.ToLowerInvariant(ch));
                prevWasLatinOrDigit = true;
                prevWasLower = !isUpper;
            }
            else if (char.IsAsciiDigit(ch))
            {
                sb.Append(ch);
                prevWasLatinOrDigit = true;
                prevWasLower = false;
            }
            else
            {
                prevWasLatinOrDigit = false;
                prevWasLower = false;
            }
        }

        return sb.ToString();
    }

    public static bool Matches(string? text, string query) => Score(text, query) > 0;

    public static int Score(string? text, string query)
    {
        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(query))
            return 0;

        var trimmed = query.Trim();
        var index = text.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase);
        if (index == 0)
            return 100;
        if (index > 0)
            return 85;

        var compactQuery = Compact(trimmed);
        if (compactQuery.Length == 0)
            return 0;

        var compactText = Compact(text);
        if (compactText.StartsWith(compactQuery, StringComparison.Ordinal))
            return 80;
        if (compactText.Contains(compactQuery, StringComparison.Ordinal))
            return 70;

        // Pinyin & word initials match (e.g. "hsh" -> "黑神话：悟空", "er" -> "Elden Ring")
        var initials = Initials(text);
        if (initials.Length > 0)
        {
            if (initials.StartsWith(compactQuery, StringComparison.Ordinal))
                return 75;
            if (initials.Contains(compactQuery, StringComparison.Ordinal))
                return 65;
            if (compactQuery.Length >= 2 && IsSubsequence(initials, compactQuery))
                return 50;
        }

        // Subsequence match on compact text for ASCII queries (e.g. "w3" -> "witcher3", "cp77" -> "cyberpunk2077")
        if (compactQuery.Length >= 2 && IsSubsequence(compactText, compactQuery))
            return 40;

        return 0;
    }

    internal static char CjkInitial(char ch)
    {
        var s = ch.ToString();
        var low = 0;
        var high = Boundaries.Length - 1;
        var best = -1;

        while (low <= high)
        {
            var mid = (low + high) / 2;
            var cmp = ZhCompare.Compare(s, Boundaries[mid].Boundary, CompareOptions.None);
            if (cmp >= 0)
            {
                best = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        return best >= 0 ? Boundaries[best].Initial : '\0';
    }

    private static bool IsCjk(char ch) => ch is >= '\u4E00' and <= '\u9FFF';

    private static string Compact(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (char.IsLetterOrDigit(ch))
                sb.Append(char.ToLowerInvariant(ch));
        }

        return sb.ToString();
    }

    private static bool IsSubsequence(string haystack, string needle)
    {
        var j = 0;
        for (var i = 0; i < haystack.Length && j < needle.Length; i++)
        {
            if (haystack[i] == needle[j])
                j++;
        }

        return j == needle.Length;
    }
}
