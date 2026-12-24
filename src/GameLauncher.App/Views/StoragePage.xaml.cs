using GameLauncher;
using GameLauncher.Core.Models;
using GameLauncher.Theming;
using GameLauncher.Core.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Pickers;
using Windows.UI;
using WinRT.Interop;

namespace GameLauncher.Views;

public sealed partial class StoragePage : Page
{
    private CancellationTokenSource? _scan;
    private bool _themeHooked;
    private bool _busy;
    private Guid? _firstMissingArtId;

    public StoragePage()
    {
        InitializeComponent();
        Loaded += (_, _) => OnLoaded();
        Unloaded += (_, _) =>
        {
            if (ThemeService.Current is { } theme && _themeHooked)
            {
                theme.Changed -= OnThemeChanged;
                _themeHooked = false;
            }

            _scan?.Cancel();
            _scan?.Dispose();
            _scan = null;
        };
    }

    private void OnThemeChanged() => Refresh();

    private void OnLoaded()
    {
        if (ThemeService.Current is { } theme && !_themeHooked)
        {
            theme.Changed += OnThemeChanged;
            _themeHooked = true;
        }

        var report = StorageRadarService.BuildReport(App.Library);
        Render(report, LibraryHealthService.Analyze(App.Library));

        if (report.UnmeasuredGames > 0 && !_busy)
            _ = RunMeasureAsync(forceRescan: false);
    }

    private void Refresh()
    {
        var report = StorageRadarService.BuildReport(App.Library);
        Render(report, LibraryHealthService.Analyze(App.Library));
    }

    private void Render(StorageRadarReport report, LibraryHealthReport health)
    {
        var issues = health.MissingGames.Count + health.DuplicateGroups.Count + health.MissingArtworkGames.Count;
        var measuredPart = report.MeasuredGames + report.UnmeasuredGames;
        SummaryText.Text =
            $"已测体积 {Labels.FormatBytes(report.TotalGameBytes)} · 已测量 {report.MeasuredGames}/{measuredPart} 款 · 发现 {issues} 处可处理的问题";

        BuildDrives(report.Drives);
        BuildLargest(report.LargestGames);
        BuildDusty(report.DustyLargeGames);
        BuildDuplicates(health.DuplicateGroups);
        BuildMissing(health.MissingGames);
        BuildMissingArt(health.MissingArtworkGames);
    }

    // ---- Header actions ----

    private async void OnScan(object sender, RoutedEventArgs e) => await RunMeasureAsync(forceRescan: false);

    private async void OnRescan(object sender, RoutedEventArgs e) => await RunMeasureAsync(forceRescan: true);

    private async Task RunMeasureAsync(bool forceRescan)
    {
        if (_busy)
            return;

        _busy = true;
        ScanButton.IsEnabled = false;
        RescanButton.IsEnabled = false;
        ProgressArea.Visibility = Visibility.Visible;
        ScanProgressBar.IsIndeterminate = true;
        ScanProgressBar.Value = 0;
        ProgressText.Text = forceRescan ? "正在重新测量全部游戏的体积…" : "正在测量还没算过体积的游戏…";

        _scan?.Cancel();
        _scan?.Dispose();
        _scan = new CancellationTokenSource();
        var token = _scan.Token;

        var progress = new Progress<StorageScanProgress>(update =>
        {
            ScanProgressBar.IsIndeterminate = false;
            ScanProgressBar.Maximum = Math.Max(1, update.Total);
            ScanProgressBar.Value = update.Completed;
            ProgressText.Text = $"正在测量 {update.Completed}/{update.Total}：{update.CurrentTitle}";
        });

        try
        {
            var report = await StorageRadarService.MeasureAllAsync(App.Library, forceRescan, progress, token);
            Render(report, LibraryHealthService.Analyze(App.Library));
            ProgressText.Text = "测量完成。";
        }
        catch (OperationCanceledException)
        {
            ProgressText.Text = "扫描已取消。";
        }
        catch (Exception ex)
        {
            ProgressText.Text = $"测量失败：{ex.Message}";
        }
        finally
        {
            _busy = false;
            ScanButton.IsEnabled = true;
            RescanButton.IsEnabled = true;
            ProgressArea.Visibility = Visibility.Collapsed;
        }
    }

    // ---- Section 1: drives ----

