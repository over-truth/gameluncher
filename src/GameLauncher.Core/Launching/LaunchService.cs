using System.Diagnostics;
using GameLauncher.Core.Data;
using GameLauncher.Core.Models;
using GameLauncher.Core.Scanning;

namespace GameLauncher.Core.Launching;

public enum LaunchState
{
    Idle,
    Starting,
    Running,
}

public enum SessionResult
{
    Recorded,
    TooShort,
    TooLong,
    NotDetected,
    Cancelled,
}

public sealed record LaunchActivity(Guid GameId, LaunchState State, SessionResult? Result = null, long Seconds = 0);

public sealed class LaunchService
{
    private static readonly TimeSpan PlatformWait = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan ChildWait = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan HandoffWait = TimeSpan.FromSeconds(6);
    private const long MinimumSeconds = 15;
    private const long MaximumSeconds = 24 * 3600;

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
    private readonly Dictionary<Guid, LaunchState> _states = [];
    private readonly Dictionary<Guid, CancellationTokenSource> _waits = [];
    private readonly Dictionary<Guid, LaunchActivity> _ended = [];

    public LaunchService(LibraryRepository library) => _library = library;

    public event EventHandler<LaunchActivity>? ActivityChanged;

    public LaunchState StateOf(Guid gameId)
    {
        lock (_runGate)
            return _states.TryGetValue(gameId, out var state) ? state : LaunchState.Idle;
    }

    public bool IsRunning(Guid gameId) => StateOf(gameId) != LaunchState.Idle;

    public LaunchActivity? LastEnded(Guid gameId)
    {
        lock (_runGate)
            return _ended.TryGetValue(gameId, out var ended) ? ended : null;
    }

    public void StopWaiting(Guid gameId)
    {
        lock (_runGate)
        {
            if (_waits.TryGetValue(gameId, out var wait))
                wait.Cancel();
        }
    }

    public void Launch(GameRecord game, LaunchProfileRecord profile)
    {
        if (IsRunning(game.Id))
            return;
        _library.MarkLaunched(game.Id);

        if (!string.IsNullOrWhiteSpace(profile.PreLaunchCommand))
            RunHookCommand(profile.PreLaunchCommand, game.WorkingDirectory ?? game.InstallPath);

        if (profile.Kind == LaunchKind.Platform)
            LaunchPlatform(game, profile);
        else
            LaunchExecutable(game, profile);
    }

