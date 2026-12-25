using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CuiSharp.Hosting;
using CuiSharp.Interop;

namespace CuiSharp;

/// <summary>Everything <see cref="CuiApp"/> needs to create a window. All optional.</summary>
public sealed record CuiAppOptions
{
    /// <summary>Window title. Default <c>"CUI"</c>.</summary>
    public string Title { get; set; } = "CUI";

    /// <summary>Logical width in points. Default 1080.</summary>
    public int Width { get; set; } = 1080;

    /// <summary>Logical height in points. Default 720.</summary>
    public int Height { get; set; } = 720;

    /// <summary>Smallest the user can resize to. Default 360 x 280.</summary>
    public int MinWidth { get; set; } = 360;

    /// <summary>Smallest the user can resize to. Default 360 x 280.</summary>
    public int MinHeight { get; set; } = 280;

    /// <summary>Not resizable.</summary>
    public bool FixedSize { get; set; }

    /// <summary>Draw every frame even when idle (games, video). Off by default: an idle app uses no CPU.</summary>
    public bool Continuous { get; set; }

    /// <summary>Skip vsync.</summary>
    public bool NoVsync { get; set; }

    /// <summary>Create the window hidden, for tests and screenshot runs.</summary>
    public bool Hidden { get; set; }

    /// <summary>OpenGL with a software fallback, or force one. Default <see cref="Renderer.Auto"/>.</summary>
    public Renderer Renderer { get; set; }

    /// <summary>Initial theme.</summary>
    public Theme Theme { get; set; } = Theme.Light;

    /// <summary>Initial accent color.</summary>
    public Accent Accent { get; set; } = Accent.Neutral;

    /// <summary>Use the OS light/dark setting where available.</summary>
    public bool FollowSystemTheme { get; set; }

    /// <summary>
    /// Load the CJK font the system has (Microsoft YaHei on Windows, PingFang on macOS,
    /// Noto Sans CJK on Linux) and make it a fallback of the text roles, so Chinese, Japanese
    /// and Korean text draws without <c>ui.UseSystemFontFallbacks()</c> probing per script.
    /// Off by default: the face takes 17 to 20 MB and reading it adds up to about 10 ms to
    /// startup, which an app without CJK text should not pay. When the system has none, nothing
    /// is loaded. A headless run (<see cref="Hosting.HeadlessLoop"/>) honours it the same way, so
    /// a screenshot a tool takes shows the glyphs the window would.
    /// </summary>
    public bool LoadSystemCjk { get; set; }

    /// <summary>
    /// Where to open, for an app that reopens where it was closed: the normal size and position from
    /// <see cref="CuiWindow.TryGetPlacement"/>, and whether the window was maximized. Positive saved
    /// dimensions replace <see cref="Width"/> and <see cref="Height"/>, subject to the minimum size.
    /// </summary>
    public WindowPlacement? Placement { get; set; }

    /// <summary>
    /// On Windows, removes the system caption. Draw <see cref="Ui.TitleBar(UiText)"/> or compose
    /// it with <see cref="Ui.TitleBarDragRegion"/> and <see cref="Ui.TitleBarButton"/> each frame.
    /// Off by default; ignored off Windows and in headless mode.
    /// </summary>
    public bool CustomTitleBar { get; set; }

    /// <summary>
    /// Open fullscreen, with no title bar, border or taskbar. <see cref="Width"/> and
    /// <see cref="Height"/>, or <see cref="Placement"/>, are what <see cref="CuiApp.Restore"/> goes
    /// back to. Off by default. Applied when shown, so it has no effect with <see cref="Hidden"/>.
    /// Nothing happens in the browser, on phones or in a headless run.
    /// </summary>
    public bool Fullscreen { get; set; }

    /// <summary>
    /// The material behind the window, requested before it is shown. <see cref="CuiWindow.Backdrop"/>
    /// reports the applied role, which can differ from the request. On Windows 11 22H2+ the software
    /// composition path keeps the native border, shadow and caption across every role; on the legacy
    /// layered fallback, <see cref="Backdrop.Translucent"/> and <see cref="Backdrop.BlurAlways"/>
    /// have no system caption, so set <see cref="CustomTitleBar"/> and draw <see cref="Ui.TitleBar(UiText)"/>
    /// for a title bar there. An app that starts on <see cref="Backdrop.None"/> and changes the
    /// backdrop later sets <see cref="RuntimeBackdropSwitching"/>.
    /// </summary>
    public Backdrop Backdrop { get; set; } = Backdrop.None;

