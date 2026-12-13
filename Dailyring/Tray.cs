using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;

namespace Dailyring;

/// <summary>
/// Dailyring's icon in the notification area: click it to open the window, right-click for Open and Quit.
/// A hidden Win32 window receives the icon's mouse messages on the UI thread.
/// </summary>
sealed class TrayIcon : IDisposable
{
    const string ClassName = "DailyringTrayWindow";
    const uint WM_TRAY = 0x8000 + 1; // WM_APP + 1
    const uint WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205;
    const int CmdOpen = 1, CmdQuit = 2;

    readonly WndProc _proc; // kept alive: Windows calls it for as long as the window exists
    readonly IntPtr _hwnd, _icon;
    readonly uint _taskbarCreated;
    readonly string _tip;
    readonly Action _open, _quit;
    bool _disposed;

    public TrayIcon(string iconPath, string tip, Action open, Action quit)
    {
        _tip = tip;
        _open = open;
        _quit = quit;
        _proc = WindowProc;

        var hinstance = GetModuleHandle(null);
        var wc = new WNDCLASSEX
        {
            cbSize = Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
            hInstance = hinstance,
            lpszClassName = ClassName,
        };
        RegisterClassEx(ref wc);
        // A plain hidden window, not a message-only one: only top-level windows hear "TaskbarCreated".
        _hwnd = CreateWindowEx(0, ClassName, "Dailyring", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, hinstance, IntPtr.Zero);

        uint dpi = GetDpiForSystem();
        _icon = LoadImage(IntPtr.Zero, iconPath, 1 /* IMAGE_ICON */,
            GetSystemMetricsForDpi(49 /* SM_CXSMICON */, dpi), GetSystemMetricsForDpi(50 /* SM_CYSMICON */, dpi), 0x10 /* LR_LOADFROMFILE */);

        // Explorer sends this after it restarts; the icon has to be added again.
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        Add();
    }

    void Add()
    {
        var data = Data();
        if (!Shell_NotifyIcon(0 /* NIM_ADD */, ref data))
            Log.Write("Couldn't add the tray icon.");
    }

    NOTIFYICONDATA Data() => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _hwnd,
        uID = 1,
        uFlags = 0x1 | 0x2 | 0x4, // NIF_MESSAGE | NIF_ICON | NIF_TIP
        uCallbackMessage = WM_TRAY,
        hIcon = _icon,
        szTip = _tip,
    };

    IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (msg == WM_TRAY)
            {
                switch ((uint)lParam.ToInt64())
                {
                    case WM_LBUTTONUP: _open(); break;
                    case WM_RBUTTONUP: ShowMenu(); break;
                }
                return IntPtr.Zero;
            }
            if (msg == _taskbarCreated && !_disposed)
            {
                Add();
                return IntPtr.Zero;
            }
        }
        catch (Exception ex)
        {
            Log.Write("Tray icon: " + ex.Message);
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    void ShowMenu()
    {
        var menu = CreatePopupMenu();
        AppendMenu(menu, 0 /* MF_STRING */, CmdOpen, "Open Dailyring");
        AppendMenu(menu, 0x800 /* MF_SEPARATOR */, 0, null);
        AppendMenu(menu, 0, CmdQuit, "Quit");
        SetMenuDefaultItem(menu, CmdOpen, 0);

        GetCursorPos(out var pt);
        SetForegroundWindow(_hwnd); // so the menu closes when you click elsewhere
        int cmd = TrackPopupMenuEx(menu, 0x0100 /* TPM_RETURNCMD */ | 0x0002 /* TPM_RIGHTBUTTON */, pt.X, pt.Y, _hwnd, IntPtr.Zero);
        PostMessage(_hwnd, 0 /* WM_NULL */, IntPtr.Zero, IntPtr.Zero);
        DestroyMenu(menu);

        if (cmd == CmdOpen) _open();
        else if (cmd == CmdQuit) _quit();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var data = Data();
        Shell_NotifyIcon(2 /* NIM_DELETE */, ref data);
        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
        DestroyWindow(_hwnd);
    }

    delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASSEX
    {
        public int cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID, uFlags, uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string? szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string? szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X, Y; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr CreateWindowEx(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h,
        IntPtr parent, IntPtr menu, IntPtr hinstance, IntPtr param);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr LoadImage(IntPtr hinst, string name, uint type, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] static extern uint GetDpiForSystem();
    [DllImport("user32.dll")] static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern bool Shell_NotifyIcon(uint msg, ref NOTIFYICONDATA data);
    [DllImport("user32.dll")] static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool AppendMenu(IntPtr menu, uint flags, nint id, string? text);
    [DllImport("user32.dll")] static extern bool SetMenuDefaultItem(IntPtr menu, uint item, uint byPos);
    [DllImport("user32.dll")] static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);
    [DllImport("user32.dll")] static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT pt);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
}

