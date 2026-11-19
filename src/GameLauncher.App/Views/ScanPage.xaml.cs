using System.Collections.ObjectModel;
using GameLauncher.Core.Models;
using GameLauncher.Core.Scanning;
using GameLauncher.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace GameLauncher.Views;

public sealed partial class ScanPage : Page
{
    private readonly ObservableCollection<string> _roots = [];
    private readonly ObservableCollection<DetectedItem> _results = [];
    private CancellationTokenSource? _scan;
    private bool _busy;

    public ScanPage()
    {
        InitializeComponent();
        Roots.ItemsSource = _roots;
        Results.ItemsSource = _results;
        foreach (var root in App.Library.ListRoots())
            _roots.Add(root);
        Unloaded += (_, _) => _scan?.Cancel();
    }

    private async void OnScanPlatforms(object sender, RoutedEventArgs e)
    {
        await RunScan(async token =>
        {
            StatusText.Text = "正在读取各平台的安装清单…";
            return await App.Scanner.ScanPlatformsAsync(token);
        });
    }

    private async void OnScanFolders(object sender, RoutedEventArgs e)
    {
        if (_roots.Count == 0)
        {
            await Alert("先添加一个文件夹或磁盘。");
            return;
        }

        var roots = _roots.ToList();
        await RunScan(async token =>
        {
            var progress = new Progress<ScanProgress>(update =>
            {
                StatusText.Text = $"已查看 {update.Visited} 个目录，找到 {update.Found} 个。  {update.CurrentPath}";
            });
            return await App.Scanner.ScanFoldersAsync(roots, progress, token);
        });
    }

    private async Task RunScan(Func<CancellationToken, Task<ScanBatch>> scan)
    {
        if (_busy)
            return;
        _busy = true;
        Progress.Visibility = Visibility.Visible;
        _scan?.Cancel();
        _scan = new CancellationTokenSource();
        try
        {
            var batch = await scan(_scan.Token);
            ShowResults(batch);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "扫描已取消。";
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
        finally
        {
            _busy = false;
            Progress.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowResults(ScanBatch batch)
    {
        _results.Clear();
        foreach (var game in batch.Games)
            _results.Add(new DetectedItem(game));
        var errors = batch.Errors.Count == 0 ? "" : $"  {batch.Errors.Count} 条读取失败。";
        StatusText.Text = $"找到 {batch.Games.Count} 个。清单匹配的已勾上，只靠 exe 猜出来的请再看一眼。{errors}";
    }

    private async void OnImport(object sender, RoutedEventArgs e)
    {
        var chosen = _results.Where(item => item.IsChecked).ToList();
        if (chosen.Count == 0)
        {
            await Alert("还没有勾选游戏。");
            return;
        }

        var added = 0;
        var updated = 0;
        foreach (var item in chosen)
        {
            var result = App.Library.AddOrUpgrade(item.Game, item.SelectedGenre.Genre);
            if (result == LibraryAddResult.Added)
                added++;
            else
                updated++;
        }

        StatusText.Text = $"新加入 {added} 个，合并已有记录 {updated} 个。";
    }

    private async void OnAddFolder(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.Window));
        picker.FileTypeFilter.Add("*");
        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null)
            Remember(folder.Path);
    }

    private async void OnAddDrive(object sender, RoutedEventArgs e)
    {
        var drives = DriveInfo.GetDrives().Where(drive => drive.IsReady && drive.DriveType == DriveType.Fixed).ToList();
        var panel = new StackPanel { Spacing = 8 };
        var boxes = new List<(CheckBox Box, string Path)>();
        foreach (var drive in drives)
        {
            var label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? drive.Name : $"{drive.Name}   {drive.VolumeLabel}";
            var box = new CheckBox { Content = label };
            boxes.Add((box, drive.RootDirectory.FullName));
            panel.Children.Add(box);
        }

        var dialog = new ContentDialog
        {
            Title = "添加磁盘",
            Content = new ScrollViewer { Content = panel, MaxHeight = 360 },
            PrimaryButtonText = "添加",
            CloseButtonText = "取消",
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;
        foreach (var (box, path) in boxes)
        {
            if (box.IsChecked == true)
                Remember(path);
        }
    }

    private void OnRemoveRoot(object sender, RoutedEventArgs e)
    {
        if (Roots.SelectedItem is not string path)
            return;
        App.Library.RemoveRoot(path);
        _roots.Remove(path);
    }

    private void Remember(string path)
    {
        App.Library.AddRoot(path);
        var normalized = PathNormalizer.Normalize(path);
        if (_roots.Any(item => string.Equals(item, normalized, StringComparison.OrdinalIgnoreCase)))
            return;
        _roots.Add(normalized);
    }

    private void OnCheckHigh(object sender, RoutedEventArgs e)
    {
        foreach (var item in _results)
            item.IsChecked = item.Game.Confidence == DetectionConfidence.High;
    }

    private void OnCheckNone(object sender, RoutedEventArgs e)
    {
        foreach (var item in _results)
            item.IsChecked = false;
    }

    private async void OnManualAdd(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.Window));
        picker.FileTypeFilter.Add(".exe");
        var file = await picker.PickSingleFileAsync();
        if (file is null)
            return;

        var input = new TextBox
        {
            Header = "游戏名称",
            Text = Path.GetFileNameWithoutExtension(file.Path),
        };
        var dialog = new ContentDialog
        {
            Title = "添加游戏",
            Content = input,
            PrimaryButtonText = "加入游戏库",
            CloseButtonText = "取消",
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;

        var directory = Path.GetDirectoryName(file.Path) ?? file.Path;
        var leaf = Path.GetFileName(directory);
        if (leaf.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
            leaf.Equals("binaries", StringComparison.OrdinalIgnoreCase) ||
            leaf.Equals("win64", StringComparison.OrdinalIgnoreCase) ||
            leaf.Equals("x64", StringComparison.OrdinalIgnoreCase))
        {
            directory = Path.GetDirectoryName(directory) ?? directory;
        }

        var title = string.IsNullOrWhiteSpace(input.Text) ? Path.GetFileNameWithoutExtension(file.Path) : input.Text.Trim();
        App.Library.AddOrUpgrade(new DetectedGame
        {
            Title = title,
            Platform = GamePlatform.Standalone,
            InstallPath = directory,
            ExecutablePath = file.Path,
            WorkingDirectory = Path.GetDirectoryName(file.Path),
            Confidence = DetectionConfidence.High,
        });
        StatusText.Text = $"已加入「{title}」。";
    }

    private async Task Alert(string message)
    {
        var dialog = new ContentDialog
        {
            Title = "扫描",
            Content = message,
            CloseButtonText = "好",
            XamlRoot = XamlRoot,
        };
        await dialog.ShowAsync();
    }
}