    /// <summary>
    /// Keep the window ready to change <see cref="Backdrop"/> while it is open. Only matters when
    /// opening with <see cref="Backdrop.None"/>: a window that starts with a material is already
    /// ready. This keeps the native border, shadow and caption when switching to
    /// <see cref="Backdrop.Translucent"/> or <see cref="Backdrop.BlurAlways"/>, and costs a few MB
    /// for the life of the window. Without it, those roles still switch through the legacy layered
    /// path but lose the system caption. Creation-time only.
    /// </summary>
    public bool RuntimeBackdropSwitching { get; set; }

    /// <summary>
    /// How much of the desktop shows through a <see cref="Backdrop.Translucent"/> background: 0 is fully
    /// transparent, 255 fully opaque (the default). This value is also kept when opening with another
    /// role, for a later switch to translucency. It never fades the controls.
    /// </summary>
    public byte BackdropOpacity { get; set; } = 255;

    /// <summary>
    /// What <see cref="CuiWindow.PickFile"/> uses. Null asks the OS through CUI; a test supplies one
    /// so a picker flow runs with no display.
    /// </summary>
    public IFileDialogProvider? FileDialog { get; set; }

    /// <summary>
    /// Called once the window exists and before the first frame is drawn, with
    /// <see cref="CuiApp.Create"/> as well as <see cref="CuiApp.Run(CuiAppOptions, DrawFn)"/>, on
    /// every backend. Not called for a headless run. Off Windows the window has no handle to hand
    /// out (<see cref="CuiWindow.NativeWindow"/> is 0) but its state calls still answer.
    /// </summary>
    public Action<CuiWindow>? WindowCreated { get; set; }

    /// <summary>
    /// Called when the window is asked to close — its caption's close button, Alt+F4, the taskbar,
    /// or <see cref="CuiWindow.RequestClose"/> — while the <see cref="CuiWindow"/> can still be read.
    /// Return false to keep the window open, for example to ask about unsaved work.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Windows only, because the close request is a message the framework only sees through the same
    /// window-procedure hook it uses for resizing. It is not called for <see cref="CuiApp.Quit"/>:
    /// the app decides that one itself.
    /// </para>
    /// <para>
    /// CUI's own title-bar close button asks CUI to quit rather than sending a close request, so it
    /// skips this hook. An app with a veto to offer calls <see cref="CuiWindow.RequestClose"/> from
    /// its own close button instead.
    /// </para>
    /// </remarks>
    public Func<CuiWindow, bool>? Closing { get; set; }

    /// <summary>
    /// Called once the window is gone, with the normal size and place it closed with — the value
    /// <see cref="Hosting.WindowPlacementStore"/> saves — or null when there was no window at all
    /// (a headless run).
    /// </summary>
    /// <remarks>
    /// Runs on the frame thread and at most once per run. The window is already being destroyed, so
    /// write the value down here and leave the UI alone: nothing can be drawn and CUI is finishing
    /// its own teardown.
    /// </remarks>
    public Action<WindowPlacement?>? Closed { get; set; }

    /// <summary>
    /// Let a tool on the same machine drive this window while a human watches it
    /// (<see cref="Hosting.LiveSession"/>). Off by default and never automatic: an app is only
    /// driven when it says so here, or with <c>CUISHARP_LIVE=1</c> / <c>--live</c>.
    /// </summary>
    public bool LiveAttach { get; set; }
}

/// <summary>
/// A native window, its message loop and a renderer, owned by CUI.
/// <para>
/// <see cref="Run(CuiAppOptions, DrawFn)"/> does not run a loop of its own: it registers the draw
/// callback with CUI and lets the native loop call it. That is what keeps the frame alive while the
/// user drags a window edge — the OS runs a modal loop of its own there, so a managed
/// <c>while</c> loop would stop painting mid-drag and the layout would go stale. See
/// <c>docs/ARCHITECTURE.md</c>, "Frame model".
/// </para>
/// </summary>
public sealed unsafe class CuiApp : IDisposable
{
    private nint _handle;
    private readonly CuiWindow _window;
    private Theme _theme;
    private Accent _accent;
    private bool _themeDirty;
    private bool _accentDirty;
    private bool _inFrame;
    private readonly nint _ctx;
    private readonly UiFrameState _frame = new();
    private readonly WindowLifecycle _lifecycle;
    private UiFrameState.DrawScope _drawScope;

