using GameLauncher.Core.Models;
using GameLauncher.Core.Stats;
using GameLauncher.Theming;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;

namespace GameLauncher.Views;

public sealed partial class StatsPage : Page
{
    private bool _themeHooked;

    public StatsPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (ThemeService.Current is { } theme && !_themeHooked)
        {
            theme.Changed += OnThemeChanged;
            _themeHooked = true;
        }

        Render();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (ThemeService.Current is { } theme && _themeHooked)
        {
            theme.Changed -= OnThemeChanged;
            _themeHooked = false;
        }
    }

    private void OnThemeChanged() => Render();

    public void Render()
    {
        var stats = StatsService.Compute(App.Library, heatmapWeeks: 26);

        SubtitleText.Text = $"游戏库共 {stats.TotalGames} 款 · 已启动过 {stats.PlayedGames} 款 · 本月已玩 {Labels.PlayTime(stats.ThisMonthSeconds)}";
        PersonaTitle.Text = stats.PersonaTitle;
        PersonaDetail.Text = stats.PersonaDetail;

        TotalTimeText.Text = stats.TotalSeconds > 0 ? Labels.PlayTime(stats.TotalSeconds) : "0 小时";
        TotalSessionsText.Text = $"共记录 {stats.TotalSessions} 次游玩";

        WeekTimeText.Text = stats.ThisWeekSeconds > 0 ? Labels.PlayTime(stats.ThisWeekSeconds) : "0 分钟";
        WeekDeltaText.Text = FormatWeekDelta(stats.ThisWeekSeconds, stats.LastWeekSeconds);

        CompletedText.Text = $"{stats.CompletedCount} 款通关";
        ProgressBreakdownText.Text = $"正在玩 {stats.PlayingCount} · 待玩 {stats.BacklogCount}";

        StreakText.Text = $"{stats.CurrentStreakDays} 天";
        LongestStreakText.Text = $"历史最长连续 {stats.LongestStreakDays} 天";

        BuildHeatmap(stats.Heatmap);
        BuildTopGames(stats.TopGames);
        BuildTimeBands(stats.TimeBands);
        BuildJourneys(stats.RecentJourneys);
    }

    private static string FormatWeekDelta(long thisWeek, long lastWeek)
    {
        if (lastWeek <= 0)
            return thisWeek > 0 ? "上周无记录，本周已起飞" : "上周也还没有记录";
        var diff = thisWeek - lastWeek;
        var pct = (int)Math.Round(Math.Abs(diff) * 100.0 / lastWeek);
        if (diff > 0)
            return $"较上周 +{pct}%（上周 {Labels.PlayTime(lastWeek)}）";
        if (diff < 0)
            return $"较上周 -{pct}%（上周 {Labels.PlayTime(lastWeek)}）";
        return $"与上周持平（{Labels.PlayTime(lastWeek)}）";
    }

    private void BuildHeatmap(IReadOnlyList<HeatmapDay> days)
    {
        HeatmapGrid.Children.Clear();
        HeatmapGrid.ColumnDefinitions.Clear();
        HeatmapGrid.RowDefinitions.Clear();

        var weeks = (days.Count + 6) / 7;
        // Row 0 = month labels, Rows 1..7 = Mon..Sun
        HeatmapGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(18) });
        for (var r = 0; r < 7; r++)
            HeatmapGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(16) });

        // Col 0 = day-of-week legend
        HeatmapGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        string[] dayNames = ["一", "", "三", "", "五", "", "日"];
        for (var r = 0; r < 7; r++)
        {
            if (dayNames[r].Length == 0)
                continue;
            var label = new TextBlock
            {
                Text = dayNames[r],
                FontSize = 11,
                Foreground = (Brush)Application.Current.Resources["MuteBrush"],
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetRow(label, r + 1);
            Grid.SetColumn(label, 0);
            HeatmapGrid.Children.Add(label);
        }

        var lastMonth = -1;
        for (var w = 0; w < weeks; w++)
        {
            HeatmapGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            var firstIndex = w * 7;
            if (firstIndex < days.Count)
            {
                var month = days[firstIndex].Date.Month;
                if (month != lastMonth)
                {
                    lastMonth = month;
                    var monthLabel = new TextBlock
                    {
                        Text = $"{month}月",
                        FontSize = 10,
                        Foreground = (Brush)Application.Current.Resources["MuteBrush"],
                    };
                    Grid.SetRow(monthLabel, 0);
                    Grid.SetColumn(monthLabel, w + 1);
                    Grid.SetColumnSpan(monthLabel, Math.Min(3, weeks - w));
                    HeatmapGrid.Children.Add(monthLabel);
                }
            }

            for (var d = 0; d < 7; d++)
            {
                var idx = w * 7 + d;
                if (idx >= days.Count)
                    break;
                var day = days[idx];
                var cell = new Border
                {
                    Width = 14,
                    Height = 14,
                    CornerRadius = new CornerRadius(3),
                    Background = new SolidColorBrush(ThemeService.Current!.HeatColor(day.Level)),
                };
                var tip = day.Seconds > 0
                    ? $"{day.Date:yyyy-MM-dd} · 游玩 {Labels.PlayTime(day.Seconds)}"
                    : $"{day.Date:yyyy-MM-dd} · 未游玩";
                ToolTipService.SetToolTip(cell, tip);
                Grid.SetRow(cell, d + 1);
                Grid.SetColumn(cell, w + 1);
                HeatmapGrid.Children.Add(cell);
            }
        }
    }

    private void BuildTopGames(IReadOnlyList<TopGameStat> topGames)
    {
        TopGamesPanel.Children.Clear();
        TopGamesEmpty.Visibility = topGames.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var entry in topGames)
        {
            var game = entry.Game;
            var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(6, 4, 6, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var thumb = new Border
            {
                Width = 36,
                Height = 48,
                CornerRadius = new CornerRadius(6),
                Background = (Brush)Application.Current.Resources["ThumbBrush"],
            };
            if (!string.IsNullOrWhiteSpace(game.CoverPath) && File.Exists(game.CoverPath))
            {
                thumb.Background = new ImageBrush
                {
                    ImageSource = new BitmapImage
                    {
                        DecodePixelWidth = 96,
                        UriSource = new Uri(Path.GetFullPath(game.CoverPath)),
                    },
                    Stretch = Stretch.UniformToFill,
                };
            }

            Grid.SetColumn(thumb, 0);
            row.Children.Add(thumb);

            var info = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            var header = new Grid();
            var title = new TextBlock
            {
                Text = game.Title,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
                Margin = new Thickness(0, 0, 90, 0),
            };
            var duration = new TextBlock
            {
                Text = Labels.PlayTime(entry.Seconds),
                HorizontalAlignment = HorizontalAlignment.Right,
                Foreground = (Brush)Application.Current.Resources["AccentBrush"],
                FontSize = 13,
            };
            header.Children.Add(title);
            header.Children.Add(duration);

            var track = new Border
            {
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = (Brush)Application.Current.Resources["PanelElevatedBrush"],
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            var bar = new ProgressBar
            {
                Minimum = 0,
                Maximum = 100,
                Value = Math.Max(4, entry.Share * 100),
                Foreground = (Brush)Application.Current.Resources["AccentBrush"],
                Background = (Brush)Application.Current.Resources["PanelElevatedBrush"],
                Height = 6,
                CornerRadius = new CornerRadius(3),
            };
            _ = track;

            info.Children.Add(header);
            info.Children.Add(bar);
            Grid.SetColumn(info, 1);
            row.Children.Add(info);

            var button = new Button
            {
                Content = row,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(4),
                CornerRadius = new CornerRadius(8),
            };
            HandCursor.Apply(button);
            var id = game.Id;
            button.Click += (_, _) => (App.Window as MainWindow)?.RevealGame(id);
            TopGamesPanel.Children.Add(button);
        }
    }

    private void BuildTimeBands(IReadOnlyList<TimeBandStat> bands)
    {
        TimeBandsPanel.Children.Clear();
        foreach (var band in bands)
        {
            var stack = new StackPanel { Spacing = 4 };
            var header = new Grid();
            header.Children.Add(new TextBlock
            {
                Text = $"{band.Label}  ({band.Range})",
                FontSize = 13,
            });
            header.Children.Add(new TextBlock
            {
                Text = band.Seconds > 0 ? $"{Labels.PlayTime(band.Seconds)}  ·  {band.Share * 100:0}%" : "0%",
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["MuteBrush"],
                HorizontalAlignment = HorizontalAlignment.Right,
            });
            var bar = new ProgressBar
            {
                Minimum = 0,
                Maximum = 100,
                Value = band.Seconds > 0 ? Math.Max(3, band.Share * 100) : 0,
                Foreground = (Brush)Application.Current.Resources["AccentBrush"],
                Background = (Brush)Application.Current.Resources["PanelElevatedBrush"],
                Height = 6,
                CornerRadius = new CornerRadius(3),
            };
            stack.Children.Add(header);
            stack.Children.Add(bar);
            TimeBandsPanel.Children.Add(stack);
        }
    }

    private void BuildJourneys(IReadOnlyList<JourneyEntry> journeys)
    {
        JourneysPanel.Children.Clear();
        JourneysEmpty.Visibility = journeys.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var entry in journeys)
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var dot = new Border
            {
                Width = 8,
                Height = 8,
                CornerRadius = new CornerRadius(4),
                Background = (Brush)Application.Current.Resources["AccentBrush"],
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(dot, 0);
            row.Children.Add(dot);

            var middle = new StackPanel { Spacing = 1 };
            middle.Children.Add(new TextBlock
            {
                Text = entry.Game.Title,
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            middle.Children.Add(new TextBlock
            {
                Text = entry.StartedAt.ToString("MM-dd HH:mm"),
                FontSize = 11,
                Foreground = (Brush)Application.Current.Resources["MuteBrush"],
            });
            Grid.SetColumn(middle, 1);
            row.Children.Add(middle);

            var time = new TextBlock
            {
                Text = Labels.PlayTime(entry.Seconds),
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["AccentBrush"],
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(time, 2);
            row.Children.Add(time);

            var button = new Button
            {
                Content = row,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(6, 4, 6, 4),
                CornerRadius = new CornerRadius(8),
            };
            HandCursor.Apply(button);
            var id = entry.Game.Id;
            button.Click += (_, _) => (App.Window as MainWindow)?.RevealGame(id);
            JourneysPanel.Children.Add(button);
        }
    }
}
