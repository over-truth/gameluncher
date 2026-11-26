using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using GameLauncher.Core.Models;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace GameLauncher;

/// <summary>
/// Plays a per-game ambient music track with a dwell delay and gentle fades.
/// Every MediaPlayer interaction is guarded: a missing codec or a corrupt file
/// must never take down the app.
/// </summary>
public sealed class AmbientMusicService : IDisposable
{
    private static readonly string[] CachedTrackExtensions = [".mp3", ".wav", ".flac", ".m4a", ".ogg"];

    private const int FadeOutMs = 220;
    private const int DwellMs = 1200;
    private const int FadeInMs = 550;
    private const int FadeInSteps = 10;

    private readonly string _musicCacheDirectory;
    private readonly MediaPlayer _player;

    private CancellationTokenSource? _cts;
    private string? _pendingOrActiveTrack;
    private GameRecord? _lastGame;
    private bool _suspended;
    private bool _disposed;
    private double _volumeBeforeFade;

    public AmbientMusicService(string musicCacheDirectory)
    {
        if (string.IsNullOrWhiteSpace(musicCacheDirectory))
            throw new ArgumentException("A music cache directory is required.", nameof(musicCacheDirectory));

        _musicCacheDirectory = musicCacheDirectory;

        try
        {
            Directory.CreateDirectory(_musicCacheDirectory);
        }
        catch (Exception)
        {
            // A read-only or unavailable cache just means no cached tracks.
        }

        _player = new MediaPlayer
        {
            IsLoopingEnabled = true,
            AutoPlay = false,
            Volume = MasterVolume,
        };
    }

    /// <summary>Raised whenever playback, mute, or volume state changes.</summary>
    public event Action? StateChanged;

    public bool IsMuted { get; private set; }

    public double MasterVolume { get; private set; } = 0.35;

    public bool IsPlaying { get; private set; }

    public string? CurrentTrackPath { get; private set; }

    /// <summary>Returns the game's own BGM file, else the first cached track for the game, else null.</summary>
    public string? ResolveTrack(GameRecord? game)
    {
        if (game is null) return null;

        if (!string.IsNullOrWhiteSpace(game.BgmPath) && File.Exists(game.BgmPath))
            return game.BgmPath;

        if (game.Id == Guid.Empty) return null;

        var stem = game.Id.ToString("N");
        foreach (var extension in CachedTrackExtensions)
        {
            try
            {
                var candidate = Path.Combine(_musicCacheDirectory, stem + extension);
                if (File.Exists(candidate)) return candidate;
            }
            catch (Exception)
            {
                // Malformed path; keep looking at the remaining extensions.
            }
        }

        return null;
    }

    /// <summary>Copies a user-chosen audio file into the cache and returns the cached path.</summary>
    public string ImportTrack(Guid gameId, string sourceFile)
    {
        if (string.IsNullOrWhiteSpace(sourceFile))
            throw new ArgumentException("A source file is required.", nameof(sourceFile));

        Directory.CreateDirectory(_musicCacheDirectory);

        var extension = Path.GetExtension(sourceFile);
        if (string.IsNullOrWhiteSpace(extension)) extension = ".mp3";

        var destination = Path.Combine(
            _musicCacheDirectory,
            $"{gameId:N}-{DateTimeOffset.Now.ToUnixTimeMilliseconds()}{extension}");

        File.Copy(sourceFile, destination, overwrite: true);
        return destination;
    }

