using GameLauncher.Core.Launching;
using GameLauncher.Core.Models;
using GameLauncher.Core.Scanning;
using GameLauncher.Core.Search;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using WinRT.Interop;

namespace GameLauncher;

public sealed partial class MainWindow : Window
{
    private sealed record PaletteEntry(string Title, string Subtitle, string Glyph, GameRecord? Game, Action Run, Action? SecondaryRun = null);

    private readonly TrayIcon _tray;
    private readonly List<PaletteEntry> _paletteEntries = [];
    private bool _quitting;
    private bool _trayHinted;
    private Guid? _putAwayFor;
    private Guid? _postSessionGameId;

    public MainWindow()
    {
        InitializeComponent();
        ApplyIcon();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragRegion);
        StyleCaption();
        RootFrame.Navigated += (_, args) => Highlight(args.SourcePageType);
        RootHost.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnRootKey), true);
        RootFrame.Navigate(typeof(Views.LibraryPage));

        _tray = new TrayIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"), "游戏启动器");
        _tray.Invoked += () => DispatcherQueue.TryEnqueue(Summon);
        _tray.HotkeyInvoked += () => DispatcherQueue.TryEnqueue(() =>
        {
            Summon();
            OpenPalette();
        });
        _tray.Menu = TrayMenu;
        AppWindow.Closing += OnClosing;
        App.Launcher.ActivityChanged += OnLaunchActivity;
    }

    public void Summon()
    {
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Activate();
        TrayIcon.BringToFront(WindowNative.GetWindowHandle(this));
    }

    public void RevealGame(Guid id, string? problem = null) => ShowGame(id, problem);

    private void ShowGame(Guid id, string? problem = null)
    {
        if (RootFrame.Content is not Views.LibraryPage)
            RootFrame.Navigate(typeof(Views.LibraryPage));
        (RootFrame.Content as Views.LibraryPage)?.Reveal(id, problem);
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_quitting)
            return;
        args.Cancel = true;
        sender.Hide();
        if (_trayHinted)
            return;
        _trayHinted = true;
        _tray.Notify("游戏启动器还在托盘里", $"按 {_tray.HotkeyLabel} 随时呼出快启；单击托盘图标打开，右键可快速启动或退出。");
    }

    private void Quit()
    {
        _quitting = true;
        App.Launcher.ActivityChanged -= OnLaunchActivity;
        _tray.Dispose();
        Application.Current.Exit();
    }

    private IReadOnlyList<TrayItem> TrayMenu()
    {
        var items = new List<TrayItem>();
        var recent = App.Library.ListGames()
            .Where(game => !game.IsHidden && game.LastPlayedAt is not null)
            .OrderByDescending(game => game.LastPlayedAt)
            .Take(6);
        foreach (var game in recent)
        {
            var id = game.Id;
            var state = App.Launcher.StateOf(id);
            var text = state switch
            {
                LaunchState.Starting => $"{game.Title}（正在启动）",
                LaunchState.Running => $"{game.Title}（正在运行）",
                _ => game.Title,
            };
            items.Add(new TrayItem(text, () => DispatcherQueue.TryEnqueue(() => PlayFromTray(id)), state == LaunchState.Idle));
        }

        if (items.Count > 0)
            items.Add(TrayItem.Separator);
        items.Add(new TrayItem($"快速启动面板 ({_tray.HotkeyLabel})", () => DispatcherQueue.TryEnqueue(() =>
        {
            Summon();
            OpenPalette();
        })));
        items.Add(new TrayItem("打开游戏库", () => DispatcherQueue.TryEnqueue(Summon)));
        items.Add(new TrayItem("退出", () => DispatcherQueue.TryEnqueue(Quit)));
        return items;
    }

    private void PlayFromTray(Guid id)
    {
        var game = App.Library.Get(id);
        if (game is null)
            return;
        if (!InstallStatus.IsPresent(game) || game.DefaultProfile is not { } profile)
        {
            Summon();
            ShowGame(id);
            return;
        }

        try
        {
            App.Launcher.Launch(game, profile);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            Summon();
            ShowGame(id, ex.Message);
        }
    }

    private void OnLaunchActivity(object? sender, LaunchActivity activity)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (AppWindow.Presenter is not OverlappedPresenter presenter)
                return;
            if (activity.State == LaunchState.Running)
            {
                if (AppWindow.IsVisible && presenter.State != OverlappedPresenterState.Minimized)
                {
                    presenter.Minimize();
                    _putAwayFor = activity.GameId;
                }

                return;
            }

            if (activity.State != LaunchState.Idle)
                return;

            var wasPutAway = _putAwayFor == activity.GameId;
            if (wasPutAway)
                _putAwayFor = null;

            if (wasPutAway && AppWindow.IsVisible && presenter.State == OverlappedPresenterState.Minimized)
            {
                Summon();
                ShowGame(activity.GameId);
            }

            if (activity.Result is SessionResult.Recorded or SessionResult.TooShort)
                HandlePostSession(activity);
        });
    }

    private void HandlePostSession(LaunchActivity activity)
    {
        var game = App.Library.Get(activity.GameId);
        if (game is null)
            return;

        string? backupNotice = null;
        if (game.AutoBackupSaves && !string.IsNullOrWhiteSpace(game.SavePath))
        {
            _ = Task.Run(() =>
            {
                try
                {
                    var info = App.Saves.Backup(game, "退出自动备份");
                    var msg = $"已自动备份本地存档（{Labels.FormatBytes(info.SizeBytes)}）";
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (PostSessionBar.Visibility == Visibility.Visible && _postSessionGameId == game.Id)
                        {
                            PostSessionSub.Text = msg;
                            PostSessionSub.Visibility = Visibility.Visible;
                        }
                    });
                }
                catch
                {
                }
            });
            backupNotice = "正在后台自动备份本地存档…";
        }

        if (activity.Result != SessionResult.Recorded)
            return;

        _postSessionGameId = game.Id;
        PostSessionTitle.Text = $"刚刚玩了「{game.Title}」 {Labels.PlayTime(activity.Seconds)} — 记一句进度备忘？";
        PostSessionSub.Text = backupNotice ?? "";
        PostSessionSub.Visibility = string.IsNullOrEmpty(backupNotice) ? Visibility.Collapsed : Visibility.Visible;
        PostSessionNoteBox.Text = game.ProgressNote ?? "";
        PostSessionBar.Visibility = Visibility.Visible;
    }

    private void OnPostSessionNoteKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            SavePostSessionNote();
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Escape)
        {
            PostSessionBar.Visibility = Visibility.Collapsed;
            e.Handled = true;
        }
    }

    private void OnSavePostSessionNote(object sender, RoutedEventArgs e) => SavePostSessionNote();

    private void OnDismissPostSession(object sender, RoutedEventArgs e) => PostSessionBar.Visibility = Visibility.Collapsed;

    private void SavePostSessionNote()
    {
        if (_postSessionGameId is not Guid id)
            return;
        var note = PostSessionNoteBox.Text.Trim();
        App.Library.UpdateProgressNote(id, note.Length == 0 ? null : note);
        PostSessionBar.Visibility = Visibility.Collapsed;
        if (RootFrame.Content is Views.LibraryPage page)
            page.ReloadExternal();
    }

    // ---- Global Command Palette (Ctrl+K / Alt+Space) ----

    private void OpenPalette()
    {
        PaletteOverlay.Visibility = Visibility.Visible;
        PaletteSearchBox.Text = "";
        RebuildPaletteList("");
        PaletteSearchBox.Focus(FocusState.Keyboard);
    }

    private void ClosePalette() => PaletteOverlay.Visibility = Visibility.Collapsed;

    private void OnQuickPaletteClick(object sender, RoutedEventArgs e) => OpenPalette();

    private void OnQuickRandomClick(object sender, RoutedEventArgs e) => LaunchRandomFromAnywhere();

    private void LaunchRandomFromAnywhere()
    {
        if (RootFrame.Content is not Views.LibraryPage)
            RootFrame.Navigate(typeof(Views.LibraryPage));
        (RootFrame.Content as Views.LibraryPage)?.OpenRandomPicker();
    }

    private void OnPaletteBackdropPressed(object sender, PointerRoutedEventArgs e) => ClosePalette();

    private void OnPaletteCardPressed(object sender, PointerRoutedEventArgs e) => e.Handled = true;

    private void OnPaletteTextChanged(object sender, TextChangedEventArgs e) => RebuildPaletteList(PaletteSearchBox.Text);

    private void OnPaletteKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            ClosePalette();
            e.Handled = true;
            return;
        }

        if (e.Key == VirtualKey.Down && PaletteList.Items.Count > 0)
        {
            var next = Math.Min(PaletteList.Items.Count - 1, Math.Max(0, PaletteList.SelectedIndex + 1));
            PaletteList.SelectedIndex = next;
            PaletteList.ScrollIntoView(PaletteList.SelectedItem);
            e.Handled = true;
            return;
        }

        if (e.Key == VirtualKey.Up && PaletteList.Items.Count > 0)
        {
            var prev = Math.Max(0, PaletteList.SelectedIndex - 1);
            PaletteList.SelectedIndex = prev;
            PaletteList.ScrollIntoView(PaletteList.SelectedItem);
            e.Handled = true;
            return;
        }

        if (e.Key == VirtualKey.Enter && PaletteList.SelectedIndex >= 0 && PaletteList.SelectedIndex < _paletteEntries.Count)
        {
            var shift = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
            var entry = _paletteEntries[PaletteList.SelectedIndex];
            ClosePalette();
            if (shift && entry.SecondaryRun is not null)
                entry.SecondaryRun();
            else
                entry.Run();
            e.Handled = true;
        }
    }

    private void OnPaletteItemClick(object sender, ItemClickEventArgs e)
    {
        var idx = PaletteList.Items.IndexOf(e.ClickedItem);
        if (idx < 0 || idx >= _paletteEntries.Count)
            return;
        var entry = _paletteEntries[idx];
        ClosePalette();
        entry.Run();
    }

    private void RebuildPaletteList(string rawQuery)
    {
        var query = rawQuery.Trim();
        _paletteEntries.Clear();
        PaletteList.Items.Clear();

        var commands = new List<(string Keywords, PaletteEntry Entry)>
        {
            ("random chou 抽游 今天玩什么 随机", new PaletteEntry("今天玩什么（随机抽签）", "从游戏库里翻牌挑一款马上开玩", "\uE8B1", null, LaunchRandomFromAnywhere)),
            ("stats zuji 足迹 统计 热力图", new PaletteEntry("打开游玩足迹与统计", "查看近半年热力图、时长排行与时间轴", "\uE9D2", null, () => Go(typeof(Views.StatsPage)))),
            ("scan saomiao 扫描 导入", new PaletteEntry("扫描新游戏", "扫描各平台安装清单或本地磁盘", "\uE721", null, () => Go(typeof(Views.ScanPage)))),
            ("view grid hall 视图 展厅 网格", new PaletteEntry("切换展厅 / 网格视图", "在沉浸展厅与平铺网格间快速切换", "\uE8A9", null, () =>
            {
                Go(typeof(Views.LibraryPage));
                (RootFrame.Content as Views.LibraryPage)?.ToggleView();
            })),
        };

        var games = App.Library.ListGames().Where(g => !g.IsHidden).ToList();
        if (query.Length == 0)
        {
            foreach (var g in games.OrderByDescending(g => g.LastPlayedAt ?? DateTimeOffset.MinValue).ThenByDescending(g => g.IsFavorite).Take(7))
                _paletteEntries.Add(MakeGamePaletteEntry(g));
            foreach (var (_, cmd) in commands)
                _paletteEntries.Add(cmd);
        }
        else
        {
            var ranked = new List<(int Score, PaletteEntry Entry)>();
            foreach (var g in games)
            {
                var best = Math.Max(
                    PinyinSearch.Score(g.Title, query),
                    Math.Max(
                        PinyinSearch.Score(Labels.PlatformName(g.Platform), query),
                        PinyinSearch.Score(Labels.GenreName(g.Genre), query)));
                foreach (var tag in g.Tags)
                {
                    var s = PinyinSearch.Score(tag, query);
                    if (s > best)
                        best = s;
                }

                if (best > 0)
                    ranked.Add((best + (g.LastPlayedAt is not null ? 5 : 0), MakeGamePaletteEntry(g)));
            }

            foreach (var (keywords, cmd) in commands)
            {
                var score = Math.Max(PinyinSearch.Score(cmd.Title, query), PinyinSearch.Score(keywords, query));
                if (score > 0)
                    ranked.Add((score, cmd));
            }

            foreach (var (_, entry) in ranked.OrderByDescending(x => x.Score).Take(10))
                _paletteEntries.Add(entry);
        }

        foreach (var entry in _paletteEntries)
            PaletteList.Items.Add(BuildPaletteRow(entry));

        if (PaletteList.Items.Count > 0)
            PaletteList.SelectedIndex = 0;
    }

    private PaletteEntry MakeGamePaletteEntry(GameRecord game)
    {
        var id = game.Id;
        var note = string.IsNullOrWhiteSpace(game.ProgressNote) ? "" : $" · 进度：{game.ProgressNote}";
        var sub = $"{Labels.PlatformName(game.Platform)} · {Labels.PlayTime(game.PlayTimeSeconds)}{note}";
        return new PaletteEntry(
            game.Title,
            sub,
            "\uE768",
            game,
            Run: () => PlayFromTray(id),
            SecondaryRun: () => ShowGame(id));
    }

    private static Grid BuildPaletteRow(PaletteEntry entry)
    {
        var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(6, 6, 6, 6) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new FontIcon
        {
            Glyph = entry.Glyph,
            FontSize = 15,
            Foreground = entry.Game is not null
                ? (Brush)Application.Current.Resources["GoldBrush"]
                : (Brush)Application.Current.Resources["MuteBrush"],
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        Grid.SetColumn(icon, 0);
        row.Children.Add(icon);

        var textStack = new StackPanel { Spacing = 2 };
        textStack.Children.Add(new TextBlock
        {
            Text = entry.Title,
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        textStack.Children.Add(new TextBlock
        {
            Text = entry.Subtitle,
            FontSize = 11,
            Foreground = (Brush)Application.Current.Resources["MuteBrush"],
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        Grid.SetColumn(textStack, 1);
        row.Children.Add(textStack);

        var hint = new TextBlock
        {
            Text = entry.Game is not null ? "启动" : "执行",
            FontSize = 11,
            Foreground = (Brush)Application.Current.Resources["MuteBrush"],
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(hint, 2);
        row.Children.Add(hint);

        return row;
    }

    // ---- Drag & Drop .exe / .lnk anywhere onto MainWindow ----

    private void OnRootDragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
            return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "加入游戏库";
        DropOverlay.Visibility = Visibility.Visible;
    }

    private void OnRootDragLeave(object sender, DragEventArgs e) => DropOverlay.Visibility = Visibility.Collapsed;

    private async void OnRootDrop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
            return;

        IReadOnlyList<IStorageItem> items;
        try
        {
            items = await e.DataView.GetStorageItemsAsync();
        }
        catch
        {
            return;
        }

        Guid? lastAdded = null;
        foreach (var item in items)
        {
            if (item is not StorageFile file)
                continue;

            var ext = Path.GetExtension(file.Path);
            string exePath;
            string arguments = "";
            string? workDir = null;
            string suggestedTitle = Path.GetFileNameWithoutExtension(file.Path);

            if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                var resolved = ShortcutResolver.Resolve(file.Path);
                if (resolved is null || !resolved.TargetPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(resolved.TargetPath))
                    continue;
                exePath = resolved.TargetPath;
                arguments = resolved.Arguments;
                workDir = string.IsNullOrWhiteSpace(resolved.WorkingDirectory) ? Path.GetDirectoryName(exePath) : resolved.WorkingDirectory;
            }
            else if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase))
            {
                exePath = file.Path;
                workDir = Path.GetDirectoryName(exePath);
            }
            else
            {
                continue;
            }

            var input = new TextBox { Header = "游戏名称", Text = suggestedTitle };
            var dialog = new ContentDialog
            {
                Title = "拖入添加游戏",
                Content = new StackPanel
                {
                    Spacing = 8,
                    Children =
                    {
                        input,
                        new TextBlock
                        {
                            Text = exePath,
                            FontSize = 11,
                            Foreground = (Brush)Application.Current.Resources["MuteBrush"],
                            TextWrapping = TextWrapping.Wrap,
                        },
                    },
                },
                PrimaryButtonText = "加入游戏库",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = RootHost.XamlRoot,
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                continue;

            var directory = Path.GetDirectoryName(exePath) ?? exePath;
            var leaf = Path.GetFileName(directory);
            if (leaf.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                leaf.Equals("binaries", StringComparison.OrdinalIgnoreCase) ||
                leaf.Equals("win64", StringComparison.OrdinalIgnoreCase) ||
                leaf.Equals("x64", StringComparison.OrdinalIgnoreCase))
            {
                directory = Path.GetDirectoryName(directory) ?? directory;
            }

            var title = string.IsNullOrWhiteSpace(input.Text) ? suggestedTitle : input.Text.Trim();
            App.Library.AddOrUpgrade(new DetectedGame
            {
                Title = title,
                Platform = GamePlatform.Standalone,
                InstallPath = directory,
                ExecutablePath = exePath,
                WorkingDirectory = workDir ?? Path.GetDirectoryName(exePath),
                Arguments = arguments,
                Confidence = DetectionConfidence.High,
            });

            var found = App.Library.ListGames().FirstOrDefault(g =>
                string.Equals(PathNormalizer.Normalize(g.InstallPath), PathNormalizer.Normalize(directory), StringComparison.OrdinalIgnoreCase));
            if (found is not null)
                lastAdded = found.Id;
        }

        if (lastAdded is Guid id)
        {
            if (RootFrame.Content is Views.LibraryPage page)
                page.ReloadExternal();
            ShowGame(id);
        }
    }

    // ---- Keyboard & Navigation ----

    private void OnRootKey(object sender, KeyRoutedEventArgs e)
    {
        var ctrl = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;

        if (ctrl && e.Key == VirtualKey.K)
        {
            if (PaletteOverlay.Visibility == Visibility.Visible)
                ClosePalette();
            else
                OpenPalette();
            e.Handled = true;
            return;
        }

        if (PaletteOverlay.Visibility == Visibility.Visible)
        {
            if (e.Key == VirtualKey.Escape)
            {
                ClosePalette();
                e.Handled = true;
            }

            return;
        }

        if (RootFrame.Content is not Views.LibraryPage page)
            return;
        if (page.HandleKey(e.Key, ctrl))
            e.Handled = true;
    }

    private void ShowLibrary(object sender, RoutedEventArgs e) => Go(typeof(Views.LibraryPage));

    private void ShowStats(object sender, RoutedEventArgs e) => Go(typeof(Views.StatsPage));

    private void ShowScan(object sender, RoutedEventArgs e) => Go(typeof(Views.ScanPage));

    private void Go(Type page)
    {
        if (RootFrame.CurrentSourcePageType != page)
            RootFrame.Navigate(page);
    }

    private void Highlight(Type page)
    {
        var gold = (Brush)Application.Current.Resources["GoldBrush"];
        var quiet = new SolidColorBrush(Color.FromArgb(255, 28, 33, 44));
        var darkInk = new SolidColorBrush(Color.FromArgb(255, 26, 18, 6));
        var lightInk = (Brush)Application.Current.Resources["InkBrush"];

        void Paint(Button button, bool active)
        {
            button.Background = active ? gold : quiet;
            button.Foreground = active ? darkInk : lightInk;
        }

        Paint(LibraryButton, page == typeof(Views.LibraryPage));
        Paint(StatsButton, page == typeof(Views.StatsPage));
        Paint(ScanButton, page == typeof(Views.ScanPage));
    }

    private void ApplyIcon()
    {
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (File.Exists(icon))
            AppWindow.SetIcon(icon);
        var png = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.png");
        if (File.Exists(png))
            TitleIcon.Source = new BitmapImage(new Uri(png));
    }

    private void StyleCaption()
    {
        var title = AppWindow.TitleBar;
        var ink = Color.FromArgb(255, 246, 241, 231);
        title.ButtonBackgroundColor = Colors.Transparent;
        title.ButtonInactiveBackgroundColor = Colors.Transparent;
        title.ButtonForegroundColor = ink;
        title.ButtonInactiveForegroundColor = Color.FromArgb(255, 167, 160, 148);
        title.ButtonHoverBackgroundColor = Color.FromArgb(40, 255, 255, 255);
        title.ButtonPressedBackgroundColor = Color.FromArgb(64, 255, 255, 255);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 1024;
            presenter.PreferredMinimumHeight = 680;
        }

        AppWindow.Resize(new SizeInt32(1360, 860));
    }
}
