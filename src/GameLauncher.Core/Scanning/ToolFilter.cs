namespace GameLauncher.Core.Scanning;

internal static class ToolFilter
{
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "nodejs", "node", "npm", "npx", "git", "python", "pythonw", "pip",
        "cheatengine", "gamecheatsmanager", "modorganizer", "modorganizer2", "vortex",
        "snipaste", "wiztree", "wsl", "wsldashboard", "weixin", "wechat", "windterm",
        "vcpkg", "pawnio", "zcode", "xboxservice", "writingassistant", "uiaverify",
        "wegame", "wegamelauncher", "purple", "yxqnethelper", "launcher", "update",
        "x8664", "plugins", "plugin", "downloading",
    };

    public static bool IsInstalledTool(string? title, string installPath)
    {
        var path = installPath.Replace('/', Path.DirectorySeparatorChar);
        if (path.Contains(@"\Windows Kits\", StringComparison.OrdinalIgnoreCase)
            || path.Contains(@"\Microsoft Visual Studio\", StringComparison.OrdinalIgnoreCase)
            || path.Contains(@"\Microsoft Office\", StringComparison.OrdinalIgnoreCase)
            || path.Contains(@"\Google\Update\", StringComparison.OrdinalIgnoreCase)
            || path.Contains($"{Path.DirectorySeparatorChar}nodejs{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
            || path.Contains($"{Path.DirectorySeparatorChar}Plugins{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
            || path.Contains($"{Path.DirectorySeparatorChar}vcpkg{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            return true;

        var folder = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (folder.EndsWith("_Data", StringComparison.OrdinalIgnoreCase))
            return true;
        return IsToolName(folder) || IsToolName(title);
    }

    public static bool IsToolName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;
        var key = new string(value.Where(char.IsLetterOrDigit).ToArray());
        if (key.Length == 0)
            return false;
        if (Names.Contains(key))
            return true;
        return key.Contains("snipaste", StringComparison.OrdinalIgnoreCase)
               || key.Contains("wiztree", StringComparison.OrdinalIgnoreCase)
               || key.Contains("cheatengine", StringComparison.OrdinalIgnoreCase)
               || key.Contains("modorganizer", StringComparison.OrdinalIgnoreCase)
               || key.Contains("windterm", StringComparison.OrdinalIgnoreCase)
               || key.Contains("vcpkg", StringComparison.OrdinalIgnoreCase);
    }
}
