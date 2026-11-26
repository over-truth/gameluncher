using GameLauncher.Core.Launching;
using GameLauncher.Core.Models;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using WinRT.Interop;

namespace GameLauncher;

public sealed partial class MainWindow : Window
{
    private readonly TrayIcon _tray;
    private bool _quitting;
    private bool _trayHinted;
    private Guid? _putAwayFor;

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
        _tray.Notify("游戏启动器还在托盘里", "单击托盘图标打开；右键可以直接启动最近玩过的游戏，或彻底退出。");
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

            if (activity.State != LaunchState.Idle || _putAwayFor != activity.GameId)
                return;
            _putAwayFor = null;
            if (AppWindow.IsVisible && presenter.State == OverlappedPresenterState.Minimized)
            {
                Summon();
                ShowGame(activity.GameId);
            }
        });
    }

    private void OnRootKey(object sender, KeyRoutedEventArgs e)
    {
        if (RootFrame.Content is not Views.LibraryPage page)
            return;
        var ctrl = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
        if (page.HandleKey(e.Key, ctrl))
            e.Handled = true;
    }

    private void ShowLibrary(object sender, RoutedEventArgs e) => Go(typeof(Views.LibraryPage));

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
        LibraryButton.Background = page == typeof(Views.LibraryPage) ? gold : quiet;
        LibraryButton.Foreground = page == typeof(Views.LibraryPage)
            ? new SolidColorBrush(Color.FromArgb(255, 26, 18, 6))
            : (Brush)Application.Current.Resources["InkBrush"];
        ScanButton.Background = page == typeof(Views.ScanPage) ? gold : quiet;
        ScanButton.Foreground = page == typeof(Views.ScanPage)
            ? new SolidColorBrush(Color.FromArgb(255, 26, 18, 6))
            : (Brush)Application.Current.Resources["InkBrush"];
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