    private void BuildDrives(IReadOnlyList<DriveStorageInfo> drives)
    {
        DrivesPanel.Children.Clear();
        if (drives.Count == 0)
        {
            DrivesPanel.Children.Add(new TextBlock
            {
                Text = "没有读取到固定磁盘信息。",
                Foreground = Resource("MuteBrush"),
            });
            return;
        }

        var totalGames = Math.Max(1, drives.Sum(drive => drive.GamesBytes));
        foreach (var drive in drives)
        {
            var card = new Border
            {
                Background = (Brush)Application.Current.Resources["PanelBrush"],
                BorderBrush = (Brush)Application.Current.Resources["BorderSubtleBrush"],
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(18, 16, 18, 16),
            };

            var stack = new StackPanel { Spacing = 10 };

            var header = new Grid();
            header.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(drive.Label) ? drive.Root : $"{drive.Root}  {drive.Label}",
                FontSize = 15,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            });
            header.Children.Add(new TextBlock
            {
                Text = $"共 {Labels.FormatBytes(drive.TotalBytes)} · 剩余 {Labels.FormatBytes(drive.FreeBytes)}",
                FontSize = 12,
                Foreground = Resource("MuteBrush"),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            });
            stack.Children.Add(header);

            var usage = drive.TotalBytes > 0
                ? Math.Clamp((drive.TotalBytes - drive.FreeBytes) * 100.0 / drive.TotalBytes, 0, 100)
                : 0;
            var share = drive.TotalBytes > 0
                ? Math.Clamp(drive.GamesBytes * 100.0 / drive.TotalBytes, 0, 100)
                : 0;

            stack.Children.Add(new TextBlock
            {
                Text = $"磁盘已用 {usage:0.#}%",
                FontSize = 11,
                Foreground = Resource("MuteBrush"),
            });
            stack.Children.Add(MakeBar(usage, Resource("MuteBrush")));

            var gameLine = new Grid();
            gameLine.Children.Add(new TextBlock
            {
                Text = $"游戏占用 {Labels.FormatBytes(drive.GamesBytes)} · {drive.GameCount} 款",
                FontSize = 12,
                Foreground = Resource("AccentBrush"),
            });
            var shareOfGames = drive.GamesBytes * 100.0 / totalGames;
            gameLine.Children.Add(new TextBlock
            {
                Text = $"占游戏库 {shareOfGames:0.#}% · 占磁盘 {share:0.#}%",
                FontSize = 11,
                Foreground = Resource("MuteBrush"),
                HorizontalAlignment = HorizontalAlignment.Right,
            });
            stack.Children.Add(gameLine);
            stack.Children.Add(MakeBar(share, Resource("AccentBrush")));