    internal static void RunHookCommand(string commandLine, string? workingDirectory)
    {
        try
        {
            var trimmed = commandLine.Trim();
            if (trimmed.Length == 0)
                return;

            var work = string.IsNullOrWhiteSpace(workingDirectory) || !Directory.Exists(workingDirectory)
                ? ""
                : workingDirectory;

            if (File.Exists(trimmed))
            {
                StartShell(trimmed, "", work);
                return;
            }

            if (trimmed.StartsWith('"'))
            {
                var close = trimmed.IndexOf('"', 1);
                if (close > 1)
                {
                    var fileName = trimmed[1..close].Trim();
                    var rest = trimmed[(close + 1)..].Trim();
                    StartShell(fileName, rest, work);
                    return;
                }
            }
            else
            {
                var firstSpace = trimmed.IndexOf(' ');
                if (firstSpace > 0)
                {
                    var first = trimmed[..firstSpace].Trim();
                    var rest = trimmed[(firstSpace + 1)..].Trim();
                    if (LooksLikeExecutable(first))
                    {
                        StartShell(first, rest, work);
                        return;
                    }
                }
                else if (LooksLikeExecutable(trimmed))
                {
                    StartShell(trimmed, "", work);
                    return;
                }
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = "/c " + commandLine,
                WorkingDirectory = work,
                UseShellExecute = false,
                CreateNoWindow = true,
            })?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException or NotSupportedException or UnauthorizedAccessException)
        {
        }
    }

    private static bool LooksLikeExecutable(string token)
    {
        if (File.Exists(token))
            return true;
        return token.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            || token.EndsWith(".bat", StringComparison.OrdinalIgnoreCase)
            || token.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
            || token.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase);
    }

    private static void StartShell(string fileName, string arguments, string workingDirectory)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            UseShellExecute = true,
        })?.Dispose();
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
                BeginSession(game, beforeSteam, PlatformWait, postExitCommand: profile.PostExitCommand);
                return;
            case GamePlatform.Epic:
                var epic = PlatformLaunch.EpicUri(game.PlatformAppId)
                    ?? throw new InvalidOperationException("缺少 Epic 应用标识。可以改成直接运行。");
                var beforeEpic = SnapshotProcessIds();
                StartShell(epic);
                BeginSession(game, beforeEpic, PlatformWait, postExitCommand: profile.PostExitCommand);
                return;
            case GamePlatform.Gog:
                if (string.IsNullOrWhiteSpace(game.PlatformAppId))
                    throw new InvalidOperationException("缺少 GOG 游戏 Id。可以改成直接运行。");
                var beforeGog = SnapshotProcessIds();
                StartShell(PlatformLaunch.GogUri(game.PlatformAppId));
                BeginSession(game, beforeGog, PlatformWait, postExitCommand: profile.PostExitCommand);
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
        BeginSession(game, before, ChildWait, process, profile.PostExitCommand);
    }

    private void BeginSession(GameRecord game, HashSet<int> before, TimeSpan wait, Process? started = null, string? postExitCommand = null)
    {
        var cancel = new CancellationTokenSource();
        lock (_runGate)
        {
            _waits[game.Id] = cancel;
            _ended.Remove(game.Id);
        }

        SetState(game.Id, LaunchState.Starting);
        _ = TrackAsync(game, started, before, wait, cancel, postExitCommand);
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

    private async Task TrackAsync(GameRecord game, Process? started, HashSet<int> before, TimeSpan wait, CancellationTokenSource cancel, string? postExitCommand = null)
    {
        var result = SessionResult.NotDetected;
        long seconds = 0;
        Process? target = null;
        try
        {
            if (started is not null && !await ExitedWithinAsync(started, TimeSpan.FromSeconds(8), cancel.Token).ConfigureAwait(false))
            {
                target = started;
            }
            else
            {
                started?.Dispose();
                target = await WaitForGameProcessAsync(game, before, wait, cancel.Token).ConfigureAwait(false);
            }

            if (target is null)
                return;

            lock (_runGate)
                _waits.Remove(game.Id);
            var startedAt = DateTimeOffset.Now;
            var clock = Stopwatch.StartNew();
            var played = TimeSpan.Zero;
            SetState(game.Id, LaunchState.Running);

            // Launchers often exit right after handing off to the real game exe.
            while (target is not null)
            {
                if (!target.HasExited)
                    await target.WaitForExitAsync().ConfigureAwait(false);
                played = clock.Elapsed;
                target.Dispose();
                target = await WaitForGameProcessAsync(game, before, HandoffWait, CancellationToken.None).ConfigureAwait(false);
            }

            seconds = (long)played.TotalSeconds;
            if (seconds < MinimumSeconds)
            {
                result = SessionResult.TooShort;
            }
            else if (seconds >= MaximumSeconds)
            {
                result = SessionResult.TooLong;
            }
            else
            {
                _library.RecordSession(game.Id, startedAt, seconds);
                result = SessionResult.Recorded;
            }
        }
        catch (OperationCanceledException)
        {
            result = SessionResult.Cancelled;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
        }
        finally
        {
            target?.Dispose();
            started?.Dispose();
            lock (_runGate)
                _waits.Remove(game.Id);
            cancel.Dispose();
            if (result is SessionResult.Recorded or SessionResult.TooShort or SessionResult.TooLong
                && !string.IsNullOrWhiteSpace(postExitCommand))
                RunHookCommand(postExitCommand, game.WorkingDirectory ?? game.InstallPath);
            Finish(game.Id, result, seconds);
        }
    }

    private static async Task<bool> ExitedWithinAsync(Process process, TimeSpan window, CancellationToken cancellationToken)
    {
        var wait = process.WaitForExitAsync(CancellationToken.None);
        var finished = await Task.WhenAny(wait, Task.Delay(window, cancellationToken)).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return finished == wait && process.HasExited;
    }

    private static async Task<Process?> WaitForGameProcessAsync(GameRecord game, HashSet<int> before, TimeSpan window, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + window;
        while (DateTime.UtcNow < deadline)
        {
            var found = FindGameProcess(game, before);
            if (found is not null)
                return found;
            await Task.Delay(800, cancellationToken).ConfigureAwait(false);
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

    private void SetState(Guid id, LaunchState state)
    {
        lock (_runGate)
        {
            if (_states.TryGetValue(id, out var current) && current == state)
                return;
            _states[id] = state;
        }

        ActivityChanged?.Invoke(this, new LaunchActivity(id, state));
    }

    private void Finish(Guid id, SessionResult result, long seconds)
    {
        var activity = new LaunchActivity(id, LaunchState.Idle, result, seconds);
        lock (_runGate)
        {
            _states.Remove(id);
            _ended[id] = activity;
        }

        ActivityChanged?.Invoke(this, activity);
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