/// <summary>
/// "Start with Windows": a value under the current user's Run key (no admin needed) that opens Dailyring
/// in the tray when you sign in. Task Manager's Startup tab can turn it off; that counts as off here too.
/// </summary>
static class StartupEntry
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    const string ValueName = "Dailyring";
    public const string TrayArg = "--tray";

    static string Command => $"\"{Environment.ProcessPath}\" {TrayArg}";

    public static bool IsEnabled()
    {
        using var run = Registry.CurrentUser.OpenSubKey(RunKey);
        if (run?.GetValue(ValueName) is not string) return false;

        // Task Manager marks a startup app it turned off with an odd first byte here.
        using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
        return approved?.GetValue(ValueName) is not byte[] { Length: > 0 } flags || (flags[0] & 1) == 0;
    }

    public static void Set(bool on)
    {
        using var run = Registry.CurrentUser.CreateSubKey(RunKey);
        if (!on)
        {
            run.DeleteValue(ValueName, throwOnMissingValue: false);
            return;
        }
        run.SetValue(ValueName, Command);

        // Turning it on here also undoes "Disabled" from Task Manager.
        using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true);
        approved?.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    /// <summary>If the app was moved, points the startup entry at where it is now.</summary>
    public static void RepairPath()
    {
        try
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (run?.GetValue(ValueName) is not string cmd) return;
            string exe = cmd.StartsWith('"') && cmd.IndexOf('"', 1) is var end and > 0 ? cmd[1..end] : cmd;
            if (!File.Exists(exe)) run.SetValue(ValueName, Command);
        }
        catch (Exception ex)
        {
            Log.Write("Couldn't check the startup entry: " + ex.Message);
        }
    }
}

/// <summary>
/// One Dailyring window at a time. Opening the app again (Start menu, a notification) brings up the
/// running one, even from the tray, instead of starting a second copy. Background runs ("--auto") aren't counted.
/// </summary>
sealed class SingleInstance : IDisposable
{
    static readonly string Prefix = "Dailyring-" + (WindowsIdentity.GetCurrent().User?.Value ?? "user");

    readonly Mutex _mutex;
    readonly EventWaitHandle _show;
    readonly RegisteredWaitHandle _wait;

    SingleInstance(Mutex mutex, EventWaitHandle show, Action onShowRequested)
    {
        _mutex = mutex;
        _show = show;
        _wait = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => onShowRequested(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <summary>This process becomes the app, or null if another one already is. <paramref name="onShowRequested"/> runs on a pool thread.</summary>
    public static SingleInstance? TryClaim(Action onShowRequested)
    {
        var mutex = new Mutex(false, Prefix + "-window", out bool created);
        if (!created)
        {
            mutex.Dispose();
            return null;
        }
        return new SingleInstance(mutex, new EventWaitHandle(false, EventResetMode.AutoReset, Prefix + "-show"), onShowRequested);
    }

    /// <summary>Asks the running app to show its window.</summary>
    public static void ShowRunning()
    {
        AllowSetForegroundWindow(-1 /* ASFW_ANY */); // it may bring itself to the front
        if (EventWaitHandle.TryOpenExisting(Prefix + "-show", out var show))
            using (show) show.Set();
    }

    public void Dispose()
    {
        _wait.Unregister(null);
        _show.Dispose();
        _mutex.Dispose();
    }

    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);
}