    private CuiApp(nint handle, CuiAppOptions options)
    {
        _handle = handle;
        _window = new CuiWindow(handle);
        _ctx = Native.AppUi(handle);
        _theme = options.Theme;
        _accent = options.Accent;
        _lifecycle = new WindowLifecycle(options, () => _window);
    }

    /// <summary>A fresh stack-only drawing context for this window's current frame.</summary>
    public Ui Ui
    {
        get
        {
            ObjectDisposedException.ThrowIf(_handle == 0, this);
            return new Ui(_ctx, _frame);
        }
    }

    /// <summary>The OS window: HWND on Windows, NSWindow* on macOS, X11 Window or Wayland wl_surface* on Linux.</summary>
    public nint NativeWindow => _window.NativeWindow;

    /// <inheritdoc cref="CuiWindow.NativeDisplay"/>
    public nint NativeDisplay => _window.NativeDisplay;

    /// <summary>True when the OpenGL context could not be created and CUI fell back to its software rasterizer.</summary>
    public bool IsSoftwareRenderer => _window.IsSoftwareRenderer;

    /// <summary>The active backend: "win32", "cocoa", "x11", "sdl2" or "glfw".</summary>
    public string Backend => _window.Backend;

    /// <summary>The same window, for code that takes one: branding, logging, OS queries.</summary>
    public CuiWindow Window => _window;

    /// <summary>Queues a theme change for the next <see cref="Frame"/>.</summary>
    public void SetTheme(Theme theme) { _theme = theme; _themeDirty = true; }

    /// <summary>Queues an accent change for the next <see cref="Frame"/>.</summary>
    public void SetAccent(Accent accent) { _accent = accent; _accentDirty = true; }

    /// <summary>
    /// Starts or stops following the OS light/dark setting. Starting supersedes a pending
    /// <see cref="SetTheme"/> call, without changing the accent. To select Light or Dark manually,
    /// stop following the system before calling <see cref="SetTheme"/>.
    /// </summary>
    public void SetFollowSystemTheme(bool follow)
    {
        if (follow)
        {
            _themeDirty = false;
        }

        _window.SetFollowSystemTheme(follow);
    }

    /// <inheritdoc cref="CuiWindow.SetBackdrop"/>
    public bool SetBackdrop(Backdrop backdrop) => _window.SetBackdrop(backdrop);

    /// <inheritdoc cref="CuiWindow.Backdrop"/>
    public Backdrop Backdrop => _window.Backdrop;

    /// <inheritdoc cref="CuiWindow.BackdropOpacity"/>
    public byte BackdropOpacity
    {
        get => _window.BackdropOpacity;
        set => _window.BackdropOpacity = value;
    }

    /// <inheritdoc cref="CuiWindow.SetBackdropOpacity"/>
    public void SetBackdropOpacity(byte opacity) => _window.SetBackdropOpacity(opacity);

    /// <inheritdoc cref="CuiWindow.SetCustomTitleBar"/>
    public bool SetCustomTitleBar(bool custom) => _window.SetCustomTitleBar(custom);

    /// <inheritdoc cref="CuiWindow.CustomTitleBar"/>
    public bool CustomTitleBar => _window.CustomTitleBar;

    /// <summary>
    /// Resizes this window's content area in logical points (the same units as
    /// <see cref="CuiAppOptions.Width"/> and <see cref="CuiAppOptions.Height"/>).
    /// </summary>
    public void SetSize(int width, int height) => _window.SetSize(width, height);

    /// <summary>
    /// Moves this window so the top-left corner of its content is at <paramref name="x"/>,
    /// <paramref name="y"/> in the desktop coordinates of <see cref="WindowPlacement"/>.
    /// </summary>
    public void SetPosition(int x, int y) => _window.SetPosition(x, y);