    /// <summary>Previews the ambient track for the highlighted game, after a short dwell.</summary>
    public void PreviewGame(GameRecord? game)
    {
        if (_disposed) return;

        _lastGame = game;

        var track = ResolveTrack(game);

        if (string.IsNullOrWhiteSpace(track) || IsMuted || _suspended)
        {
            CancelPending();
            _pendingOrActiveTrack = null;
            FadeOutAndPause(FadeOutMs);
            return;
        }

        if (!_suspended &&
            string.Equals(_pendingOrActiveTrack, track, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        CancelPending();

        var cts = new CancellationTokenSource();
        _cts = cts;
        _pendingOrActiveTrack = track;

        _ = PreviewAsync(track, cts.Token);
    }

    /// <summary>Stops audio immediately so launched games or a minimized window never play BGM.</summary>
    public void Suspend()
    {
        if (_disposed) return;

        _suspended = true;
        CancelPending();
        _pendingOrActiveTrack = null;
        FadeOutAndPause(FadeOutMs);
    }

    /// <summary>Restarts the current game's preview when playback is allowed again.</summary>
    public void Resume()
    {
        if (_disposed) return;

        _suspended = false;
        if (IsMuted) return;

        var game = _lastGame;
        if (game is null) return;

        if (ResolveTrack(game) is null) return;

        PreviewGame(game);
    }

    public void SetMuted(bool muted)
    {
        if (_disposed) return;

        IsMuted = muted;

        if (muted)
        {
            CancelPending();
            _pendingOrActiveTrack = null;
            FadeOutAndPause(FadeOutMs);
        }
        else if (!_suspended)
        {
            PreviewGame(_lastGame);
        }

        StateChanged?.Invoke();
    }

    public void SetVolume(double volume)
    {
        if (_disposed) return;

        MasterVolume = Math.Clamp(volume, 0.0, 1.0);

        if (IsPlaying)
        {
            ApplyVolume(MasterVolume);
        }

        StateChanged?.Invoke();
    }

    private async Task PreviewAsync(string track, CancellationToken token)
    {
        try
        {
            // Fade the outgoing track down before the dwell pause.
            if (IsPlaying)
            {
                var from = _volumeBeforeFade;
                await FadeVolumeAsync(from, 0.0, FadeOutMs, FadeInSteps, token).ConfigureAwait(true);
            }

            PausePlayer();
            SetIsPlaying(false);
            SetCurrentTrack(null);

            await Task.Delay(DwellMs, token).ConfigureAwait(true);
            if (token.IsCancellationRequested || _disposed) return;

            if (IsMuted || _suspended || !string.Equals(_pendingOrActiveTrack, track, StringComparison.OrdinalIgnoreCase))
                return;

            if (!TryOpenSource(track))
            {
                _pendingOrActiveTrack = null;
                return;
            }

            ApplyVolume(0.0);
            TryPlay();
            SetCurrentTrack(track);
            SetIsPlaying(true);

            await FadeVolumeAsync(0.0, MasterVolume, FadeInMs, FadeInSteps, token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Superseded by another preview, suspend, or dispose.
        }
        catch (Exception)
        {
            // Playback failures are non-fatal: this is decorative audio.
            SetIsPlaying(false);
        }
    }

    private bool TryOpenSource(string track)
    {
        try
        {
            var fullPath = Path.GetFullPath(track);
            var source = MediaSource.CreateFromUri(new Uri(fullPath));
            _player.Source = source;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void FadeOutAndPause(int durationMs)
    {
        if (_disposed) return;

        try
        {
            if (!IsPlaying)
            {
                PausePlayer();
                SetIsPlaying(false);
                SetCurrentTrack(null);
                return;
            }

            var cts = new CancellationTokenSource();
            _cts = cts;
            _ = FadeOutAndPauseAsync(cts.Token, durationMs);
        }
        catch (Exception)
        {
            PausePlayer();
            SetIsPlaying(false);
            SetCurrentTrack(null);
        }
    }

    private async Task FadeOutAndPauseAsync(CancellationToken token, int durationMs)
    {
        try
        {
            var from = _volumeBeforeFade;
            await FadeVolumeAsync(from, 0.0, durationMs, FadeInSteps, token).ConfigureAwait(true);
            if (token.IsCancellationRequested || _disposed) return;

            PausePlayer();
            SetIsPlaying(false);
            SetCurrentTrack(null);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
            PausePlayer();
            SetIsPlaying(false);
        }
    }

    private async Task FadeVolumeAsync(double from, double to, int durationMs, int steps, CancellationToken token)
    {
        if (steps <= 0) steps = 1;

        var stepDelay = Math.Max(1, durationMs / steps);
        var clampedFrom = Math.Clamp(from, 0.0, 1.0);
        var clampedTo = Math.Clamp(to, 0.0, 1.0);

        ApplyVolume(clampedFrom);

        for (var step = 1; step <= steps; step++)
        {
            await Task.Delay(stepDelay, token).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();

            var progress = (double)step / steps;
            ApplyVolume(clampedFrom + ((clampedTo - clampedFrom) * progress));
        }
    }

    private void ApplyVolume(double volume)
    {
        _volumeBeforeFade = Math.Clamp(volume, 0.0, 1.0);

        try
        {
            _player.Volume = _volumeBeforeFade;
        }
        catch (Exception)
        {
            // Player may already be torn down or in a failed state.
        }
    }

    private void TryPlay()
    {
        try
        {
            _player.Play();
        }
        catch (Exception)
        {
            SetIsPlaying(false);
        }
    }

    private void PausePlayer()
    {
        try
        {
            _player.Pause();
        }
        catch (Exception)
        {
            // Ignore: nothing to pause or the player already failed.
        }
    }

    private void SetIsPlaying(bool playing)
    {
        if (IsPlaying == playing) return;

        IsPlaying = playing;
        StateChanged?.Invoke();
    }

    private void SetCurrentTrack(string? track)
    {
        if (string.Equals(CurrentTrackPath, track, StringComparison.Ordinal)) return;

        CurrentTrackPath = track;
        StateChanged?.Invoke();
    }

    private void CancelPending()
    {
        var cts = _cts;
        _cts = null;

        if (cts is null) return;

        try
        {
            cts.Cancel();
            cts.Dispose();
        }
        catch (Exception)
        {
            // Cancellation must never throw.
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        CancelPending();
        _pendingOrActiveTrack = null;

        try
        {
            _player.Pause();
        }
        catch (Exception)
        {
        }

        try
        {
            _player.Source = null;
        }
        catch (Exception)
        {
        }

        try
        {
            _player.Dispose();
        }
        catch (Exception)
        {
        }
    }
}
