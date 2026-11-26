using GameLauncher.Core.Data;
using GameLauncher.Core.Models;

namespace GameLauncher.Core.Stats;

public sealed record HeatmapDay(DateOnly Date, long Seconds, int Level);

public sealed record TopGameStat(GameRecord Game, long Seconds, double Share);

public sealed record TimeBandStat(string Label, string Range, long Seconds, double Share);

public sealed record JourneyEntry(GameRecord Game, DateTimeOffset StartedAt, long Seconds);

public sealed record LibraryStats(
    int TotalGames,
    int PlayedGames,
    int PlayingCount,
    int CompletedCount,
    int BacklogCount,
    long TotalSeconds,
    long ThisWeekSeconds,
    long LastWeekSeconds,
    long ThisMonthSeconds,
    int TotalSessions,
    int CurrentStreakDays,
    int LongestStreakDays,
    string PersonaTitle,
    string PersonaDetail,
    IReadOnlyList<HeatmapDay> Heatmap,
    IReadOnlyList<TopGameStat> TopGames,
    IReadOnlyList<TimeBandStat> TimeBands,
    IReadOnlyList<JourneyEntry> RecentJourneys);

public static class StatsService
{
    public static LibraryStats Compute(LibraryRepository library, DateTimeOffset? nowOverride = null, int heatmapWeeks = 26)
    {
        var now = (nowOverride ?? DateTimeOffset.Now).ToLocalTime();
        var today = DateOnly.FromDateTime(now.Date);
        var games = library.ListGames().Where(g => !g.IsHidden).ToList();
        var gameMap = games.ToDictionary(g => g.Id);
        var sessions = library.ListSessions();

        var totalSeconds = games.Sum(g => g.PlayTimeSeconds);
        var playedGames = games.Count(g => g.PlayTimeSeconds > 0 || g.LastPlayedAt is not null);
        var playingCount = games.Count(g => g.PlayStatus == PlayStatus.Playing);
        var completedCount = games.Count(g => g.PlayStatus == PlayStatus.Completed);
        var backlogCount = games.Count(g => g.PlayStatus == PlayStatus.Backlog || (g.PlayStatus == PlayStatus.None && g.PlayTimeSeconds == 0 && g.LastPlayedAt is null));

        var sinceMonday = ((int)now.DayOfWeek + 6) % 7;
        var thisWeekStart = new DateTimeOffset(now.Date.AddDays(-sinceMonday), now.Offset);
        var lastWeekStart = thisWeekStart.AddDays(-7);
        var thisMonthStart = new DateTimeOffset(new DateTime(now.Year, now.Month, 1), now.Offset);

        long thisWeek = 0;
        long lastWeek = 0;
        long thisMonth = 0;
        var byDay = new Dictionary<DateOnly, long>();
        long night = 0, morning = 0, afternoon = 0, evening = 0;

        foreach (var session in sessions)
        {
            var local = session.StartedAt.ToLocalTime();
            if (local >= thisWeekStart)
                thisWeek += session.Seconds;
            else if (local >= lastWeekStart)
                lastWeek += session.Seconds;

            if (local >= thisMonthStart)
                thisMonth += session.Seconds;

            var day = DateOnly.FromDateTime(local.Date);
            byDay[day] = byDay.TryGetValue(day, out var existing) ? existing + session.Seconds : session.Seconds;

            var hour = local.Hour;
            if (hour < 6)
                night += session.Seconds;
            else if (hour < 12)
                morning += session.Seconds;
            else if (hour < 18)
                afternoon += session.Seconds;
            else
                evening += session.Seconds;
        }

        // Streaks
        var (currentStreak, longestStreak) = ComputeStreaks(byDay.Keys, today);

        // Heatmap (aligned to Monday of the first week through Sunday of current week)
        var totalDays = heatmapWeeks * 7;
        var startDay = today.AddDays(-(sinceMonday + (heatmapWeeks - 1) * 7));
        var heatmap = new List<HeatmapDay>(totalDays);
        for (var i = 0; i < totalDays; i++)
        {
            var date = startDay.AddDays(i);
            var secs = byDay.TryGetValue(date, out var s) ? s : 0;
            heatmap.Add(new HeatmapDay(date, secs, HeatLevel(secs)));
        }

        // Top games
        var topPool = games
            .Where(g => g.PlayTimeSeconds > 0)
            .OrderByDescending(g => g.PlayTimeSeconds)
            .ThenBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase)
            .Take(8)
            .ToList();
        var topMax = topPool.Count > 0 ? topPool[0].PlayTimeSeconds : 1L;
        var topGames = topPool
            .Select(g => new TopGameStat(g, g.PlayTimeSeconds, topMax > 0 ? (double)g.PlayTimeSeconds / topMax : 0))
            .ToList();

