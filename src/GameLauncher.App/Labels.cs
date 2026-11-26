using GameLauncher.Core.Models;

namespace GameLauncher;

public static class Labels
{
    public static string GenreName(Genre genre) => genre switch
    {
        Genre.Shooter => "射击",
        Genre.Action => "动作",
        Genre.RolePlaying => "角色扮演",
        Genre.Strategy => "策略",
        Genre.Simulation => "模拟",
        Genre.Adventure => "冒险",
        Genre.Sports => "竞速体育",
        Genre.Casual => "休闲",
        Genre.Survival => "生存",
        _ => "未分类",
    };

    public static string PlatformName(GamePlatform platform) => platform switch
    {
        GamePlatform.Steam => "Steam",
        GamePlatform.Epic => "Epic",
        GamePlatform.Gog => "GOG",
        GamePlatform.Xbox => "Xbox",
        GamePlatform.Standalone => "独立游戏",
        _ => "未知来源",
    };

    public static string PlayTime(long seconds)
    {
        if (seconds <= 0)
            return "时长还没记上";
        if (seconds < 60)
            return "不到 1 分钟";
        if (seconds < 3600)
            return $"{seconds / 60} 分钟";
        var hours = seconds / 3600d;
        return hours >= 10 ? $"{hours:0} 小时" : $"{hours:0.0} 小时";
    }

    public static string LastPlayed(DateTimeOffset? when)
    {
        if (when is null)
            return "还没启动过";
        var local = when.Value.ToLocalTime();
        var today = DateTime.Today;
        if (local.Date == today)
            return "今天玩过";
        if (local.Date == today.AddDays(-1))
            return "昨天玩过";
        return $"上次 {local:yyyy-MM-dd}";
    }

    public static DateTimeOffset WeekStart()
    {
        var today = DateTime.Today;
        var sinceMonday = ((int)today.DayOfWeek + 6) % 7;
        return new DateTimeOffset(today.AddDays(-sinceMonday));
    }

    public static IReadOnlyList<Genre> GenreOrder { get; } =
    [
        Genre.Shooter,
        Genre.Action,
        Genre.RolePlaying,
        Genre.Strategy,
        Genre.Simulation,
        Genre.Adventure,
        Genre.Sports,
        Genre.Casual,
        Genre.Survival,
        Genre.Uncategorized,
    ];

    public static IReadOnlyList<GenreOption> AllGenres { get; } =
        GenreOrder.Select(genre => new GenreOption(genre, GenreName(genre))).ToArray();

    public static IReadOnlyList<GenreFilter> GenreFilters { get; } =
        new GenreFilter[] { new(null, "全部类型") }.Concat(AllGenres.Select(option => new GenreFilter(option.Genre, option.Name))).ToArray();

    public static IReadOnlyList<SortOption> Sorts { get; } =
    [
        new(GameSort.Recent, "最近玩过"),
        new(GameSort.Name, "名称"),
        new(GameSort.PlayTime, "游玩时长"),
        new(GameSort.Added, "添加时间"),
        new(GameSort.Genre, "类型"),
        new(GameSort.Platform, "平台"),
        new(GameSort.Custom, "自定义顺序"),
    ];

    public static IReadOnlyList<PlatformFilter> PlatformFilters { get; } =
        new PlatformFilter[] { new(null, "全部平台") }
            .Concat(new GamePlatform[]
            {
                GamePlatform.Steam,
                GamePlatform.Epic,
                GamePlatform.Gog,
                GamePlatform.Xbox,
                GamePlatform.Standalone,
            }.Select(platform => new PlatformFilter(platform, PlatformName(platform))))
            .ToArray();

    public static IReadOnlyList<KindOption> LaunchKinds { get; } =
    [
        new(LaunchKind.Platform, "通过平台"),
        new(LaunchKind.Executable, "直接运行"),
    ];
}

public sealed record GenreOption(Genre Genre, string Name);
public sealed record GenreFilter(Genre? Genre, string Name);
public sealed record PlatformFilter(GamePlatform? Platform, string Name);
public sealed record SortOption(GameSort Sort, string Name);
public sealed record KindOption(LaunchKind Kind, string Name);

public enum GameSort
{
    Recent,
    Name,
    PlayTime,
    Added,
    Genre,
    Platform,
    Custom,
}