    /// <summary>
    /// Reads this window's normal size and position, and whether it is (or comes back) maximized,
    /// for <see cref="CuiAppOptions.Placement"/>. False after the window is disposed.
    /// </summary>
    public bool TryGetPlacement(out WindowPlacement placement) => _window.TryGetPlacement(out placement);

    // DirectComposition is a creation-time choice, so a window that may change its backdrop has to
    // opt in before it exists.
    private static bool WantsComposition(CuiAppOptions options) =>
        options.Backdrop != Backdrop.None || options.RuntimeBackdropSwitching;

    /// <summary>Creates the window. Returns null when the platform backend fails.</summary>
    public static CuiApp? Create(CuiAppOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        NativeAppDesc desc = Describe(options, out NativeWindowPlacement placement);
        if (options.Placement.HasValue)
        {
            desc.Placement = (nint)(&placement);
        }

        bool compose = WantsComposition(options);
        nint handle;
        try
        {
            if (compose)
            {
                handle = Native.AppCreateWithBackdrop(in desc, options.Backdrop, options.BackdropOpacity);
            }
            else
            {
                handle = Native.AppCreate(in desc);
            }
        }
        catch (Exception error) when (error is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            throw CuiSharpNativeException.From(error);
        }

        if (handle == 0)
        {
            return null;
        }

        if (!compose)
        {
            // The plain entry point stores opacity 0; a later switch to Translucent still needs
            // the app's value.
            Native.AppSetBackdropOpacity(handle, options.BackdropOpacity);
        }

        CuiApp app = new(handle, options);
        app._frame.Window = app.Window;
        app._frame.HasCustomTitleBar = desc.CustomTitleBar != 0;
        app._frame.CaptionFixedSize = desc.FixedSize != 0;
        if (app._frame.HasCustomTitleBar)
        {
            app._frame.CaptionWindow = app.Window;
        }

        app.Window.CaptionChanged = custom =>
        {
            app._frame.HasCustomTitleBar = custom;
            app._frame.CaptionWindow = custom ? app.Window : null;
        };
        app.Window.FileDialog = options.FileDialog;
        LiveResize.Install(app.NativeWindow, options.NoVsync, app._frame, app._lifecycle);
        WindowIcon.Install(app.NativeWindow);
        HotReloadWake.Attach(app.NativeWindow);
        if (OperatingSystem.IsWindows())
        {
            app._frame.WakeWindow = app.NativeWindow;
        }

        options.WindowCreated?.Invoke(app.Window);
        return app;
    }

    /// <summary>
    /// Presents the previous frame, waits for input or an animation, then
    /// begins a new one. Returns false once the window is closed.
    /// </summary>
    public bool Frame()
    {
        if (_handle == 0)
        {
            return false;
        }

        // Schedule what the caller's last draw asked for before entering the native wait.
        if (_inFrame)
        {
            _drawScope.Dispose();
            _inFrame = false;
        }

        if (_themeDirty)
        {
            Native.SetTheme(_ctx, _theme);
            _themeDirty = false;
        }
        if (_accentDirty)
        {
            Native.SetAccent(_ctx, _accent);
            _accentDirty = false;
        }

        // cui_app_frame presents the frame drawn last time, which runs the
        // deferred canvas paint callbacks. Only then is it safe to drop them.
        bool alive;
        using (_frame.EnterPaint())
        {
            _frame.ComposedTitleBar?.FinishFrame(_ctx);
            alive = Native.AppFrame(_handle) != 0;
        }
        _frame.Reset();

        // The frame that just presented is over: a changed name table reaches the next one, and a
        // block it may still have been reading is freed here.
        _frame.SyncLocalization(_ctx);

        // Everything the last frame copied for argument strings is dead now.
        Utf8.BeginFrame();

        // The next frame begins here, so work that finished meanwhile is applied before the
        // caller draws it.
        if (alive)
        {
            _drawScope = _frame.EnterDraw(_ctx, window: true);
            _inFrame = true;
        }
        else
        {
            _frame.CloseWork();
        }

        return alive;
    }

    /// <summary>Asks the loop to stop after the current frame.</summary>
    public void Quit()
    {
        if (_handle != 0)
        {
            Native.AppQuit(_handle);
        }
    }

