using System.Diagnostics;
using GameLauncher.Core.Data;
using GameLauncher.Core.Models;
using GameLauncher.Core.Scanning;

namespace GameLauncher.Core.Launching;

public sealed record LaunchActivity(Guid GameId, bool Running);

public sealed class LaunchService
{
    private static readonly HashSet<string> IgnoredProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "steam.exe",
        "steamwebhelper.exe",
        "steamservice.exe",
        "epicgameslauncher.exe",
        "epicwebhelper.exe",
        "galaxyclient.exe",
        "galaxyclient helper.exe",
        "gamelauncher.exe",
    };

    private readonly LibraryRepository _library;
    private readonly object _runGate = new();
    private readonly HashSet<Guid> _running = [];

    public LaunchService(LibraryRepository library) => _library = library;

    public event EventHandler<LaunchActivity>? ActivityChanged;

    public bool IsRunning(Guid gameId)
    {
        lock (_runGate)
            return _running.Contains(gameId);
    }

    public void Launch(GameRecord game, LaunchProfileRecord profile)
    {
        _library.MarkLaunched(game.Id);
        if (IsRunning(game.Id))
            return;

        if (profile.Kind == LaunchKind.Platform)
            LaunchPlatform(game, profile);
        else
            LaunchExecutable(game, profile);
    }

    private void LaunchPlatform(GameRecord game, LaunchProfileRecord profile)
    {
        switch (game.Platform)
        {
            case GamePlatform.Steam:
                var steam = SteamCatalog.SteamExe()
                    ?? throw new InvalidOperationException("没有找到 steam.exe。可以改成直接运行，或先确认 Steam 已安装。");
                if (string.IsNullOrWhiteSpace(game.PlatformAppId))
                    throw new InvalidOperationException("这条游戏没有 Steam AppId，不能通过 Steam 启动。");
                var beforeSteam = SnapshotProcessIds();
                Start(steam, PlatformLaunch.SteamArguments(game.PlatformAppId, profile.Arguments), Path.GetDirectoryName(steam))?.Dispose();
                BeginSession(game, beforeSteam, watchInstallFolder: true);
                return;
            case GamePlatform.Epic:
                var epic = PlatformLaunch.EpicUri(game.PlatformAppId)
                    ?? throw new InvalidOperationException("缺少 Epic 应用标识。可以改成直接运行。");
                var beforeEpic = SnapshotProcessIds();
                StartShell(epic);
                BeginSession(game, beforeEpic, watchInstallFolder: true);
                return;
            case GamePlatform.Gog:
                if (string.IsNullOrWhiteSpace(game.PlatformAppId))
                    throw new InvalidOperationException("缺少 GOG 游戏 Id。可以改成直接运行。");
                var beforeGog = SnapshotProcessIds();
                StartShell(PlatformLaunch.GogUri(game.PlatformAppId));
                BeginSession(game, beforeGog, watchInstallFolder: true);
                return;
            default:
                LaunchExecutable(game, profile);
                return;
        }
    }

    private void LaunchExecutable(GameRecord game, LaunchProfileRecord profile)
    {
        var exe = profile.ExecutablePath ?? game.ExecutablePath;
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
            throw new InvalidOperationException("没有可执行文件。在启动方案里指定 exe 后再试。");

        var work = FirstExistingDirectory(profile.WorkingDirectory, game.WorkingDirectory, Path.GetDirectoryName(exe))
            ?? Path.GetDirectoryName(exe)
            ?? game.InstallPath;
        var before = SnapshotProcessIds();
        var process = Start(exe, profile.Arguments ?? "", work);
        BeginSession(game, before, watchInstallFolder: process is null, started: process);
    }

    private void BeginSession(GameRecord game, HashSet<int> before, bool watchInstallFolder, Process? started = null)
    {
        SetRunning(game.Id, true);
        _ = TrackAsync(game, started, watchInstallFolder, before);
    }

    private Process? Start(string fileName, string arguments, string? workingDirectory)
    {
        var start = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory) ? "" : workingDirectory,
            UseShellExecute = false,
        };
        try
        {
            return Process.Start(start) ?? throw new InvalidOperationException("系统没有启动这个程序。");
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                WorkingDirectory = start.WorkingDirectory,
                UseShellExecute = true,
            });
            return null;
        }
    }

    private static void StartShell(string uri)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = uri,
            UseShellExecute = true,
        });
    }

    private async Task TrackAsync(GameRecord game, Process? started, bool watchInstallFolder, HashSet<int> before)
    {
        var clock = Stopwatch.StartNew();
        Process? target = null;
        try
        {
            if (!watchInstallFolder && started is not null)
            {
                target = started;
                var exitedQuickly = await ExitedWithinAsync(target, TimeSpan.FromSeconds(8)).ConfigureAwait(false);
                if (exitedQuickly)
                {
                    target.Dispose();
                    target = await WaitForGameProcessAsync(game, before, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
                }
            }
            else
            {
                started?.Dispose();
                target = await WaitForGameProcessAsync(game, before, TimeSpan.FromSeconds(25)).ConfigureAwait(false);
            }

            if (target is null)
                return;

            if (!target.HasExited)
                await target.WaitForExitAsync().ConfigureAwait(false);

            var seconds = (long)clock.Elapsed.TotalSeconds;
            if (seconds is >= 15 and < 24 * 3600)
                _library.AddPlayTime(game.Id, seconds);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
        }
        finally
        {
            target?.Dispose();
            SetRunning(game.Id, false);
        }
    }

    private static async Task<bool> ExitedWithinAsync(Process process, TimeSpan window)
    {
        var wait = process.WaitForExitAsync();
        var finished = await Task.WhenAny(wait, Task.Delay(window)).ConfigureAwait(false);
        return finished == wait && process.HasExited;
    }

    private static async Task<Process?> WaitForGameProcessAsync(GameRecord game, HashSet<int> before, TimeSpan window)
    {
        var deadline = DateTime.UtcNow + window;
        while (DateTime.UtcNow < deadline)
        {
            var found = FindGameProcess(game, before);
            if (found is not null)
                return found;
            await Task.Delay(800).ConfigureAwait(false);
        }

        return null;
    }

    private static Process? FindGameProcess(GameRecord game, HashSet<int> before)
    {
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (before.Contains(process.Id) || process.HasExited)
                {
                    process.Dispose();
                    continue;
                }

                string? path = null;
                try
                {
                    path = process.MainModule?.FileName;
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
                {
                }

                if (path is null || IgnoredProcesses.Contains(Path.GetFileName(path)))
                {
                    process.Dispose();
                    continue;
                }

                var matchesExe = !string.IsNullOrWhiteSpace(game.ExecutablePath)
                    && string.Equals(path, game.ExecutablePath, StringComparison.OrdinalIgnoreCase);
                var matchesFolder = !string.IsNullOrWhiteSpace(game.InstallPath) && IsUnder(path, game.InstallPath);
                if (matchesExe || matchesFolder)
                    return process;

                process.Dispose();
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                process.Dispose();
            }
        }

        return null;
    }

    private static HashSet<int> SnapshotProcessIds()
    {
        var ids = new HashSet<int>();
        foreach (var process in Process.GetProcesses())
        {
            ids.Add(process.Id);
            process.Dispose();
        }

        return ids;
    }

    private static bool IsUnder(string file, string root)
    {
        try
        {
            var full = Path.GetFullPath(file);
            var basePath = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return full.Equals(basePath, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(basePath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(basePath + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private void SetRunning(Guid id, bool running)
    {
        bool changed;
        lock (_runGate)
            changed = running ? _running.Add(id) : _running.Remove(id);
        if (changed)
            ActivityChanged?.Invoke(this, new LaunchActivity(id, running));
    }

    private static string? FirstExistingDirectory(params string?[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate) && Directory.Exists(candidate))
                return candidate;
        }

        return null;
    }
}
