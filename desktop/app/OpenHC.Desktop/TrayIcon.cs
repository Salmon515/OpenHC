using System.ComponentModel;
using System.Runtime.InteropServices;

namespace OpenHC.Desktop;

/// <summary>用 Win32 Shell_NotifyIcon 实现的托盘图标，不依赖第三方包。</summary>
internal sealed class TrayIcon : IDisposable
{
    private const string ClassName = "OpenHC.TrayWindow";
    private const int WM_APP = 0x8000;
    private const int WM_TRAY = WM_APP + 1;
    private const int WM_NULL = 0x0000;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_CONTEXTMENU = 0x007B;
    private const int NIM_ADD = 0;
    private const int NIM_DELETE = 2;
    private const int NIF_MESSAGE = 0x1;
    private const int NIF_ICON = 0x2;
    private const int NIF_TIP = 0x4;
    private const int IMAGE_ICON = 1;
    private const int LR_LOADFROMFILE = 0x10;
    private const int LR_DEFAULTSIZE = 0x40;
    private const int IDI_APPLICATION = 32512;
    private const int MF_STRING = 0;
    private const int TPM_RIGHTBUTTON = 0x2;
    private const int TPM_RETURNCMD = 0x100;
    private const int ID_SHOW = 1;
    private const int ID_EXIT = 2;

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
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
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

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

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassEx(ref WNDCLASSEX wc);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string className, string windowName, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImage(IntPtr instance, string name, uint type, int cx, int cy, uint load);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr LoadIcon(IntPtr instance, IntPtr name);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("shell32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr id, string item);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr hWnd, IntPtr rect);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);

    private readonly IntPtr _hwnd;
    private readonly IntPtr _icon;
    private readonly WndProcDelegate _wndProc;
    private readonly Action _show;
    private readonly Action _exit;
    private readonly Action<string>? _log;
    private NOTIFYICONDATA _data;
    private bool _added;
    private long _lastMenuTick;

    public TrayIcon(string iconPath, string tooltip, Action show, Action exit, Action<string>? log = null)
    {
        _show = show;
        _exit = exit;
        _log = log;
        _wndProc = WndProc;

        var instance = GetModuleHandle(null);
        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = instance,
            lpszClassName = ClassName,
        };
        var atom = RegisterClassEx(ref wc);
        if (atom == 0)
        {
            var error = Marshal.GetLastWin32Error();
            if (error != 1410) // ERROR_CLASS_ALREADY_EXISTS
                throw new Win32Exception(error);
        }

        _hwnd = CreateWindowEx(0, ClassName, "OpenHC", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error());

        _icon = LoadImage(IntPtr.Zero, iconPath, IMAGE_ICON, 0, 0, LR_LOADFROMFILE | LR_DEFAULTSIZE);
        if (_icon == IntPtr.Zero)
            _icon = LoadIcon(IntPtr.Zero, (IntPtr)IDI_APPLICATION);

        _data = new NOTIFYICONDATA
        {
            cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = WM_TRAY,
            hIcon = _icon,
            szTip = tooltip,
            szInfo = "",
            szInfoTitle = "",
        };
        if (!Shell_NotifyIcon(NIM_ADD, ref _data))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        _added = true;
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        // 不同 Windows 版本/通知图标版本下，右键可能送 WM_RBUTTONUP，也可能送
        // WM_CONTEXTMENU。两种都接，避免只能左键恢复、右键没反应。
        if (msg == WM_CONTEXTMENU)
        {
            ShowMenu();
            return IntPtr.Zero;
        }
        if (msg == WM_TRAY)
        {
            var mouse = (int)(lParam.ToInt64() & 0xFFFF);
            if (mouse == WM_LBUTTONUP)
            {
                _show();
                return IntPtr.Zero;
            }
            if (mouse == WM_RBUTTONUP || mouse == WM_CONTEXTMENU)
            {
                ShowMenu();
                return IntPtr.Zero;
            }
        }
        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private void ShowMenu()
    {
        // 同一次右键偶尔会同时收到两条消息，300ms 内只弹一次。
        var now = Environment.TickCount64;
        if (now - _lastMenuTick < 300) return;
        _lastMenuTick = now;

        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero)
        {
            _log?.Invoke("托盘菜单创建失败：" + Marshal.GetLastWin32Error());
            return;
        }
        try
        {
            if (!AppendMenu(menu, MF_STRING, (UIntPtr)ID_SHOW, "显示主窗口") ||
                !AppendMenu(menu, MF_STRING, (UIntPtr)ID_EXIT, "退出"))
            {
                _log?.Invoke("托盘菜单添加项目失败：" + Marshal.GetLastWin32Error());
                return;
            }
            GetCursorPos(out var point);
            // 托盘菜单必须先让宿主窗口到前台，否则点菜单外面时菜单不会消失。
            SetForegroundWindow(_hwnd);
            var command = TrackPopupMenu(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD, point.X, point.Y, 0, _hwnd, IntPtr.Zero);
            PostMessage(_hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);
            if (command == ID_SHOW) _show();
            else if (command == ID_EXIT) _exit();
        }
        catch (Exception e)
        {
            _log?.Invoke("托盘菜单失败：" + e.Message);
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        if (_added)
        {
            Shell_NotifyIcon(NIM_DELETE, ref _data);
            _added = false;
        }
        if (_hwnd != IntPtr.Zero) DestroyWindow(_hwnd);
        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
    }
}
