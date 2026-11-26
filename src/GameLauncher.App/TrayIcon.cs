using System.Runtime.InteropServices;

namespace GameLauncher;

public sealed record TrayItem(string Text, Action? Run, bool Enabled = true)
{
    public static TrayItem Separator { get; } = new("", null, false);
}

public sealed class TrayIcon : IDisposable
{
    private const string ClassName = "GameLauncher.Tray";
    private const uint CallbackMessage = 0x8000 + 1;
    private const uint IconId = 1;
    private const int FirstCommand = 1;
    private const int HotkeyId = 0x474C;
    private const uint WmHotkey = 0x0312;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModNoRepeat = 0x4000;
    private const uint VkSpace = 0x20;

    private readonly WndProc _proc;
    private readonly IntPtr _window;
    private readonly IntPtr _icon;
    private readonly string _tip;
    private readonly uint _taskbarCreated;
    private readonly bool _hotkeyRegistered;
    private bool _disposed;

    public TrayIcon(string iconPath, string tip)
    {
        _tip = tip;
        _proc = OnMessage;
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        var instance = GetModuleHandle(null);
        var windowClass = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
            hInstance = instance,
            lpszClassName = ClassName,
        };
        RegisterClassEx(ref windowClass);
        _window = CreateWindowEx(0, ClassName, tip, 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        var size = GetSystemMetrics(SmCxSmIcon);
        if (File.Exists(iconPath))
            _icon = LoadImage(IntPtr.Zero, iconPath, ImageIcon, size, size, LrLoadFromFile);
        Add();
        if (RegisterHotKey(_window, HotkeyId, ModAlt | ModNoRepeat, VkSpace))
        {
            _hotkeyRegistered = true;
            HotkeyLabel = "Alt+Space";
        }
        else if (RegisterHotKey(_window, HotkeyId, ModControl | ModAlt | ModNoRepeat, VkSpace))
        {
            _hotkeyRegistered = true;
            HotkeyLabel = "Ctrl+Alt+Space";
        }
    }

    public event Action? Invoked;
    public event Action? HotkeyInvoked;

    public bool GlobalHotkeyAvailable => _hotkeyRegistered;
    public string HotkeyLabel { get; } = "Ctrl+K";

    public Func<IReadOnlyList<TrayItem>>? Menu { get; set; }

    public void Notify(string title, string text)
    {
        var data = Data(NifInfo);
        data.szInfoTitle = title;
        data.szInfo = text;
        data.dwInfoFlags = NiifInfo;
        Shell_NotifyIcon(NimModify, ref data);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_hotkeyRegistered)
            UnregisterHotKey(_window, HotkeyId);
        var data = Data(0);
        Shell_NotifyIcon(NimDelete, ref data);
        DestroyWindow(_window);
        if (_icon != IntPtr.Zero)
            DestroyIcon(_icon);
    }

    public static void BringToFront(IntPtr window) => SetForegroundWindow(window);

    private void Add()
    {
        var data = Data(NifMessage | NifIcon | NifTip);
        Shell_NotifyIcon(NimAdd, ref data);
    }

    private NOTIFYICONDATA Data(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _window,
        uID = IconId,
        uFlags = flags,
        uCallbackMessage = CallbackMessage,
        hIcon = _icon,
        szTip = _tip,
        szInfo = "",
        szInfoTitle = "",
    };

    private IntPtr OnMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (message == CallbackMessage)
        {
            // Native callbacks must not let exceptions escape into the window procedure.
            try
            {
                switch ((uint)lParam.ToInt64() & 0xFFFF)
                {
                    case WmLButtonUp:
                        Invoked?.Invoke();
                        break;
                    case WmRButtonUp:
                        ShowMenu();
                        break;
                }
            }
            catch (Exception ex)
            {
                App.WriteCrash(ex);
            }

            return IntPtr.Zero;
        }

        if (message == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            try
            {
                HotkeyInvoked?.Invoke();
            }
            catch (Exception ex)
            {
                App.WriteCrash(ex);
            }

            return IntPtr.Zero;
        }

        if (_taskbarCreated != 0 && message == _taskbarCreated)
        {
            Add();
            return IntPtr.Zero;
        }

        return DefWindowProc(hwnd, message, wParam, lParam);
    }

    private void ShowMenu()
    {
        var items = Menu?.Invoke() ?? [];
        var menu = CreatePopupMenu();
        try
        {
            for (var index = 0; index < items.Count; index++)
            {
                var item = items[index];
                if (ReferenceEquals(item, TrayItem.Separator))
                    AppendMenu(menu, MfSeparator, UIntPtr.Zero, null);
                else
                    AppendMenu(menu, item.Enabled ? MfString : MfString | MfGrayed, (UIntPtr)(uint)(index + FirstCommand), item.Text.Replace("&", "&&"));
            }

            GetCursorPos(out var point);
            SetForegroundWindow(_window);
            var chosen = TrackPopupMenuEx(menu, TpmReturnCmd | TpmRightButton | TpmNoNotify, point.X, point.Y, _window, IntPtr.Zero);
            PostMessage(_window, 0, IntPtr.Zero, IntPtr.Zero);
            var picked = chosen - FirstCommand;
            if (picked >= 0 && picked < items.Count)
                items[picked].Run?.Invoke();
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private const uint NimAdd = 0;
    private const uint NimModify = 1;
    private const uint NimDelete = 2;
    private const uint NifMessage = 0x1;
    private const uint NifIcon = 0x2;
    private const uint NifTip = 0x4;
    private const uint NifInfo = 0x10;
    private const uint NiifInfo = 0x1;
    private const uint WmLButtonUp = 0x0202;
    private const uint WmRButtonUp = 0x0205;
    private const uint MfString = 0x0;
    private const uint MfGrayed = 0x1;
    private const uint MfSeparator = 0x800;
    private const uint TpmRightButton = 0x2;
    private const uint TpmNoNotify = 0x80;
    private const uint TpmReturnCmd = 0x100;
    private const uint ImageIcon = 1;
    private const uint LrLoadFromFile = 0x10;
    private const int SmCxSmIcon = 49;

    private delegate IntPtr WndProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassEx(ref WNDCLASSEX windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(
        uint exStyle, string className, string windowName, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImage(IntPtr instance, string name, uint type, int width, int height, uint load);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr id, string? text);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr window, IntPtr parameters);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