            card.Child = stack;
            DrivesPanel.Children.Add(card);
        }
    }

    private static ProgressBar MakeBar(double percent, Brush foreground) => new()
    {
        Minimum = 0,
        Maximum = 100,
        Value = Math.Max(0, Math.Min(100, percent)),
        Foreground = foreground,
        Background = new SolidColorBrush(ThemeService.Current!.GetColor("PanelElevated")),
        Height = 6,
        CornerRadius = new CornerRadius(3),
    };

    // ---- Section 1: largest & dusty ----

    private void BuildLargest(IReadOnlyList<GameStorageEntry> entries)
    {
        LargestGamesPanel.Children.Clear();
        LargestEmpty.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (entries.Count == 0)
            return;

        var max = Math.Max(1, entries.Max(entry => entry.Bytes));
        foreach (var entry in entries)
        {
            var game = entry.Game;
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var thumb = MakeThumb(game, 38, 51);
            Grid.SetColumn(thumb, 0);
            row.Children.Add(thumb);

            var info = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            var titleButton = new Button
            {
                Content = new TextBlock
                {
                    Text = game.Title,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    MaxLines = 1,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
                Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Left,
                HorizontalContentAlignment = HorizontalAlignment.Left,
            };
            HandCursor.Apply(titleButton);
            var id = game.Id;
            titleButton.Click += (_, _) => (App.Window as MainWindow)?.RevealGame(id);
            info.Children.Add(titleButton);
            info.Children.Add(new TextBlock
            {
                Text = $"{Labels.PlatformName(game.Platform)} · 占库内最大体积 {entry.Bytes * 100.0 / max:0.#}%",
                FontSize = 11,
                Foreground = Resource("MuteBrush"),
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            Grid.SetColumn(info, 1);
            row.Children.Add(info);

            var size = new TextBlock
            {
                Text = Labels.FormatBytes(entry.Bytes),
                FontSize = 13,
                Foreground = Resource("AccentBrush"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(size, 2);
            row.Children.Add(size);

            var open = new Button
            {
                Content = "打开目录",
                Style = (Style)Application.Current.Resources["QuietButton"],
                Padding = new Thickness(10, 5, 10, 5),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
            };
            HandCursor.Apply(open);
            var path = game.InstallPath;
            open.Click += (_, _) => OpenFolder(path);
            Grid.SetColumn(open, 3);
            row.Children.Add(open);

            LargestGamesPanel.Children.Add(row);
        }
    }

    private void BuildDusty(IReadOnlyList<GameStorageEntry> entries)
    {
        DustyGamesPanel.Children.Clear();
        DustyEmpty.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (entries.Count == 0)
            return;

        foreach (var entry in entries)
        {
            var game = entry.Game;
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var info = new StackPanel { Spacing = 2 };
            info.Children.Add(new TextBlock
            {
                Text = game.Title,
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            info.Children.Add(new TextBlock
            {
                Text = $"{Labels.LastPlayed(game.LastPlayedAt)} · {Labels.PlatformName(game.Platform)}",
                FontSize = 11,
                Foreground = Resource("MuteBrush"),
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            Grid.SetColumn(info, 0);
            row.Children.Add(info);

            var size = new TextBlock
            {
                Text = Labels.FormatBytes(entry.Bytes),
                FontSize = 12,
                Foreground = Resource("AccentBrush"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(size, 1);
            row.Children.Add(size);

            var button = new Button
            {
                Content = row,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(8, 6, 8, 6),
                CornerRadius = new CornerRadius(8),
            };
            HandCursor.Apply(button);
            var id = game.Id;
            button.Click += (_, _) => (App.Window as MainWindow)?.RevealGame(id);
            DustyGamesPanel.Children.Add(button);
        }
    }

    // ---- Section 2: health ----

    private void BuildDuplicates(IReadOnlyList<DuplicateGroup> groups)
    {
        DuplicatesPanel.Children.Clear();
        DuplicatesEmpty.Visibility = groups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (groups.Count == 0)
            return;

        foreach (var group in groups)
        {
            var card = new Border
            {
                Background = (Brush)Application.Current.Resources["PanelElevatedBrush"],
                BorderBrush = (Brush)Application.Current.Resources["BorderStrongBrush"],
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14, 12, 14, 12),
            };

            var stack = new StackPanel { Spacing = 8 };
            stack.Children.Add(new TextBlock
            {
                Text = $"{group.DisplayTitle}  ·  {group.Duplicates.Count + 1} 条记录",
                FontSize = 14,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });

            var primary = group.RecommendedPrimary;
            stack.Children.Add(new TextBlock
            {
                Text = $"建议保留：{Labels.PlatformName(primary.Platform)} · {Labels.PlayTime(primary.PlayTimeSeconds)} · {primary.Title}",
                FontSize = 12,
                Foreground = Resource("AccentBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });

            foreach (var duplicate in group.Duplicates)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = $"{Labels.PlatformName(duplicate.Platform)} · {duplicate.Title} · {Shorten(duplicate.InstallPath)}",
                    FontSize = 11,
                    Foreground = Resource("MuteBrush"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
            }

            var merge = new Button
            {
                Content = "一键合并",
                Style = (Style)Application.Current.Resources["PrimaryButton"],
                HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(14, 7, 14, 7),
                FontSize = 12,
            };
            HandCursor.Apply(merge);
            var captured = group;
            merge.Click += async (_, _) => await MergeDuplicateGroupAsync(captured);
            stack.Children.Add(merge);

            card.Child = stack;
            DuplicatesPanel.Children.Add(card);
        }
    }

    private async Task MergeDuplicateGroupAsync(DuplicateGroup group)
    {
        var dialog = new ContentDialog
        {
            Title = "合并重复游戏",
            Content = $"把「{group.DisplayTitle}」的 {group.Duplicates.Count} 条重复记录并入建议保留的那一条？游玩时长、标签、封面都会合并，多余的条目会被删除。",
            PrimaryButtonText = "合并",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;

        var merged = 0;
        foreach (var duplicate in group.Duplicates)
        {
            if (App.Library.MergeGames(group.RecommendedPrimary.Id, duplicate.Id))
                merged++;
        }

        Refresh();
        if (merged == 0)
            await Alert("合并没有生效，可能这些条目已经被改动过。");
    }

    private void BuildMissing(IReadOnlyList<GameRecord> games)
    {
        MissingPanel.Children.Clear();
        MissingEmpty.Visibility = games.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (games.Count == 0)
            return;

        foreach (var game in games)
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var info = new StackPanel { Spacing = 2 };
            info.Children.Add(new TextBlock
            {
                Text = game.Title,
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            info.Children.Add(new TextBlock
            {
                Text = $"{Labels.PlatformName(game.Platform)} · 找不到 {Shorten(MissingPath(game))}",
                FontSize = 11,
                Foreground = Resource("MuteBrush"),
                TextWrapping = TextWrapping.Wrap,
            });
            Grid.SetColumn(info, 0);
            row.Children.Add(info);

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
            };

            var locate = new Button
            {
                Content = "重新定位",
                Style = (Style)Application.Current.Resources["QuietButton"],
                Padding = new Thickness(10, 5, 10, 5),
                FontSize = 12,
            };
            HandCursor.Apply(locate);
            locate.Click += async (_, _) => await RelocateAsync(game);
            actions.Children.Add(locate);

            var remove = new Button
            {
                Content = "移除",
                Style = (Style)Application.Current.Resources["QuietButton"],
                Padding = new Thickness(10, 5, 10, 5),
                FontSize = 12,
            };
            HandCursor.Apply(remove);
            remove.Click += async (_, _) => await RemoveAsync(game);
            actions.Children.Add(remove);

            Grid.SetColumn(actions, 1);
            row.Children.Add(actions);

            MissingPanel.Children.Add(row);
        }
    }

    private static string MissingPath(GameRecord game)
    {
        if (!string.IsNullOrWhiteSpace(game.ExecutablePath))
            return game.ExecutablePath;
        return string.IsNullOrWhiteSpace(game.InstallPath) ? "（未记录路径）" : game.InstallPath;
    }

    private async Task RelocateAsync(GameRecord game)
    {
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.Window));
        picker.FileTypeFilter.Add(".exe");
        var file = await picker.PickSingleFileAsync();
        if (file is null)
            return;

        var exe = file.Path;
        var work = Path.GetDirectoryName(exe);
        var install = game.InstallPath;
        if (string.IsNullOrWhiteSpace(install) || !Directory.Exists(install))
            install = work ?? exe;
        if (!App.Library.UpdateLocation(game.Id, install, exe, work))
        {
            await Alert("这个位置已经属于库里的另一个游戏。");
            return;
        }

        Refresh();
    }

    private async Task RemoveAsync(GameRecord game)
    {
        var dialog = new ContentDialog
        {
            Title = "从游戏库移除",
            Content = $"移除「{game.Title}」？磁盘上的游戏文件会留着。",
            PrimaryButtonText = "移除",
            CloseButtonText = "取消",
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;

        App.Library.DeleteGame(game.Id);
        Refresh();
    }

    private void BuildMissingArt(IReadOnlyList<GameRecord> games)
    {
        _firstMissingArtId = games.Count > 0 ? games[0].Id : null;
        if (games.Count == 0)
        {
            MissingArtText.Text = "全部游戏都有封面了。";
            MissingArtText.Foreground = Resource("MuteBrush");
            MissingArtButton.Visibility = Visibility.Collapsed;
            return;
        }

        MissingArtText.Text = $"还有 {games.Count} 款游戏缺封面，挑一款去补齐吧。";
        MissingArtText.Foreground = Resource("InkBrush");
        MissingArtButton.Visibility = Visibility.Visible;
    }

    private void OnOpenMissingArt(object sender, RoutedEventArgs e)
    {
        if (_firstMissingArtId is { } id)
            (App.Window as MainWindow)?.RevealGame(id);
    }

    // ---- Helpers ----

    private void OpenFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return;

        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"\"{path}\"",
            UseShellExecute = true,
        });
    }

    private static string Shorten(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "";
        const int max = 64;
        return path.Length <= max ? path : "…" + path[^max..];
    }

    private static Border MakeThumb(GameRecord game, double width, double height)
    {
        var thumb = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(ThemeService.Current!.GetColor("Thumb")),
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

        return thumb;
    }

    private static Brush Resource(string key) => (Brush)Application.Current.Resources[key];

    private async Task Alert(string message)
    {
        var dialog = new ContentDialog
        {
            Title = "空间与体检",
            Content = message,
            CloseButtonText = "好",
            XamlRoot = XamlRoot,
        };
        await dialog.ShowAsync();
    }
}
