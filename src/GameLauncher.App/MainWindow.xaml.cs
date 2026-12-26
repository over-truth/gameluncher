using GameLauncher.Core.Launching;
using GameLauncher.Core.Models;
using GameLauncher.Core.Scanning;
using GameLauncher.Core.Search;
using GameLauncher.Core.Storage;
using GameLauncher.Theming;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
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
    private readonly GamepadController _gamepad;
    private readonly List<PaletteEntry> _paletteEntries = [];
    private List<DetectedGame> _silentNewGames = [];
    private bool _quitting;
    private bool _trayHinted;
    private bool _isFullscreen;
    private Guid? _putAwayFor;
    private Guid? _splashGameId;
    private Guid? _postSessionGameId;
    private Type _currentPageType = typeof(Views.LibraryPage);
    private double _railWidth = 96;

    public MainWindow()
    {
        InitializeComponent();
        ApplyIcon();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragRegion);
        if (ThemeService.Current is { } theme)
            theme.Changed += () => DispatcherQueue.TryEnqueue(ApplyTheme);
        ApplyTheme();
        SizeWindow();
        _tray = new TrayIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Youxia.ico"), "游匣");
        _tray.Invoked += () => DispatcherQueue.TryEnqueue(Summon);
        _tray.HotkeyInvoked += () => DispatcherQueue.TryEnqueue(() =>
        {
            Summon();
            OpenPalette();
        });
        _tray.Menu = TrayMenu;

        _gamepad = new GamepadController(DispatcherQueue);
        _gamepad.ConnectionChanged += _ => UpdateGamepadHud();
        _gamepad.ActionPressed += OnGamepadAction;

        RootFrame.Navigated += (_, args) =>
        {
            _currentPageType = args.SourcePageType;
            Highlight(args.SourcePageType);
            if (_isFullscreen && RootFrame.Content is Views.LibraryPage page)
                page.SetBigPictureMode(true);
            UpdateGamepadHud();
        };
        RootHost.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnRootKey), true);
        RootFrame.Navigate(typeof(Views.LibraryPage));

        AppWindow.Closing += OnClosing;
        App.Launcher.ActivityChanged += OnLaunchActivity;
        App.Music.StateChanged += () => DispatcherQueue.TryEnqueue(UpdateMusicButton);
        Activated += (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated)
            {
                _gamepad.Enabled = false;
            }
            else
            {
                _gamepad.Enabled = true;
                App.Music.Resume();
            }
        };

        UpdateMusicButton();
        UpdateGamepadHud();
        StartBackgroundSilentScan();
        StartDeferredRepair();
    }

    public void Summon()
    {
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Activate();
        TrayIcon.BringToFront(WindowNative.GetWindowHandle(this));
        _gamepad.Enabled = true;
        App.Music.Resume();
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
        App.Music.Suspend();
        _gamepad.Enabled = false;
        sender.Hide();
        if (_trayHinted)
            return;
        _trayHinted = true;
        _tray.Notify("游匣还在托盘里", $"按 {_tray.HotkeyLabel} 随时呼出快启；单击托盘图标打开，右键可快速启动或退出。");
    }

    private void Quit()
    {
        _quitting = true;
        ThemeService.Current?.SaveNow();
        App.Launcher.ActivityChanged -= OnLaunchActivity;
        _gamepad.Dispose();
        App.Music.Dispose();
        _tray.Dispose();
        Application.Current.Exit();
    }

    // ---- Background Silent Platform Scan ----

    // Maintenance must not block first paint; if it changed anything, refresh
    // the library view once it lands.
    private void StartDeferredRepair()
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(1500).ConfigureAwait(false);
            try
            {
                if (!LibraryMaintenance.Repair(App.Library))
                    return;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (RootFrame.Content is Views.LibraryPage page)
                        page.ReloadExternal();
                });
            }
            catch
            {
            }
        });
    }

    private void StartBackgroundSilentScan()
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(2500).ConfigureAwait(false);
            try
            {
                var batch = await App.Scanner.ScanPlatformsAsync().ConfigureAwait(false);
                var fresh = LibraryHealthService.FindNewPlatformGames(App.Library, batch).ToList();
                if (fresh.Count == 0)
                    return;
                DispatcherQueue.TryEnqueue(() =>
                {
                    _silentNewGames = fresh;
                    ScanBadgeText.Text = fresh.Count > 9 ? "9+" : fresh.Count.ToString();
                    ScanBadgeBorder.Visibility = Visibility.Visible;
                    NewGamesText.Text = $"发现 {fresh.Count} 款新安装的平台游戏";
                    NewGamesBanner.Visibility = Visibility.Visible;
                });
            }
            catch
            {
            }
        });
    }

    private void OnImportSilentFound(object sender, RoutedEventArgs e)
    {
        foreach (var game in _silentNewGames)
            App.Library.AddOrUpgrade(game);
        _silentNewGames.Clear();
        NewGamesBanner.Visibility = Visibility.Collapsed;
        ScanBadgeBorder.Visibility = Visibility.Collapsed;
        if (RootFrame.Content is Views.LibraryPage page)
            page.ReloadExternal();
    }

    private void OnDismissSilentFound(object sender, RoutedEventArgs e)
    {
        NewGamesBanner.Visibility = Visibility.Collapsed;
    }

    // ---- Ambient Music Controls ----

    private void UpdateMusicButton()
    {
        var muted = App.Music.IsMuted;
        MusicIcon.Glyph = muted ? "\uE74F" : "\uE767";
        MusicIcon.Foreground = muted
            ? (Brush)Application.Current.Resources["MuteBrush"]
            : (Brush)Application.Current.Resources["AccentBrush"];
        MusicLabel.Text = muted ? "已静音" : "音乐";
    }

    private void OnToggleMusicMute(object sender, RoutedEventArgs e)
    {
        App.Music.SetMuted(!App.Music.IsMuted);
    }

    private void OnMusicPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        // The icon carries its own state colour; only the muted state needs
        // the hover lift the template applies to inherited foregrounds.
        if (App.Music.IsMuted)
            MusicIcon.Foreground = (Brush)Application.Current.Resources["InkBrush"];
    }

    private void OnMusicPointerExited(object sender, PointerRoutedEventArgs e)
    {
        UpdateMusicButton();
    }

    private void OnMusicRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        var slider = new Slider
        {
            Header = $"氛围音乐音量 ({(int)Math.Round(App.Music.MasterVolume * 100)}%)",
            Minimum = 0,
            Maximum = 100,
            Value = Math.Round(App.Music.MasterVolume * 100),
            Width = 200,
        };
        slider.ValueChanged += (_, args) =>
        {
            slider.Header = $"氛围音乐音量 ({(int)Math.Round(args.NewValue)}%)";
            App.Music.SetVolume(args.NewValue / 100.0);
        };
        var flyout = new Flyout { Content = slider };
        flyout.ShowAt(MusicButton);
        e.Handled = true;
    }

    // ---- Fullscreen Big-Picture Mode (F11 / View) ----

    private void OnToggleFullscreenClick(object sender, RoutedEventArgs e) => ToggleFullscreen();

    public void ToggleFullscreen()
    {
        _isFullscreen = !_isFullscreen;
        if (_isFullscreen)
        {
            AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
            TitleBarRow.Height = new GridLength(0);
            NavRailColumn.Width = new GridLength(0);
            NavRailBorder.Visibility = Visibility.Collapsed;
            if (RootFrame.Content is not Views.LibraryPage)
                RootFrame.Navigate(typeof(Views.LibraryPage));
            (RootFrame.Content as Views.LibraryPage)?.SetBigPictureMode(true);
        }
        else
        {
            AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                var scale = UiScale;
                presenter.PreferredMinimumWidth = (int)(1024 * scale);
                presenter.PreferredMinimumHeight = (int)(680 * scale);
            }

            TitleBarRow.Height = new GridLength(40);
            NavRailColumn.Width = new GridLength(_railWidth);
            NavRailBorder.Visibility = Visibility.Visible;
            (RootFrame.Content as Views.LibraryPage)?.SetBigPictureMode(false);
        }

        UpdateGamepadHud();
    }

    // ---- Gamepad Routing & HUD ----

    private void UpdateGamepadHud()
    {
        var show = (_gamepad?.IsConnected ?? false) || _isFullscreen;
        GamepadHudBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ExitFullscreenHudButton.Visibility = _isFullscreen ? Visibility.Visible : Visibility.Collapsed;
        if (!show)
            return;

        if (LaunchSplashOverlay.Visibility == Visibility.Visible)
        {
            GamepadHudText.Text = "[B] 取消等待";
            return;
        }

        if (PaletteOverlay.Visibility == Visibility.Visible)
        {
            GamepadHudText.Text = "[↑/↓] 选择   [A] 立即启动   [B] 关闭";
            return;
        }

        if (RootFrame.Content is Views.LibraryPage page)
            GamepadHudText.Text = page.CurrentGamepadHint;
        else
            GamepadHudText.Text = "[Menu] 快启   [View] 全屏   [B] 返回游戏库";
    }

    private void OnGamepadAction(GamepadAction action)
    {
        if (LaunchSplashOverlay.Visibility == Visibility.Visible)
        {
            if (action == GamepadAction.Back)
                CancelSplashWait();
            UpdateGamepadHud();
            return;
        }

        if (PaletteOverlay.Visibility == Visibility.Visible)
        {
            switch (action)
            {
                case GamepadAction.Up when PaletteList.Items.Count > 0:
                    PaletteList.SelectedIndex = Math.Max(0, PaletteList.SelectedIndex - 1);
                    PaletteList.ScrollIntoView(PaletteList.SelectedItem);
                    break;
                case GamepadAction.Down when PaletteList.Items.Count > 0:
                    PaletteList.SelectedIndex = Math.Min(PaletteList.Items.Count - 1, Math.Max(0, PaletteList.SelectedIndex + 1));
                    PaletteList.ScrollIntoView(PaletteList.SelectedItem);
                    break;
                case GamepadAction.Confirm when PaletteList.SelectedIndex >= 0 && PaletteList.SelectedIndex < _paletteEntries.Count:
                    var entry = _paletteEntries[PaletteList.SelectedIndex];
                    ClosePalette();
                    entry.Run();
                    break;
                case GamepadAction.Back:
                case GamepadAction.CommandPalette:
                    ClosePalette();
                    break;
            }

            UpdateGamepadHud();
            return;
        }

        if (action == GamepadAction.CommandPalette)
        {
            OpenPalette();
            UpdateGamepadHud();
            return;
        }

        if (action == GamepadAction.ToggleFullscreen)
        {
            ToggleFullscreen();
            return;
        }

        if (RootFrame.Content is Views.LibraryPage libraryPage)
        {
            libraryPage.HandleGamepad(action);
        }
        else if (action == GamepadAction.Back)
        {
            Go(typeof(Views.LibraryPage));
        }

        UpdateGamepadHud();
    }

    // ---- Console-Grade Launch Splash Screen ----

    private void ShowLaunchSplash(Guid gameId)
    {
        var game = App.Library.Get(gameId);
        if (game is null)
            return;

        _splashGameId = gameId;
        var heroPath = game.HeroPath ?? game.CoverPath;
        SplashHeroImage.Source = !string.IsNullOrWhiteSpace(heroPath) && File.Exists(heroPath)
            ? new BitmapImage { DecodePixelWidth = 1600, UriSource = new Uri(Path.GetFullPath(heroPath)) }
            : null;

        if (!string.IsNullOrWhiteSpace(game.LogoPath) && File.Exists(game.LogoPath))
        {
            SplashLogoImage.Source = new BitmapImage { DecodePixelWidth = 640, UriSource = new Uri(Path.GetFullPath(game.LogoPath)) };
            SplashLogoImage.Visibility = Visibility.Visible;
            SplashTitleText.Visibility = Visibility.Collapsed;
        }
        else
        {
            SplashLogoImage.Source = null;
            SplashLogoImage.Visibility = Visibility.Collapsed;
            SplashTitleText.Text = game.Title;
            SplashTitleText.Visibility = Visibility.Visible;
        }

        SplashSubtitleText.Text = $"正在启动「{game.Title}」，检测到游戏窗口后自动开始计时…";
        LaunchSplashOverlay.Visibility = Visibility.Visible;

        _ = Task.Run(async () =>
        {
            var accent = await AccentColorExtractor.ExtractAsync(heroPath);
            DispatcherQueue.TryEnqueue(() => SplashAmbientStop.Color = accent);
        });

        AnimateOpacity(LaunchSplashOverlay, 0, 1, 240);
        UpdateGamepadHud();
        _ = AutoHideSplashAfterAsync(gameId);
    }

    /// <summary>
    /// Fail-safe: if detection stalls (launcher handoff to a process we
    /// cannot attribute), get out of the splash anyway — session tracking
    /// continues in the background and will still end/restore correctly.
    /// </summary>
    private async Task AutoHideSplashAfterAsync(Guid gameId)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(75));
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_splashGameId == gameId)
                    HideLaunchSplash();
            });
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void HideLaunchSplash()
    {
        _splashGameId = null;
        if (LaunchSplashOverlay.Visibility != Visibility.Visible)
            return;
        var anim = new DoubleAnimation
        {
            To = 0,
            Duration = new Duration(TimeSpan.FromMilliseconds(220)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(anim, LaunchSplashOverlay);
        Storyboard.SetTargetProperty(anim, "Opacity");
        var board = new Storyboard();
        board.Children.Add(anim);
        board.Completed += (_, _) =>
        {
            if (_splashGameId is null)
            {
                LaunchSplashOverlay.Visibility = Visibility.Collapsed;
                UpdateGamepadHud();
            }
        };
        board.Begin();
    }

    private void OnCancelSplashWait(object sender, RoutedEventArgs e) => CancelSplashWait();

    private void CancelSplashWait()
    {
        if (_splashGameId is Guid id)
            App.Launcher.StopWaiting(id);
        HideLaunchSplash();
    }

    private static void AnimateOpacity(UIElement target, double from, double to, int ms)
    {
        target.Opacity = from;
        var anim = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = new Duration(TimeSpan.FromMilliseconds(ms)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(anim, target);
        Storyboard.SetTargetProperty(anim, "Opacity");
        var board = new Storyboard();
        board.Children.Add(anim);
        board.Begin();
    }

    // ---- Tray & Launch Activity ----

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
            if (activity.State == LaunchState.Starting)
            {
                App.Music.Suspend();
                if (AppWindow.IsVisible)
                    ShowLaunchSplash(activity.GameId);
                return;
            }

            if (activity.State == LaunchState.Running)
            {
                HideLaunchSplash();
                _gamepad.Enabled = false;
                App.Music.Suspend();
                if (AppWindow.Presenter is OverlappedPresenter runPresenter
                    && AppWindow.IsVisible
                    && runPresenter.State != OverlappedPresenterState.Minimized)
                {
                    runPresenter.Minimize();
                    _putAwayFor = activity.GameId;
                }

                return;
            }

            if (activity.State != LaunchState.Idle)
                return;

            HideLaunchSplash();
            var wasPutAway = _putAwayFor == activity.GameId;
            if (wasPutAway)
                _putAwayFor = null;

            if (wasPutAway && AppWindow.Presenter is OverlappedPresenter idlePresenter
                && AppWindow.IsVisible && idlePresenter.State == OverlappedPresenterState.Minimized)
            {
                Summon();
                ShowGame(activity.GameId);
            }
            else if (AppWindow.IsVisible)
            {
                _gamepad.Enabled = true;
                App.Music.Resume();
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
        if (game.AutoBackupSaves && App.Saves.ResolveBackupLocations(game).Count > 0)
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
        UpdateGamepadHud();
    }

    private void ClosePalette()
    {
        PaletteOverlay.Visibility = Visibility.Collapsed;
        UpdateGamepadHud();
    }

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
            ("fullscreen dapin 全屏 大屏 f11 电视", new PaletteEntry(_isFullscreen ? "退出全屏大屏模式 (F11)" : "进入全屏大屏沉浸模式 (F11)", "主机级无边框全屏，适配手柄与沙发体验", "\uE740", null, ToggleFullscreen)),
            ("storage kongjian tijian 空间 硬盘 磁盘 体检 重复", new PaletteEntry("打开磁盘空间雷达与体检", "查看各盘符占用、大体积吃灰与重复游戏合并", "\uEDA2", null, () => Go(typeof(Views.StoragePage)))),
            ("stats zuji 足迹 统计 热力图", new PaletteEntry("打开游玩足迹与统计", "查看近半年热力图、时长排行与时间轴", "\uE9D2", null, () => Go(typeof(Views.StatsPage)))),
            ("music bgm mute 音乐 静音 氛围", new PaletteEntry(App.Music.IsMuted ? "取消氛围音乐静音" : "静音展厅氛围音乐", "快速开关展厅背景音乐预览", "\uE767", null, () => App.Music.SetMuted(!App.Music.IsMuted))),
            ("skin pifu waiguan theme 设置 外观 皮肤 换肤 主题 颜色 壁纸", new PaletteEntry("打开外观与皮肤设置", "切换皮肤、强调色、壁纸与光晕", "\uE771", null, () => Go(typeof(Views.SettingsPage)))),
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
            foreach (var g in games.OrderByDescending(g => g.LastPlayedAt ?? DateTimeOffset.MinValue).ThenByDescending(g => g.IsFavorite).Take(6))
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
                ? (Brush)Application.Current.Resources["AccentBrush"]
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
        // This handler is registered with handledEventsToo, so it also runs
        // for keys a focused editor/dialog already consumed (rename Enter,
        // note Enter, palette Enter...). Those handlers close their editor
        // first, which moves focus off the TextBox — so the page-level
        // "ignore Enter while typing" guard below no longer sees a TextBox
        // and would launch the game. If the event is already handled, the
        // key has been claimed downstream: stay out of the way.
        if (e.Handled)
            return;
        var ctrl = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;

        if (e.Key == VirtualKey.F11)
        {
            ToggleFullscreen();
            e.Handled = true;
            return;
        }

        if (LaunchSplashOverlay.Visibility == Visibility.Visible)
        {
            if (e.Key == VirtualKey.Escape)
            {
                CancelSplashWait();
                e.Handled = true;
            }

            return;
        }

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

    // ---- Theme / Skin ----

    private void ApplyTheme()
    {
        var theme = ThemeService.Current;
        if (theme is null)
            return;
        RootHost.RequestedTheme = theme.IsLight ? ElementTheme.Light : ElementTheme.Dark;
        StyleCaption();
        Highlight(_currentPageType);
        ApplyRailMode(theme);
        ApplyPattern(theme);
        ApplyWallpaper(theme);
        ApplySplashTheme(theme);
    }

    /// <summary>Flush: full-height rail. Floating: translucent glass card inset
    /// from the window edges (the pattern/wallpaper shows through around it).</summary>
    private void ApplyRailMode(ThemeService theme)
    {
        var floating = theme.ActiveSkin.Rail == "floating";
        _railWidth = floating ? 104 : 96;
        if (!_isFullscreen)
            NavRailColumn.Width = new GridLength(_railWidth);

        NavRailBorder.Margin = floating ? new Thickness(10, 10, 2, 12) : new Thickness(0);
        NavRailBorder.CornerRadius = floating ? new CornerRadius(18) : new CornerRadius(0);
        NavRailBorder.BorderThickness = floating ? new Thickness(1) : new Thickness(0, 0, 1, 0);
        NavRailBorder.BorderBrush = ThemeService.BrushOf("BorderSubtleBrush");
        NavRailBorder.Background = floating
            ? ThemeService.BrushOf("PanelAlphaBrush")
            : ThemeService.BrushOf("NavRailBrush");
    }

    private void ApplyPattern(ThemeService theme)
    {
        var show = theme.ActiveSkin.Motif != "none" && theme.Settings.PatternIntensity > 0;
        PatternLayer.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        PatternLayer.Opacity = theme.Settings.PatternIntensity;
    }

    private void ApplyWallpaper(ThemeService theme)
    {
        var path = theme.Settings.WallpaperPath;
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
        {
            WallpaperImage.Source = new BitmapImage
            {
                DecodePixelWidth = 1920,
                UriSource = new Uri(Path.GetFullPath(path)),
            };
            WallpaperImage.Visibility = Visibility.Visible;
            WallpaperDimLayer.Opacity = theme.Settings.WallpaperDim;
            WallpaperDimLayer.Visibility = Visibility.Visible;
        }
        else
        {
            WallpaperImage.Source = null;
            WallpaperImage.Visibility = Visibility.Collapsed;
            WallpaperDimLayer.Visibility = Visibility.Collapsed;
        }
    }

    private void ApplySplashTheme(ThemeService theme)
    {
        var deep = theme.GetColor("BgDeep");
        SplashAmbientStop.Color = theme.EffectiveAccent;
        SplashGlowFadeStop.Color = ColorUtil.WithAlpha(deep, 0);
        SplashVignetteTopStop.Color = ColorUtil.WithAlpha(deep, 0x33);
        SplashVignetteBottomStop.Color = ColorUtil.WithAlpha(deep, 0xF0);
        SplashGlowEllipse.Opacity = 0.45 * theme.Settings.GlowIntensity;
    }

    private void ShowSettings(object sender, RoutedEventArgs e) => Go(typeof(Views.SettingsPage));

    private void ShowLibrary(object sender, RoutedEventArgs e) => Go(typeof(Views.LibraryPage));

    private void ShowStats(object sender, RoutedEventArgs e) => Go(typeof(Views.StatsPage));

    private void ShowStorage(object sender, RoutedEventArgs e) => Go(typeof(Views.StoragePage));

    private void ShowScan(object sender, RoutedEventArgs e)
    {
        ScanBadgeBorder.Visibility = Visibility.Collapsed;
        Go(typeof(Views.ScanPage));
    }

    private void Go(Type page)
    {
        if (RootFrame.CurrentSourcePageType != page)
            RootFrame.Navigate(page);
    }

    private void Highlight(Type page)
    {
        // Selection = elevated surface + accent icon/label, no border at all:
        // a 1px rounded gold outline rendered with visible corner breaks and
        // shifted the row by its thickness. Gold foreground on the icon and
        // label carries the same signal without any stroke to break.
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        var elevated = (Brush)Application.Current.Resources["PanelElevatedBrush"];
        var mute = (Brush)Application.Current.Resources["MuteBrush"];
        var transparent = new SolidColorBrush(Colors.Transparent);

        void Paint(Button button, bool active)
        {
            button.Background = active ? elevated : transparent;
            button.BorderBrush = transparent;
            button.BorderThickness = new Thickness(0);
            // Children inherit Foreground: accent when active, muted otherwise.
            // The NavButton template's PointerOver state lifts it to Ink.
            button.Foreground = active ? accent : mute;
        }

        Paint(LibraryButton, page == typeof(Views.LibraryPage));
        Paint(StatsButton, page == typeof(Views.StatsPage));
        Paint(StorageButton, page == typeof(Views.StoragePage));
        Paint(ScanButton, page == typeof(Views.ScanPage));
        Paint(SettingsButton, page == typeof(Views.SettingsPage));

        // Bottom utility buttons share the same muted baseline so their
        // hover (template Foreground lift) matches the top nav exactly.
        MusicButton.Foreground = mute;
        FullscreenButton.Foreground = mute;
        PaletteButton.Foreground = mute;
        RandomButton.Foreground = mute;
    }

    private void ApplyIcon()
    {
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Youxia.ico");
        if (File.Exists(icon))
            AppWindow.SetIcon(icon);
        var png = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.png");
        if (File.Exists(png))
            TitleIcon.Source = new BitmapImage(new Uri(png));
    }

    private void StyleCaption()
    {
        var title = AppWindow.TitleBar;
        var theme = ThemeService.Current;
        var ink = theme?.GetColor("Ink") ?? Color.FromArgb(255, 246, 241, 231);
        title.ButtonBackgroundColor = Colors.Transparent;
        title.ButtonInactiveBackgroundColor = Colors.Transparent;
        title.ButtonForegroundColor = ink;
        title.ButtonInactiveForegroundColor = theme?.GetColor("Mute") ?? Color.FromArgb(255, 167, 160, 148);
        title.ButtonHoverBackgroundColor = ColorUtil.WithAlpha(ink, 40);
        title.ButtonPressedBackgroundColor = ColorUtil.WithAlpha(ink, 64);
    }

    // One-time window sizing, kept out of StyleCaption: theme changes (including
    // follow-the-game accent updates on every selection change) must not resize.
    // AppWindow sizes are physical pixels, so scale the intended logical
    // 1360x860 / 1024x680 by the monitor DPI or the window comes up small on
    // scaled displays (and the nav rail content overlaps).
    private double UiScale
    {
        get
        {
            try
            {
                var dpi = GetDpiForWindow(WindowNative.GetWindowHandle(this));
                return dpi > 0 ? dpi / 96.0 : 1.0;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return 1.0;
            }
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    private void SizeWindow()
    {
        var scale = UiScale;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)(1024 * scale);
            presenter.PreferredMinimumHeight = (int)(680 * scale);
        }

        AppWindow.Resize(new SizeInt32((int)(1360 * scale), (int)(860 * scale)));
    }
}
