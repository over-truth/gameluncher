namespace GameLauncher;

public static class SingleInstance
{
    private static Mutex? _owner;
    private static EventWaitHandle? _wake;

    public static bool Claim()
    {
        _wake = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\GameLauncher.Wake");
        _owner = new Mutex(true, @"Local\GameLauncher.Instance", out var created);
        if (created)
            return true;
        _wake.Set();
        return false;
    }

    public static void Listen(Action onWake)
    {
        var wake = _wake ?? throw new InvalidOperationException("Claim must run first.");
        var thread = new Thread(() =>
        {
            while (wake.WaitOne())
                onWake();
        })
        {
            IsBackground = true,
            Name = "GameLauncher.Wake",
        };
        thread.Start();
    }
}
