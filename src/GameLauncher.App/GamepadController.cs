using Microsoft.UI.Dispatching;
using Windows.Gaming.Input;

namespace GameLauncher;

public enum GamepadAction
{
    Up,
    Down,
    Left,
    Right,
    Confirm,          // A
    Back,             // B
    Details,          // X
    Random,           // Y
    PrevShelf,        // LeftShoulder (LB)
    NextShelf,        // RightShoulder (RB)
    CommandPalette,   // Menu (Start)
    ToggleFullscreen, // View (Back)
}

/// <summary>
/// Polls the first connected gamepad on a 16ms UI-dispatcher timer and turns raw
/// readings into discrete navigation actions (edge-triggered buttons, throttled D-Pad).
/// </summary>
public sealed class GamepadController : IDisposable
{
    private const double StickDeadzone = 0.40;
    private const long InitialRepeatDelayMs = 340;
    private const long RepeatIntervalMs = 115;

    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherQueueTimer _timer;

    private GamepadButtons _previousButtons;
    private GamepadAction? _heldDirection;
    private long _nextRepeatAtMs;
    private bool _disposed;

    public GamepadController(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));

        _timer = dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(16);
        _timer.IsRepeating = true;
        _timer.Tick += OnTick;

        Gamepad.GamepadAdded += OnGamepadAdded;
        Gamepad.GamepadRemoved += OnGamepadRemoved;

        IsConnected = Gamepad.Gamepads.Count > 0;
        if (_dispatcher.HasThreadAccess)
        {
            ApplyConnectionState();
        }
        else
        {
            Post(ApplyConnectionState);
        }
    }

    /// <summary>Raised on the UI thread when the connection count transitions between 0 and &gt;0.</summary>
    public event Action<bool>? ConnectionChanged;

    /// <summary>Raised on the UI thread when a gamepad action fires.</summary>
    public event Action<GamepadAction>? ActionPressed;

    /// <summary>
    /// When false, readings are ignored entirely so a backgrounded or minimized
    /// window never hijacks gamepad input while a game is running.
    /// </summary>
    public bool Enabled { get; set; } = true;

    public bool IsConnected { get; private set; }

    private static GamepadAction? ResolveDirection(GamepadReading reading)
    {
        var buttons = reading.Buttons;

        // In Windows.Gaming.Input, +Y is UP and -Y is DOWN.
        var up = (buttons & GamepadButtons.DPadUp) != GamepadButtons.None || reading.LeftThumbstickY > StickDeadzone;
        var down = (buttons & GamepadButtons.DPadDown) != GamepadButtons.None || reading.LeftThumbstickY < -StickDeadzone;
        var left = (buttons & GamepadButtons.DPadLeft) != GamepadButtons.None || reading.LeftThumbstickX < -StickDeadzone;
        var right = (buttons & GamepadButtons.DPadRight) != GamepadButtons.None || reading.LeftThumbstickX > StickDeadzone;

        if (up) return GamepadAction.Up;
        if (down) return GamepadAction.Down;
        if (left) return GamepadAction.Left;
        if (right) return GamepadAction.Right;
        return null;
    }

    private void OnGamepadAdded(object? sender, Gamepad gamepad) => Post(ApplyConnectionState);

    private void OnGamepadRemoved(object? sender, Gamepad gamepad) => Post(ApplyConnectionState);

    private void Post(Action action)
    {
        if (_disposed) return;

        if (_dispatcher.HasThreadAccess)
        {
            action();
            return;
        }

        _dispatcher.TryEnqueue(() =>
        {
            if (!_disposed) action();
        });
    }

    /// <summary>Runs on the UI thread: syncs timer state and raises ConnectionChanged on 0 &lt;-&gt; &gt;0 transitions.</summary>
    private void ApplyConnectionState()
    {
        if (_disposed) return;

        var connected = Gamepad.Gamepads.Count > 0;

        try
        {
            if (connected)
            {
                if (!_timer.IsRunning) _timer.Start();
            }
            else if (_timer.IsRunning)
            {
                _timer.Stop();
            }
        }
        catch (Exception)
        {
            // Timer lifecycle must never surface as an unhandled exception.
        }

        if (!connected) ResetState();

        if (connected == IsConnected) return;

        IsConnected = connected;
        ConnectionChanged?.Invoke(connected);
    }

    private void OnTick(DispatcherQueueTimer sender, object args)
    {
        if (_disposed) return;

        if (!Enabled)
        {
            ResetState();
            return;
        }

        var gamepads = Gamepad.Gamepads;
        if (gamepads.Count == 0)
        {
            ResetState();
            return;
        }

        GamepadReading reading;
        try
        {
            reading = gamepads[0].GetCurrentReading();
        }
        catch (Exception)
        {
            ResetState();
            return;
        }

        RaiseDirection(ResolveDirection(reading));
        RaiseButtons(reading.Buttons);
    }

    private void RaiseDirection(GamepadAction? direction)
    {
        if (direction is null)
        {
            _heldDirection = null;
            _nextRepeatAtMs = 0;
            return;
        }

        var now = Environment.TickCount64;

        if (_heldDirection != direction)
        {
            // First press of a direction fires immediately.
            _heldDirection = direction;
            _nextRepeatAtMs = now + InitialRepeatDelayMs;
            Raise(direction.Value);
            return;
        }

        if (now >= _nextRepeatAtMs)
        {
            _nextRepeatAtMs = now + RepeatIntervalMs;
            Raise(direction.Value);
        }
    }

    private void RaiseButtons(GamepadButtons buttons)
    {
        var pressed = (GamepadButtons)((uint)buttons & ~(uint)_previousButtons);
        _previousButtons = buttons;

        if (pressed == GamepadButtons.None) return;

        if ((pressed & GamepadButtons.A) != GamepadButtons.None) Raise(GamepadAction.Confirm);
        if ((pressed & GamepadButtons.B) != GamepadButtons.None) Raise(GamepadAction.Back);
        if ((pressed & GamepadButtons.X) != GamepadButtons.None) Raise(GamepadAction.Details);
        if ((pressed & GamepadButtons.Y) != GamepadButtons.None) Raise(GamepadAction.Random);
        if ((pressed & GamepadButtons.LeftShoulder) != GamepadButtons.None) Raise(GamepadAction.PrevShelf);
        if ((pressed & GamepadButtons.RightShoulder) != GamepadButtons.None) Raise(GamepadAction.NextShelf);
        if ((pressed & GamepadButtons.Menu) != GamepadButtons.None) Raise(GamepadAction.CommandPalette);
        if ((pressed & GamepadButtons.View) != GamepadButtons.None) Raise(GamepadAction.ToggleFullscreen);
    }

    private void Raise(GamepadAction action)
    {
        if (_disposed) return;
        ActionPressed?.Invoke(action);
    }

    private void ResetState()
    {
        _previousButtons = GamepadButtons.None;
        _heldDirection = null;
        _nextRepeatAtMs = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        Gamepad.GamepadAdded -= OnGamepadAdded;
        Gamepad.GamepadRemoved -= OnGamepadRemoved;

        _timer.Tick -= OnTick;
        try
        {
            if (_timer.IsRunning) _timer.Stop();
        }
        catch (Exception)
        {
            // Ignore: timer may already be torn down with the window.
        }

        ResetState();
    }
}
