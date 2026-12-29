using CuiSharp.Interop;

namespace CuiSharp;

/// <summary>
/// The OS window behind a running app: the handle to brand, log and query, without a P/Invoke of
/// your own.
/// <para>
/// <see cref="CuiAppOptions.WindowCreated"/> hands one of these over after CUI has created the
/// window and before the first frame draws, which is the first moment a window has a handle at
/// all — far too late for <see cref="Hosting.Component.OnInitialized"/>, which runs before the
/// window exists.
/// </para>
/// <para>
/// CuiApp owns the <c>cui_app*</c> through creation, every frame and destruction. This object
/// borrows that handle on every desktop backend; it is invalidated after teardown so a retained
/// window cannot reach freed memory or accidentally address CUI's current app.
/// </para>
/// </summary>
public sealed class CuiWindow
{
    private nint _app;
    private bool _alive = true;
    private int _closeRequested;
    internal NativeAppWake? Wake;
    private readonly int _windowThreadId = Environment.CurrentManagedThreadId;

    internal bool IsOnWindowThread => Environment.CurrentManagedThreadId == _windowThreadId;

    internal bool IsAlive => _alive;

    private bool Alive
    {
        get
        {
            if (_alive && !IsOnWindowThread)
            {
                throw new InvalidOperationException("Access native window state on its owning thread; RequestClose may be called from a worker.");
            }
            return _alive;
        }
    }

    /// <summary>Run by <see cref="SetCustomTitleBar"/> so the frame's cached caption state follows the window.</summary>
    internal Action<bool>? CaptionChanged;

    internal CuiWindow(nint app) => _app = app;

    /// <summary>
    /// The HWND on Windows, the X11 window id or Wayland <c>wl_surface *</c> on Linux,
    /// and <c>NSWindow *</c> on macOS — whatever
    /// this platform's own APIs expect. 0 until the window exists.
    /// </summary>
    public nint NativeWindow => Alive ? Native.AppNativeWindow(_app) : 0;

    /// <summary>
    /// The connection the window belongs to, for X11 or Wayland calls of your own: the X11
    /// <c>Display *</c> or the Wayland <c>wl_display *</c>. It stays CUI's — never close it.
    /// 0 everywhere else (Windows, macOS, SDL and GLFW backends, and once the window is gone).
    /// </summary>
    public nint NativeDisplay => Alive ? Native.AppNativeDisplay(_app) : 0;

    /// <summary>The backend that created the window: <c>win32</c>, <c>x11</c>, <c>cocoa</c>, …</summary>
    public string Backend
    {
        get
        {
            nint name = Native.AppBackend(_app);
            return System.Runtime.InteropServices.Marshal.PtrToStringUTF8(name) ?? "unknown";
        }
    }

    /// <summary>
    /// True when OpenGL was unavailable and CUI draws with its software rasterizer. Worth logging
    /// on a station or a remote session: it explains a frame rate nobody can reproduce.
    /// </summary>
    public bool IsSoftwareRenderer => Alive && Native.AppIsSoftware(_app) != 0;

    /// <summary>The client area in physical pixels.</summary>
    public (int Width, int Height) PixelSize
    {
        get
        {
            if (!Alive)
            {
                return (0, 0);
            }

            NativeVec2 size = Native.AppSize(_app);
            return ((int)size.X, (int)size.Y);
        }
    }

    /// <summary>
    /// The display this window is on, with its work area and DPI, or null where the platform does not
    /// answer (see <see cref="Monitors"/>). What a placement needs to remember beside the position.
    /// </summary>
    public MonitorInfo? Monitor => Monitors.ForWindow(NativeWindow);

    /// <summary>True when the window is maximized, as the system reports it now.</summary>
    /// <remarks>
    /// Read back rather than remembered: on X11 the window manager carries out a request, so the new
    /// state can take a few frames to arrive.
    /// </remarks>
    public bool IsMaximized => Alive && Native.AppWindowState(_app) == WindowState.Maximized;

    /// <summary>True when the window is fullscreen, as the system reports it now (F11 is two calls).</summary>
    /// <remarks>
    /// Read back rather than remembered: on Linux the window manager carries out a request, so
    /// the new state can take a few frames to arrive.
    /// </remarks>
    public bool IsFullscreen => Alive && Native.AppWindowState(_app) == WindowState.Fullscreen;

    /// <summary>Retitles the window. Safe to call from a frame.</summary>
    public void SetTitle(string title)
    {
        ArgumentNullException.ThrowIfNull(title);
        if (Alive)
        {
            Native.AppSetTitle(_app, Utf8.Get(title));
        }
    }

    /// <summary>
    /// Resizes the window's content area in logical points (the same units as
    /// <see cref="CuiAppOptions.Width"/> and <see cref="CuiAppOptions.Height"/>).
    /// </summary>
    public void SetSize(int width, int height)
    {
        if (Alive)
        {
            Native.AppSetSize(_app, width, height);
        }
    }