        // Time bands
        var bandTotal = Math.Max(1L, night + morning + afternoon + evening);
        var timeBands = new List<TimeBandStat>
        {
            new("深夜", "00:00 – 06:00", night, (double)night / bandTotal),
            new("上午", "06:00 – 12:00", morning, (double)morning / bandTotal),
            new("下午", "12:00 – 18:00", afternoon, (double)afternoon / bandTotal),
            new("晚间", "18:00 – 24:00", evening, (double)evening / bandTotal),
        };

        // Persona
        var (personaTitle, personaDetail) = ComputePersona(sessions.Count, night, morning, afternoon, evening, currentStreak, completedCount);

        // Recent journeys
        var journeys = new List<JourneyEntry>();
        foreach (var session in sessions)
        {
            if (gameMap.TryGetValue(session.GameId, out var game))
                journeys.Add(new JourneyEntry(game, session.StartedAt.ToLocalTime(), session.Seconds));
            if (journeys.Count >= 20)
                break;
        }

        return new LibraryStats(
            TotalGames: games.Count,
            PlayedGames: playedGames,
            PlayingCount: playingCount,
            CompletedCount: completedCount,
            BacklogCount: backlogCount,
            TotalSeconds: totalSeconds,
            ThisWeekSeconds: thisWeek,
            LastWeekSeconds: lastWeek,
            ThisMonthSeconds: thisMonth,
            TotalSessions: sessions.Count,
            CurrentStreakDays: currentStreak,
            LongestStreakDays: longestStreak,
            PersonaTitle: personaTitle,
            PersonaDetail: personaDetail,
            Heatmap: heatmap,
            TopGames: topGames,
            TimeBands: timeBands,
            RecentJourneys: journeys);
    }

    private static (int Current, int Longest) ComputeStreaks(IEnumerable<DateOnly> activeDays, DateOnly today)
    {
        var sorted = activeDays.Distinct().OrderBy(d => d).ToList();
        if (sorted.Count == 0)
            return (0, 0);

        var longest = 1;
        var run = 1;
        for (var i = 1; i < sorted.Count; i++)
        {
            if (sorted[i].DayNumber - sorted[i - 1].DayNumber == 1)
            {
                run++;
                if (run > longest)
                    longest = run;
            }
            else
            {
                run = 1;
            }
        }

        var set = sorted.ToHashSet();
        var anchor = set.Contains(today) ? today : today.AddDays(-1);
        var current = 0;
        while (set.Contains(anchor))
        {
            current++;
            anchor = anchor.AddDays(-1);
        }

        return (current, longest);
    }

    private static int HeatLevel(long seconds) => seconds switch
    {
        <= 0 => 0,
        < 1800 => 1,    // < 30 min
        < 5400 => 2,    // 30 min - 1.5 h
        < 10800 => 3,   // 1.5 h - 3 h
        _ => 4,         // >= 3 h
    };

    private static (string Title, string Detail) ComputePersona(
        int sessionCount,
        long night,
        long morning,
        long afternoon,
        long evening,
        int streak,
        int completed)
    {
        if (sessionCount == 0)
            return ("蓄势待发", "开启你的第一局游戏，足迹将自动记录在这里。");

        if (streak >= 7)
            return ("连胜不辍", $"已连续 {streak} 天打卡游戏，手感正火热。");

        var max = Math.Max(Math.Max(night, morning), Math.Max(afternoon, evening));
        if (max == night && night > 0)
            return ("深夜守夜人", "你最享受万籁俱寂后的凌晨游戏时光。");
        if (max == evening && evening > 0)
            return ("晚间沉浸派", "夜幕降临后，才是属于你的头号玩家时间。");
        if (max == afternoon && afternoon > 0)
            return ("午后漫游者", "你偏爱在午后悠闲地展开一段冒险。");
        if (completed >= 3)
            return ("通关猎手", $"已经通关 {completed} 款作品，执行力拉满。");
        return ("晨光冒险家", "清早开机，活力满满的一天从游戏开始。");
    }
}
