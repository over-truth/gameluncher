using System.Diagnostics;
using GameLauncher.Core.Data;
using GameLauncher.Core.Models;
using GameLauncher.Core.Scanning;

namespace GameLauncher.Core.Launching;

public sealed class LaunchService
{
    private readonly LibraryRepository _library;

    public LaunchService(LibraryRepository library) => _library = library;

    public void Launch(GameRecord game, LaunchProfileRecord profile)
    {
        _library.MarkLaunched(game.Id);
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
                Start(steam, PlatformLaunch.SteamArguments(game.PlatformAppId, profile.Arguments), Path.GetDirectoryName(steam), track: false, game.Id);
                return;
            case GamePlatform.Epic:
                var epic = PlatformLaunch.EpicUri(game.PlatformAppId)
                    ?? throw new InvalidOperationException("缺少 Epic 应用标识。可以改成直接运行。");
                StartShell(epic);
                return;
            case GamePlatform.Gog:
                if (string.IsNullOrWhiteSpace(game.PlatformAppId))
                    throw new InvalidOperationException("缺少 GOG 游戏 Id。可以改成直接运行。");
                StartShell(PlatformLaunch.GogUri(game.PlatformAppId));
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
        Start(exe, profile.Arguments ?? "", work, track: true, game.Id);
    }

    private void Start(string fileName, string arguments, string? workingDirectory, bool track, Guid gameId)
    {
        try
        {
            var process = Process.Start(new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory) ? "" : workingDirectory,
                UseShellExecute = false,
            }) ?? throw new InvalidOperationException("系统没有启动这个程序。");

            if (track)
            {
                var clock = Stopwatch.StartNew();
                _ = TrackAsync(process, gameId, clock);
            }
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory) ? "" : workingDirectory,
                UseShellExecute = true,
            });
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

    private async Task TrackAsync(Process process, Guid gameId, Stopwatch clock)
    {
        try
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
            var seconds = (long)clock.Elapsed.TotalSeconds;
            if (seconds is >= 15 and < 24 * 3600)
                _library.AddPlayTime(gameId, seconds);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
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
