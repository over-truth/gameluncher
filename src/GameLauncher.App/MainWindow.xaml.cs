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

namespace GameLauncher;

public sealed partial class MainWindow : Window
{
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