    /// <summary>
    /// Moves the window so the top-left corner of its content is at <paramref name="x"/>,
    /// <paramref name="y"/> in the desktop coordinates of <see cref="WindowPlacement"/>. Nothing
    /// happens where windows cannot place themselves (Wayland).
    /// </summary>
    public void SetPosition(int x, int y)
    {
        if (Alive)
        {
            Native.AppSetPosition(_app, x, y);
        }
    }

    /// <summary>
    /// Centers the window's content in the work area of <paramref name="monitor"/>, or of
    /// <see cref="Monitor"/> when null. Does nothing when no display is known, the window is gone,
    /// or the work area has no size.
    /// </summary>
    /// <remarks>
    /// The content size and the work area are both in physical pixels, matching
    /// <see cref="SetPosition"/>. Passing a monitor works wherever windows can place themselves,
    /// even where <see cref="Monitors"/> does not answer.
    /// </remarks>
    public void Center(MonitorInfo? monitor = null)
    {
        MonitorInfo? screen = monitor ?? Monitor;
        if (screen is null)
        {
            return;
        }

        (int width, int height) = PixelSize;
        ScreenRectangle work = screen.WorkArea;
        if (width <= 0 || height <= 0 || work.Width <= 0 || work.Height <= 0)
        {
            return;
        }

        SetPosition(
            work.X + (work.Width - width) / 2,
            work.Y + (work.Height - height) / 2);
    }

    /// <summary>
    /// Reads the window's normal size and position, and whether it is (or comes back) maximized,
    /// even while it is maximized or minimized — what an app saves when it closes and hands back as
    /// <see cref="CuiAppOptions.Placement"/>. False when the window is gone.
    /// </summary>
    public bool TryGetPlacement(out WindowPlacement placement)
    {
        if (Alive)
        {
            NativeWindowPlacement raw = default;
            if (Native.AppPlacement(_app, ref raw) != 0)
            {
                placement = WindowPlacement.FromNative(raw);
                return true;
            }
        }

        placement = default;
        return false;
    }

    /// <summary>
    /// Starts or stops following the OS light/dark setting, for a theme switcher with Light, Dark
    /// and System. Starting applies the OS setting at once where the platform reports one; stopping
    /// keeps the current theme so a <see cref="Ui.Theme"/> change after it lasts.
    /// </summary>
    public void SetFollowSystemTheme(bool follow)
    {
        if (Alive)
        {
            Native.AppFollowSystemTheme(_app, (byte)(follow ? 1 : 0));
        }
    }

    /// <summary>
    /// Switches the backdrop on the window thread. Returns true when the requested role is in use
    /// or applied immediately. On Windows with DirectComposition, always-on blur requested before
    /// the window has visibly presented returns false while the request is pending: check
    /// <see cref="Backdrop"/> after presenting. A new valid request replaces a pending one.
    /// </summary>
    /// <remarks>
    /// Read <see cref="Backdrop"/> to see the applied role after a fallback. A window created with
    /// <see cref="CuiAppOptions.Backdrop"/> set to <see cref="Backdrop.None"/> uses the legacy
    /// layered path for <see cref="Backdrop.Translucent"/> and <see cref="Backdrop.BlurAlways"/>
    /// unless <see cref="CuiAppOptions.RuntimeBackdropSwitching"/> was set before creation.
    /// </remarks>
    public bool SetBackdrop(Backdrop backdrop) => Alive && Native.AppSetBackdrop(_app, backdrop) != 0;

    /// <summary>The applied backdrop, or <see cref="Backdrop.None"/> if the window is gone.</summary>
    public Backdrop Backdrop => !Alive ? Backdrop.None : Native.AppBackdrop(_app);

    /// <summary>
    /// Backdrop opacity for the current or next translucent backdrop, from 0 (transparent)
    /// to 255 (opaque). Read or set on the window thread.
    /// </summary>
    public byte BackdropOpacity
    {
        get => !Alive ? (byte)255 : Native.AppBackdropOpacity(_app);
        set => SetBackdropOpacity(value);
    }

    /// <summary>
    /// Sets backdrop opacity for the current or next translucent backdrop, from 0 (transparent)
    /// to 255 (opaque). Call on the window thread.
    /// </summary>
    public void SetBackdropOpacity(byte opacity)
    {
        if (Alive)
        {
            Native.AppSetBackdropOpacity(_app, opacity);
        }
    }