    /// <summary>True when this window is maximized.</summary>
    public bool IsMaximized => _window.IsMaximized;

    /// <summary>Minimizes this window, to the taskbar or the dock.</summary>
    public void Minimize() => _window.Minimize();

    /// <summary>Maximizes this window, or restores it when it is already maximized.</summary>
    public void ToggleMaximize() => _window.ToggleMaximize();

    /// <summary>True when this window is fullscreen, as the system reports it now.</summary>
    public bool IsFullscreen => _window.IsFullscreen;

    /// <summary>Fills the window's display with its content, without title bar, border or taskbar.</summary>
    public void Fullscreen() => _window.Fullscreen();

    /// <summary>Undoes a maximize, a minimize or a fullscreen.</summary>
    public void Restore() => _window.Restore();

    /// <inheritdoc cref="CuiWindow.SetSoftwareThreads"/>
    public void SetSoftwareThreads(int threads) => _window.SetSoftwareThreads(threads);

    /// <summary>Closes this window, exactly as its own close button would.</summary>
    public void RequestClose() => _window.RequestClose();

    /// <summary>Renders the current UI into an RGBA buffer sized in physical pixels.</summary>
    /// <returns>False if no frame is available or the buffer is too small.</returns>
    /// <exception cref="InvalidOperationException">A style override is still open.</exception>
    public bool Screenshot(byte[] rgba, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(rgba);
        if (_handle == 0 || width <= 0 || height <= 0 || (long)width * height > rgba.LongLength / 4)
        {
            return false;
        }

        // CUI checks the last completed frame before painting the current one. On the first
        // frame or after a resize, that check can accept a buffer smaller than what it writes.
        if (_inFrame)
        {
            NativeVec2 viewport = Native.ViewportSize(_ctx);
            float scale = Native.DpiScale(_ctx);
            int frameWidth = (int)(viewport.X * scale + 0.5f);
            int frameHeight = (int)(viewport.Y * scale + 0.5f);
            if (frameWidth <= 0 || frameHeight <= 0 || width < frameWidth || height < frameHeight)
            {
                return false;
            }
        }
        else
        {
            NativeDrawData* draw = (NativeDrawData*)Native.GetDrawData(_ctx);
            if (draw == null || draw->WidthPx <= 0 || draw->HeightPx <= 0)
            {
                return false;
            }
        }

        if (_frame.HasStyleOverride)
        {
            throw new InvalidOperationException("close the OverrideStyle scope before capturing a screenshot");
        }

        using UiFrameState.PaintScope paint = _frame.EnterPaint();
        _frame.ComposedTitleBar?.FinishFrame(_ctx);
        fixed (byte* p = rgba)
        {
            return Native.AppScreenshot(_handle, (nint)p, width, height) != 0;
        }
    }

    /// <summary>
    /// Creates a window with default <see cref="CuiAppOptions"/> and calls <paramref name="draw"/>
    /// once per frame until the window closes.
    /// </summary>
    public static int Run(DrawFn draw) => Run(new CuiAppOptions(), draw, args: null);

    /// <summary>
    /// Creates a window and calls <paramref name="draw"/> once per frame until
    /// the window closes. No XAML, data binding or synchronization context.
    /// </summary>
    /// <example>
    /// <code>
    /// CuiApp.Run(new CuiAppOptions { Title = "Hello", Width = 420, Height = 300 }, ui =&gt;
    /// {
    ///     using (ui.Column(new Box { Pad = 32, Gap = 16 }))
    ///     {
    ///         ui.Heading("Hello, CUI", 2);
    ///         if (ui.Button("Click me", new ButtonOpts { Variant = ButtonVariant.Primary })) clicks++;
    ///     }
    /// });
    /// </code>
    /// </example>
    public static int Run(CuiAppOptions options, DrawFn draw) => Run(options, draw, args: null);

    /// <summary>
    /// Runs a root <see cref="Component"/> in a window using <see cref="Component.Title"/> as the
    /// default window title, without requiring a dependency injection container.
    /// </summary>
    public static int Run(Component root)
    {
        ArgumentNullException.ThrowIfNull(root);
        return Run(new CuiAppOptions { Title = root.Title }, root, args: null);
    }

