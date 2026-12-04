// Hand-written, not generated: the few OS calls CuiSharp needs on top of CUI's
// own surface. Everything here is Windows-only and every entry point is called
// only after an OperatingSystem.IsWindows() check.
using System.Runtime.InteropServices;

namespace CuiSharp.Interop;

internal static unsafe partial class Win32
{
    /// <summary>Posts nothing and does nothing: the wake a waiting loop needs, with no effect of its own.</summary>
    internal const uint WmNull = 0x0000;

    internal const uint WmDestroy = 0x0002;
    internal const uint WmSize = 0x0005;
    internal const uint WmTimer = 0x0113;
    internal const uint WmPaint = 0x000F;
    internal const uint WmClose = 0x0010;
    internal const uint WmSetIcon = 0x0080;
    internal const uint WmNcDestroy = 0x0082;
    internal const uint WmNcHitTest = 0x0084;
    internal const uint WmApp = 0x8000;
    internal const uint WmEnterSizeMove = 0x0231;
    internal const uint WmExitSizeMove = 0x0232;

    internal const int HtClient = 1;
    internal const int HtCaption = 2;
    internal const int HtMaxButton = 9;

    /// <summary>MONITOR_DEFAULTTONULL: a point on no display answers null.</summary>
    internal const uint MonitorDefaultToNull = 0;

    /// <summary>MONITOR_DEFAULTTONEAREST: a point on no display answers the closest one.</summary>
    internal const uint MonitorDefaultToNearest = 2;

    /// <summary>MONITORINFOF_PRIMARY.</summary>
    internal const uint MonitorInfoPrimary = 1;

    /// <summary>CCHDEVICENAME: the size of szDevice in MONITORINFOEXW.</summary>
    internal const int DeviceNameLength = 32;

    /// <summary>The parent that makes a window message-only: it exists to receive messages, not to show.</summary>
    internal static readonly nint HWNDMessage = -3;

    private const int GwlWndProc = -4;
    private const int GwlUserData = -21;

    /// <summary>BOOL PostMessageW(HWND, UINT, WPARAM, LPARAM).</summary>
    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")]
    internal static partial int PostMessage(nint hwnd, uint message, nint wparam, nint lparam);

    /// <summary>Posts a close request, so the frame loop ends the way the OS close button ends it.</summary>
    internal static int RequestClose(nint hwnd) => PostMessage(hwnd, WmClose, 0, 0);

    /// <summary>LRESULT CallWindowProcW(WNDPROC, HWND, UINT, WPARAM, LPARAM).</summary>
    [LibraryImport("user32.dll", EntryPoint = "CallWindowProcW")]
    internal static partial nint CallWindowProc(nint previous, nint hwnd, uint message, nint wparam, nint lparam);

    /// <summary>LONG_PTR SetWindowLongPtrW(HWND, int, LONG_PTR).</summary>
    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    internal static partial nint SetWindowLongPtr(nint hwnd, int index, nint value);

    /// <summary>LONG_PTR GetWindowLongPtrW(HWND, int).</summary>
    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    internal static partial nint GetWindowLongPtr(nint hwnd, int index);

    /// <summary>HWND GetActiveWindow(void).</summary>
    [LibraryImport("user32.dll", EntryPoint = "GetActiveWindow")]
    internal static partial nint GetActiveWindow();

    /// <summary>int GetClassNameW(HWND, LPWSTR, int).</summary>
    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW")]
    internal static partial int GetClassName(nint hwnd, char* name, int count);

    /// <summary>BOOL EnumThreadWindows(DWORD, WNDENUMPROC, LPARAM).</summary>
    [LibraryImport("user32.dll", EntryPoint = "EnumThreadWindows")]
    internal static partial int EnumThreadWindows(uint thread, nint callback, nint lparam);