    /// <summary>
    /// Switches between the system caption and the app-drawn title bar on the window thread, on the
    /// platforms that keep the window while doing it. Returns true when the requested kind of
    /// caption is in use; a layered window (no system caption to return to) refuses.
    /// </summary>
    /// <remarks>
    /// The app must draw its own title bar for the caption to be draggable; the frame keeps its
    /// outer size and state either way.
    /// </remarks>
    public bool SetCustomTitleBar(bool custom)
    {
        if (!Alive || Native.AppSetCustomTitleBar(_app, (byte)(custom ? 1 : 0)) == 0)
        {
            return false;
        }

        CaptionChanged?.Invoke(custom);
        return true;
    }

    /// <summary>The caption in use: true when the app draws the title bar.</summary>
    public bool CustomTitleBar => Alive && Native.AppCustomTitleBar(_app) != 0;

    /// <summary>Minimizes the window, to the taskbar or the dock. Nothing happens where the window
    /// manager does not support it.</summary>
    public void Minimize()
    {
        if (Alive)
        {
            Native.AppMinimize(_app);
        }
    }

    /// <summary>Maximizes the window, or restores it when it is already maximized.</summary>
    /// <remarks>A fixed-size window has no maximized state, so this does nothing for one.</remarks>
    public void ToggleMaximize()
    {
        if (!Alive)
        {
            return;
        }

        if (Native.AppWindowState(_app) == WindowState.Maximized)
        {
            Native.AppRestore(_app);
        }
        else
        {
            Native.AppMaximize(_app);
        }
    }

    /// <summary>
    /// Fills the window's display with its content, without title bar, border or taskbar. Calling
    /// it again changes nothing, and a fixed-size window can still go fullscreen.
    /// </summary>
    /// <remarks>
    /// Nothing happens in the browser, on phones, or on X11 without a window manager advertising
    /// <c>_NET_WM_STATE_FULLSCREEN</c>. <see cref="Restore"/> goes back.
    /// </remarks>
    public void Fullscreen()
    {
        if (Alive)
        {
            Native.AppFullscreen(_app);
        }
    }

    /// <summary>
    /// Undoes a maximize, a minimize or a fullscreen: a fullscreen window gets back the size, place
    /// and maximized state it had.
    /// </summary>
    public void Restore()
    {
        if (Alive)
        {
            Native.AppRestore(_app);
        }
    }

    /// <summary>
    /// Sets how many threads the software renderer draws this window with: 1 draws on the window
    /// thread alone, and values outside 1 to 32 are clamped. Does nothing when OpenGL or a GPU API
    /// draws. Call on the window thread.
    /// </summary>
    public void SetSoftwareThreads(int threads)
    {
        if (Alive)
        {
            Native.AppSetSwThreads(_app, threads);
        }
    }

    /// <summary>Requests a close at the next frame boundary, honoring <see cref="CuiAppOptions.Closing"/>.</summary>
    /// <remarks>May be called from another thread. It does not dispose the window or bypass a veto.</remarks>
    public void RequestClose()
    {
        if (!_alive)
        {
            return;
        }

        Interlocked.Exchange(ref _closeRequested, 1);
        Wake?.Wake();
    }

    /// <summary>
    /// What <see cref="PickFile"/> uses. Null means the OS's own dialog through CUI; a test sets a
    /// provider here (or on <see cref="CuiAppOptions.FileDialog"/>) and the picker flow runs with no
    /// display and no dialog in the way.
    /// </summary>
    public IFileDialogProvider? FileDialog { get; set; }

    /// <summary>
    /// Shows the OS's file, folder or save dialog and reports what the user did. The default dialog
    /// must be called on the window thread (STA or MTA on Windows). It blocks until the user answers,
    /// so call it from a click, not from work that has to keep drawing.
    /// </summary>
    /// <example><code>
    /// var pick = window.PickFile(new FileDialogOpts { Kind = FileDialogKind.Open, Filter = "eth;csv", FilterName = "Data" });
    /// if (pick.Picked) Load(pick.Path);
    /// else if (pick.Error is { } why) Console.Error.WriteLine(why);
    /// </code></example>
    public FilePickResult PickFile(FileDialogOpts options) =>
        (FileDialog ?? NativeFileDialogProvider.Instance).Pick(this, options);

    /// <summary>Opens an https: URL in the user's browser. False when the OS refused it.</summary>
    public static bool OpenUrl(string url)
    {
        ArgumentException.ThrowIfNullOrEmpty(url);
        return Native.AppOpenUrl(Utf8.Get(url)) != 0;
    }

    // A caller may request close from a watchdog or pipe thread. Only the frame thread
    // consumes the request and calls CUI; a stopped wake never dereferences a freed app.
    internal bool TakeCloseRequest() => Interlocked.Exchange(ref _closeRequested, 0) != 0;

    /// <summary>The <c>cui_app*</c> the native calls need.</summary>
    internal nint App => _app;

    /// <summary>Stops handing the window out; the loop that owns it is ending.</summary>
    internal void Release()
    {
        _alive = false;
        _app = 0;
    }
}