    /// <summary>
    /// Runs a root <see cref="Component"/> in a window with its error boundary,
    /// <see cref="FrameStats"/> and <see cref="Component.WantsFrames"/> contract, without requiring
    /// a dependency injection container.
    /// </summary>
    public static int Run(CuiAppOptions options, Component root) => Run(options, root, args: null);

    /// <summary>
    /// Runs a root <see cref="Component"/> with explicit command-line arguments.
    /// </summary>
    internal static int Run(CuiAppOptions options, Component root, string[]? args)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(root);

        try
        {
            return Run(options, ui => HostComponent(root, ui), args);
        }
        finally
        {
            FrameTrace.Close();
        }
    }

    // One frame of a root component: draw the tree, record what it cost. The frame boundary —
    // applying finished work and keeping the loop awake — belongs to RunThunk.
    private static void HostComponent(Component root, Ui ui)
    {
        long allocated = FrameStats.Begin();

        root.Render(ui);

        FrameStats.End(allocated, ui.FrameState.IsLive);

        FrameTrace.Frame();
    }

    /// <summary>
    /// <see cref="Run(CuiAppOptions, DrawFn)"/>, told the arguments the app itself was started
    /// with — a host that parsed its own command line does not have to rely on the process's.
    /// </summary>
    internal static int Run(CuiAppOptions options, DrawFn draw, string[]? args)
    {
        ArgumentNullException.ThrowIfNull(draw);

        // Headless: `CUISHARP_HEADLESS=1` or `--headless` answers commands on the standard
        // streams instead of opening a window, so `dotnet cui` drives any app unmodified. This
        // is the only place that decides it, and the draw callback is the whole app — for a
        // hosted one it is the host's frame, so a tool sees the same lifecycle a window does.
        if (Features.Headless && Hosting.HeadlessLoop.Requested(args))
        {
            return Hosting.HeadlessLoop.Run(draw, options);
        }

        // CUI owns the loop here on purpose. `cui_app_run` registers a frame
        // callback, and that is the callback the OS-driven resize loop invokes:
        // while the user drags a window border, Windows runs a modal message loop
        // and our managed loop never gets a turn. Without a frame callback CUI can
        // only re-present the previous frame, so the layout stays stale until the
        // drag ends. The loop-style `Create`/`Frame` pair cannot do this: it is
        // the caller's loop that is blocked, so the plan's rule is that a real
        // window runs through Run.
        RunState state = new(options, draw);
        // Keep the opt-in branch inside the feature gate, rather than storing the gate in a
        // local: AOT's dependency scanner must discard the entire IPC construction path.
        if (Features.Live)
        {
            if (options.LiveAttach || Hosting.LiveSession.Requested(args))
            {
                state.Live = new Hosting.LiveSession(options, state.Frame);
            }
        }

        GCHandle handle = GCHandle.Alloc(state);
        try
        {
            NativeAppDesc desc = Describe(options, out NativeWindowPlacement placement);
            if (options.Placement.HasValue)
            {
                desc.Placement = (nint)(&placement);
            }

            state.Frame.HasCustomTitleBar = desc.CustomTitleBar != 0;
            state.Frame.CaptionFixedSize = desc.FixedSize != 0;

            // Deferred canvas painters run inside CUI's paint phase, which happens
            // on this same thread but outside the callback, so the painting state
            // has to cover the whole loop.
            using (state.Frame.EnterPaint())
            {
                try
                {
                    nint callback = (nint)(delegate* unmanaged[Cdecl]<nint, void*, void>)&RunThunk;
                    int code;
                    if (WantsComposition(options))
                    {
                        code = Native.AppRunWithBackdrop(in desc, options.Backdrop, options.BackdropOpacity,
                            callback, (nint)handle);
                    }
                    else
                    {
                        code = Native.AppRun(in desc, callback, (nint)handle);
                    }

                    if (code != 0)
                    {
                        throw new InvalidOperationException(
                            "cui_app_create returned null: the platform window could not be created. " +
                            "On Windows this means cui.dll is missing next to the executable; on a " +
                            "Linux host it usually means there is no display this library can open — " +
                            "CUI's library is built for one window backend, so the X11 one needs " +
                            "DISPLAY (an X server, or XWayland) and the Wayland one needs " +
                            "WAYLAND_DISPLAY. See skills/cui-dotnet/native-abi.md for CuiSharpBackend.");
                    }

                    return code;
                }
                catch (Exception error) when (error is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
                {
                    throw CuiSharpNativeException.From(error);
                }
            }
        }
        finally
        {
            state.Frame.CloseWork();
            if (Features.Live)
            {
                state.Live?.Dispose();
            }

            // The window is gone here on every backend, and on Windows the hook already ran Closed
            // before CUI freed the app. A backend without the hook, or a window CUI destroyed without
            // a message, announces the close here: there is no placement to read any more — the app
            // the window named is freed, and asking it crashed — so Closed gets the last one sampled
            // during a frame.
            if (state.Started)
            {
                state.Lifecycle?.Close(null);
            }

            // The window is gone now (cui_app_run destroyed it), so a reload must stop posting to it.
            HotReloadWake.Detach(state.WindowHandle);
            LiveResize.Uninstall(state.WindowHandle);
            state.Window?.Release();
            state.Frame.Release();
            handle.Free();
        }
    }

    /// <summary>Managed state behind one <see cref="Run(CuiAppOptions, DrawFn)"/> call.</summary>
    private sealed class RunState(CuiAppOptions options, DrawFn draw)
    {
        internal readonly CuiAppOptions Options = options;
        internal readonly DrawFn Draw = draw;
        internal readonly UiFrameState Frame = new();
        internal nint WindowHandle;
        internal CuiWindow? Window;
        internal Hosting.LiveSession? Live;

        /// <summary>
        /// The close hooks, created when the first frame proves the app has a window to close.
        /// </summary>
        internal WindowLifecycle? Lifecycle { get; private set; }

        /// <summary>True once a frame ran, so the app had a window and can be told it closed.</summary>
        internal bool Started;

        private bool _hooked;

        /// <summary>
        /// Publishes the window on the first frame. The app loop keeps its <c>cui_app*</c> private,
        /// so this is where it comes back: the window it made carries that pointer as its user data.
        /// </summary>
        internal void Hooking(nint ui)
        {
            if (_hooked)
            {
                return;
            }

            Lifecycle = new WindowLifecycle(Options, () => Window);

            if (!OperatingSystem.IsWindows())
            {
                // No window procedure to hook here, and so no handle to recover from one. CUI's own
                // accessors answer for the app that is running when they are handed no pointer, so
                // the window exists without one and the placement, title and state still round-trip
                // on every backend. A live session binds to that same current app.
                _hooked = true;
                Started = true;
                Window = new CuiWindow(0) { FileDialog = Options.FileDialog };
                Frame.Window = Window;
                if (!WantsComposition(Options))
                {
                    // The plain entry point stores opacity 0; a later translucent switch still
                    // needs the app's value. NULL means the app running this frame.
                    Native.AppSetBackdropOpacity(0, Options.BackdropOpacity);
                }

                Options.WindowCreated?.Invoke(Window);
                if (Features.Live)
                {
                    Live?.Bind(0, ui, 0);
                }

                return;
            }

            nint app = Win32.AppOf(Win32.FindCuiWindow());
            if (app == 0)
            {
                if (Features.Live && Live is not null)
                {
                    throw new InvalidOperationException("Live attach could not recover the native CUI window on the UI thread.");
                }

                return;
            }

            _hooked = true;
            WindowHandle = Native.AppNativeWindow(app);
            Started = true;
            Frame.WakeWindow = WindowHandle;
            Window = new CuiWindow(app) { FileDialog = Options.FileDialog };
            if (!WantsComposition(Options))
            {
                Window.SetBackdropOpacity(Options.BackdropOpacity);
            }

            Frame.Window = Window;
            if (Frame.HasCustomTitleBar)
            {
                Frame.CaptionWindow = Window;
            }

            Window.CaptionChanged = custom =>
            {
                Frame.HasCustomTitleBar = custom;
                Frame.CaptionWindow = custom ? Window : null;
            };
            LiveResize.Install(WindowHandle, Options.NoVsync, Frame, Lifecycle);
            WindowIcon.Install(WindowHandle);
            HotReloadWake.Attach(WindowHandle);
            Options.WindowCreated?.Invoke(Window);
            if (Features.Live)
            {
                Live?.Bind(app, ui, WindowHandle);
            }
        }
    }

    // The frame callback CUI calls for a normal frame and, during a window drag,
    // from the OS modal loop. It is the body of a frame, not the whole frame: CUI
    // began it already and will render it after we return. A frame-callback live session ends it
    // at the callback's tail so injected input reaches the next begin; CUI's later end is a no-op.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void RunThunk(nint ui, void* user)
    {
        RunState state = (RunState)GCHandle.FromIntPtr((nint)user).Target!;

        // The window exists before the first frame draws: hand it over, and make resizing fast.
        state.Hooking(ui);

        // A backend whose loop this framework cannot hook closes without telling us, so the last
        // placement read while the window answered is the one Closed receives there.
        state.Lifecycle?.Sample();

        // The previous frame has been presented by now, so its painters and the
        // arena that holds this frame's argument strings can be reused.
        state.Frame.Reset();
        Utf8.BeginFrame();
        state.Frame.SyncLocalization(ui);
        if (Features.Live)
        {
            state.Live?.EnterFrame();
        }

        try
        {
            using (state.Frame.EnterDraw(ui, window: true))
            {
                state.Draw(new Ui(ui, state.Frame));
            }

            state.Frame.ComposedTitleBar?.FinishFrame(ui);
        }
        finally
        {
            // A live capture is reading this frame's labels out of the arena the line above will
            // reset on the next callback, so its copies are taken now, before that happens.
            if (Features.Live)
            {
                state.Live?.SealFrame();
            }
        }

        // A frame just happened. A reload wakes the loop itself (HotReloadWake.UpdateApplication),
        // so this only matters on a platform that cannot be woken and has to poll instead.
        HotReloadWake.ForFrame(ui);

        // A live session on the frame-callback boundary has no message to be woken by: the frame
        // that just drew asks for the next one while a command still runs.
        if (Features.Live)
        {
            state.Live?.FrameDrew();
        }
    }

    private static NativeAppDesc Describe(CuiAppOptions options, out NativeWindowPlacement placement)
    {
        placement = options.Placement is { } saved ? saved.ToNative() : default;

        // A placement is the whole record: a saved normal size replaces the app's default, and CUI
        // raises it to MinWidth/MinHeight from there. Resolved here as well as natively so what this
        // framework hands over is already the size the window opens at.
        int width = options.Width;
        int height = options.Height;
        if (options.Placement is { } restore)
        {
            if (restore.Width > 0)
            {
                width = restore.Width;
            }

            if (restore.Height > 0)
            {
                height = restore.Height;
            }
        }

        return new NativeAppDesc
        {
            Title = Utf8.Get(options.Title),
            Width = width,
            Height = height,
            MinWidth = options.MinWidth,
            MinHeight = options.MinHeight,
            FixedSize = (byte)(options.FixedSize ? 1 : 0),
            Fullscreen = (byte)(options.Fullscreen ? 1 : 0),
            CustomTitleBar = (byte)(OperatingSystem.IsWindows() && options.CustomTitleBar ? 1 : 0),
            Continuous = (byte)(options.Continuous ? 1 : 0),
            NoVsync = (byte)(options.NoVsync ? 1 : 0),
            Hidden = (byte)(options.Hidden ? 1 : 0),
            Renderer = options.Renderer,
            Theme = options.Theme,
            Accent = options.Accent,
            FollowSystemTheme = (byte)(options.FollowSystemTheme ? 1 : 0),
            LoadSystemCjk = (byte)(options.LoadSystemCjk ? 1 : 0),
        };
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_handle == 0)
        {
            return;
        }

        _frame.CloseWork();
        if (_inFrame)
        {
            _drawScope.Dispose();
        }

        nint window = NativeWindow;

        // Read the placement while the window still answers, then let the lifecycle tell the app once.
        _lifecycle.CloseNow();
        HotReloadWake.Detach(window);
        LiveResize.Uninstall(window);
        _window.Release();
        Native.AppDestroy(_handle);
        _handle = 0;
        _inFrame = false;
        _frame.Reset();
        _frame.Release();
    }
}