    /// <summary>BOOL SetWindowTextW(HWND, LPCWSTR).</summary>
    [LibraryImport("user32.dll", EntryPoint = "SetWindowTextW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int SetWindowText(nint hwnd, string text);

    /// <summary>BOOL IsWindow(HWND).</summary>
    [LibraryImport("user32.dll", EntryPoint = "IsWindow")]
    internal static partial int IsWindow(nint hwnd);

    /// <summary>BOOL GetClientRect(HWND, LPRECT).</summary>
    [LibraryImport("user32.dll", EntryPoint = "GetClientRect")]
    internal static partial int GetClientRect(nint hwnd, out Rect rect);

    /// <summary>BOOL ScreenToClient(HWND, LPPOINT).</summary>
    [LibraryImport("user32.dll")]
    internal static partial int ScreenToClient(nint hwnd, ref Point point);

    [LibraryImport("user32.dll")]
    internal static partial uint GetDpiForWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    internal static partial nint GetCapture();

    /// <summary>HMODULE GetModuleHandleW(LPCWSTR).</summary>
    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial nint GetModuleHandle(string? name);

    /// <summary>HICON LoadImageW(HINSTANCE, LPCWSTR, IMAGE_ICON, int, int, UINT).</summary>
    [LibraryImport("user32.dll", EntryPoint = "LoadImageW", SetLastError = true)]
    internal static partial nint LoadIcon(nint module, nint name, int imageType, int width, int height, uint flags);

    /// <summary>int GetSystemMetrics(int).</summary>
    [LibraryImport("user32.dll", EntryPoint = "GetSystemMetrics")]
    internal static partial int GetSystemMetrics(int index);

    /// <summary>LRESULT SendMessageW(HWND, UINT, WPARAM, LPARAM).</summary>
    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    internal static partial nint SendMessage(nint hwnd, uint message, nint wparam, nint lparam);

    /// <summary>FARPROC GetProcAddress(HMODULE, LPCSTR).</summary>
    [LibraryImport("kernel32.dll", EntryPoint = "GetProcAddress")]
    internal static partial nint GetProcAddress(nint module, [MarshalAs(UnmanagedType.LPStr)] string name);

    /// <summary>DWORD GetCurrentThreadId(void).</summary>
    [LibraryImport("kernel32.dll", EntryPoint = "GetCurrentThreadId")]
    internal static partial uint GetCurrentThreadId();

    [StructLayout(LayoutKind.Sequential)]
    internal struct Point
    {
        internal int X;
        internal int Y;
    }

    /// <summary>MONITORINFOEXW: the monitor rectangle, its work area, its flags and its device name.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct MonitorInfoEx
    {
        internal int Size;
        internal Rect Monitor;
        internal Rect Work;
        internal uint Flags;
        internal fixed char Device[DeviceNameLength];
    }

    /// <summary>BOOL EnumDisplayMonitors(HDC, LPCRECT, MONITORENUMPROC, LPARAM).</summary>
    [LibraryImport("user32.dll", EntryPoint = "EnumDisplayMonitors")]
    internal static partial int EnumDisplayMonitors(nint hdc, nint clip, nint callback, nint data);

    /// <summary>HMONITOR MonitorFromWindow(HWND, DWORD).</summary>
    [LibraryImport("user32.dll", EntryPoint = "MonitorFromWindow")]
    internal static partial nint MonitorFromWindow(nint hwnd, uint flags);

    /// <summary>HMONITOR MonitorFromPoint(POINT, DWORD).</summary>
    [LibraryImport("user32.dll", EntryPoint = "MonitorFromPoint")]
    internal static partial nint MonitorFromPoint(Point point, uint flags);

    /// <summary>BOOL GetMonitorInfoW(HMONITOR, LPMONITORINFO).</summary>
    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    internal static partial int GetMonitorInfo(nint monitor, ref MonitorInfoEx info);

    /// <summary>HRESULT GetDpiForMonitor(HMONITOR, MONITOR_DPI_TYPE, UINT*, UINT*).</summary>
    [LibraryImport("shcore.dll", EntryPoint = "GetDpiForMonitor")]
    private static partial int GetDpiForMonitor(nint monitor, int kind, out uint dpiX, out uint dpiY);

    /// <summary>HMONITOR MonitorFromPoint for a desktop coordinate pair.</summary>
    internal static nint MonitorFromPoint(int x, int y, uint flags) =>
        MonitorFromPoint(new Point { X = x, Y = y }, flags);

    /// <summary>One monitor as MONITORINFOEXW reports it, copied out of the enumeration callback.</summary>
    internal struct MonitorEntry
    {
        internal nint Handle;
        internal Rect Bounds;
        internal Rect Work;
        internal uint Flags;
        internal string Name;
    }

    /// <summary>Every connected display, read in one enumeration.</summary>
    internal static MonitorEntry[] Monitors()
    {
        List<MonitorEntry> found = new();
        _collecting = found;
        try
        {
            EnumDisplayMonitors(0, 0,
                (nint)(delegate* unmanaged[Stdcall]<nint, nint, nint, nint, int>)&OnMonitor, 0);
        }
        finally
        {
            _collecting = null;
        }

        return [.. found];
    }

    /// <summary>What MONITORINFOEXW says about one monitor. False when it no longer exists.</summary>
    internal static bool ReadMonitor(nint monitor, out MonitorEntry entry)
    {
        entry = default;
        if (monitor == 0)
        {
            return false;
        }

        MonitorInfoEx info = new() { Size = sizeof(MonitorInfoEx) };
        if (GetMonitorInfo(monitor, ref info) == 0)
        {
            return false;
        }

        int length = 0;
        while (length < DeviceNameLength && info.Device[length] != '\0')
        {
            length++;
        }

        entry = new MonitorEntry
        {
            Handle = monitor,
            Bounds = info.Monitor,
            Work = info.Work,
            Flags = info.Flags,
            Name = new string(info.Device, 0, length),
        };
        return true;
    }

    // DPI is a convenience, not a requirement: a Windows without shcore (or a wrapped monitor call)
    // leaves 1.0 and a placement still round-trips. Single precision, the units Ui.DpiScale uses.
    internal static float ScaleOf(nint monitor)
    {
        try
        {
            if (GetDpiForMonitor(monitor, 0, out uint dpiX, out _) == 0 && dpiX > 0)
            {
                return dpiX / 96f;
            }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
        }

        return 1f;
    }

    [ThreadStatic]
    private static List<MonitorEntry>? _collecting;

    // The one callback this framework gives the OS, so it stays as small as the display needs: it
    // copies the raw record and nothing that the managed MonitorInfo type owns.
    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static int OnMonitor(nint monitor, nint hdc, nint clip, nint data)
    {
        if (ReadMonitor(monitor, out MonitorEntry entry))
        {
            _collecting?.Add(entry);
        }

        return 1;
    }

    /// <summary>A window rectangle, in the layout RECT uses.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect
    {
        internal int Left;
        internal int Top;
        internal int Right;
        internal int Bottom;

        internal readonly int Width => Right - Left;
        internal readonly int Height => Bottom - Top;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static int OnThreadWindow(nint hwnd, nint lparam)
    {
        if (!IsCuiWindow(hwnd))
        {
            return 1;
        }

        *(nint*)lparam = hwnd;
        return 0;
    }

    /// <summary>
    /// The window CUI created on this thread: the one whose user data is a <c>cui_app*</c>.
    /// The CUI app loop owns the window and never hands the pointer back, so the loop's own
    /// window is where the app is found again — see <see cref="Hosting.LiveResize"/>.
    /// </summary>
    internal static nint FindCuiWindow()
    {
        nint active = GetActiveWindow();
        if (IsCuiWindow(active))
        {
            return active;
        }

        nint found = 0;
        EnumThreadWindows(GetCurrentThreadId(),
            (nint)(delegate* unmanaged[Stdcall]<nint, nint, int>)&OnThreadWindow, (nint)(&found));
        return found;
    }

    /// <summary>The <c>cui_app*</c> a window belongs to, or 0 when it is not a CUI window.</summary>
    internal static nint AppOf(nint hwnd) => hwnd == 0 ? 0 : GetWindowLongPtr(hwnd, GwlUserData);

    /// <summary>Whether this is one of the windows CUI registers ("CUIWindow" with an app behind it).</summary>
    internal static bool IsCuiWindow(nint hwnd)
    {
        if (AppOf(hwnd) == 0)
        {
            return false;
        }

        char* name = stackalloc char[64];
        int length = GetClassName(hwnd, name, 64);
        return length == 9 && new ReadOnlySpan<char>(name, 9).SequenceEqual("CUIWindow");
    }

    /// <summary>WNDCLASSW, with the two string fields as raw pointers the caller keeps alive across the call.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct WndClass
    {
        internal uint Style;
        internal nint WndProc;
        internal int CbClsExtra;
        internal int CbWndExtra;
        internal nint Instance;
        internal nint Icon;
        internal nint Cursor;
        internal nint Background;
        internal nint MenuName;
        internal nint ClassName;
    }

    /// <summary>ATOM RegisterClassW(const WNDCLASSW*).</summary>
    [LibraryImport("user32.dll", EntryPoint = "RegisterClassW", SetLastError = true)]
    internal static partial ushort RegisterClass(in WndClass wc);

    /// <summary>HWND CreateWindowExW(...).</summary>
    [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    internal static partial nint CreateWindowEx(
        int exStyle, string className, string windowName, int style,
        int x, int y, int width, int height,
        nint parent, nint menu, nint instance, nint param);

    /// <summary>UINT_PTR SetTimer(HWND, UINT_PTR, UINT, TIMERPROC): NULL proc posts WM_TIMER to the window procedure.</summary>
    [LibraryImport("user32.dll", EntryPoint = "SetTimer")]
    internal static partial nint SetTimer(nint hwnd, nint eventId, uint elapsedMs, nint proc);

    /// <summary>BOOL KillTimer(HWND, UINT_PTR).</summary>
    [LibraryImport("user32.dll", EntryPoint = "KillTimer")]
    internal static partial int KillTimer(nint hwnd, nint eventId);

    /// <summary>BOOL DestroyWindow(HWND).</summary>
    [LibraryImport("user32.dll", EntryPoint = "DestroyWindow")]
    internal static partial int DestroyWindow(nint hwnd);

    /// <summary>MSG, the subset a pump loop reads.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Msg
    {
        internal nint Hwnd;
        internal uint Message;
        internal nint WParam;
        internal nint LParam;
        internal uint Time;
        internal int PtX;
        internal int PtY;
    }

    internal const uint PmRemove = 1;

    /// <summary>BOOL PeekMessageW(MSG*, HWND, UINT, UINT, UINT).</summary>
    [LibraryImport("user32.dll", EntryPoint = "PeekMessageW")]
    internal static partial int PeekMessage(out Msg msg, nint hwnd, uint min, uint max, uint remove);

    /// <summary>LRESULT DispatchMessageW(const MSG*).</summary>
    [LibraryImport("user32.dll", EntryPoint = "DispatchMessageW")]
    internal static partial nint DispatchMessage(in Msg msg);

    /// <summary>LRESULT DefWindowProcW(HWND, UINT, WPARAM, LPARAM).</summary>
    [LibraryImport("user32.dll", EntryPoint = "DefWindowProcW")]
    internal static partial nint DefWindowProc(nint hwnd, uint message, nint wparam, nint lparam);

    /// <summary>BOOL UnregisterClassW(LPCWSTR, HINSTANCE).</summary>
    [LibraryImport("user32.dll", EntryPoint = "UnregisterClassW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int UnregisterClass(string className, nint instance);

    /// <summary>Replaces the window procedure, returning the one CUI installed.</summary>
    internal static nint HookWindowProc(nint hwnd, nint replacement) =>
        SetWindowLongPtr(hwnd, GwlWndProc, replacement);

    /// <summary>Puts a window procedure back.</summary>
    internal static void UnhookWindowProc(nint hwnd, nint original) =>
        SetWindowLongPtr(hwnd, GwlWndProc, original);
}
