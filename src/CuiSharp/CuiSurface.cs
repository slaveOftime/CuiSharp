using CuiSharp.Hosting;
using CuiSharp.Interop;

namespace CuiSharp;

/// <summary>Pixel layout for <see cref="CuiSurface.Render"/>.</summary>
public enum PixelFormat
{
    /// <summary>Bytes R, G, B, A.</summary>
    Rgba = 0,

    /// <summary>Bytes B, G, R, A (Win32 DIBs, and what most framebuffers want).</summary>
    Bgra = 1,
}

/// <summary>Which rasterizer a surface uses to turn draw data into pixels.</summary>
public enum RendererKind
{
    /// <summary>Software rasterizer into a pixel buffer (CPU, works everywhere).</summary>
    Software = 0,

    /// <summary>GPU renderer (WebGL2 in the browser) consuming the surface's draw data.</summary>
    Gpu = 1,
}

/// <summary>
/// A CUI context with no window, rendered by the built-in software rasterizer or handed to a
/// GPU renderer as draw data (<see cref="CreateGpu(int, int, in NativeRendererIface, float, Theme, Accent, Direction)"/>).
/// <para>
/// This is the piece that makes UI code testable: the same <see cref="CuiApp"/>
/// draw callback can run here, produce real pixels, and be asserted on in a unit
/// test or a benchmark — no display, no GPU, no message loop.
/// </para>
/// <para>
/// Frames are driven explicitly, which also makes it a stable way to measure
/// build, layout and rasterization cost separately.
/// </para>
/// </summary>
/// <example>
/// <code>
/// using var surface = CuiSurface.Create(800, 600);
/// surface.BeginFrame();
/// using (surface.Ui.Column(new Box { Pad = 16 })) surface.Ui.Heading("Hi", 2);
/// surface.EndFrame();
/// byte[] pixels = new byte[surface.PixelWidth * surface.PixelHeight * 4];
/// surface.Render(pixels); // inspect RGBA bytes, or use CuiSharp.Testing to save a PNG
/// </code>
/// </example>
public sealed unsafe partial class CuiSurface : IDisposable
{
    private nint _sw;
    private nint _ctx;
    private int _width;
    private int _height;
    private float _scale;
    private readonly UiFrameState _frame = new();
    private readonly List<Exception> _faults = [];
    private bool _incremental;
    private bool _recordWidgets;
    private bool _disposed;
    private FrameStats.FrameStart _frameAllocated;
    private readonly FrameRecorder _recorder = new();

    private UiFrameState.DrawScope _drawScope;
    private FrameRecorder? _recorderBelow;

    private CuiSurface(nint sw, nint ctx, int width, int height, float scale, RendererKind kind)
    {
        _sw = sw;
        _ctx = ctx;
        _width = width;
        _height = height;
        _scale = scale;
        Kind = kind;
        _frame.Faults = _faults;
    }

    /// <summary>The native context, for the input surface this type also exposes.</summary>
    internal nint Handle
    {
        get
        {
            ObjectDisposedException.ThrowIf(_ctx == 0, this);
            _frame.VerifyAccess();
            return _ctx;
        }
    }

    /// <summary>
    /// Waits for an in-flight system-font search before a headless settle loop draws its next
    /// frame: <see cref="Hosting.HeadlessApp.Settle"/> advances simulated time without wall-clock
    /// pauses, so without this it would burn its frame budget before the pool finished probing.
    /// </summary>
    internal void WaitForSystemFonts() => _frame.SystemFontFallbacks?.Wait();

    /// <summary>A fresh stack-only drawing context for the current frame.</summary>
    public Ui Ui
    {
        get
        {
            ObjectDisposedException.ThrowIf(_ctx == 0, this);
            _frame.VerifyAccess();
            return new Ui(_ctx, _frame);
        }
    }

    /// <summary>Logical width in points.</summary>
    public int Width => _width;

    /// <summary>Logical height in points.</summary>
    public int Height => _height;

    /// <summary>Device pixels per point.</summary>
    public float Scale => _scale;

    /// <summary>Which rasterizer this surface uses.</summary>
    public RendererKind Kind { get; }

    /// <summary>Framebuffer width in pixels.</summary>
    /// <remarks>
    /// Rounded, not truncated, because that is how CUI computes <c>cui_draw_data.width_px</c>
    /// (<c>cui_core.c</c>: <c>vw * scale + 0.5f</c>). A renderer that sizes its target by
    /// truncating disagrees by a pixel on fractional display scales such as 1.5, and a scaler
    /// comparing the two would refuse every frame.
    /// </remarks>
    public int PixelWidth => (int)(_width * _scale + 0.5f);

    /// <summary>Framebuffer height in pixels.</summary>
    /// <remarks>Rounded like <see cref="PixelWidth"/>.</remarks>
    public int PixelHeight => (int)(_height * _scale + 0.5f);

    /// <summary>
    /// What the last frame this surface drew cost: the same numbers as <see cref="FrameStats"/>, but
    /// owned by this surface, so a test that draws more than one — or a run with tests in parallel —
    /// reads the frame it drew rather than whichever frame finished last.
    /// </summary>
    public FrameSample LastFrame { get; private set; }

    /// <summary>
    /// Whether the latest completed frame declared its app data complete with
    /// <see cref="Ui.MarkReady"/>.
    /// </summary>
    /// <remarks>
    /// Readiness belongs to the frame, not to the app: a frame that goes back to loading is not
    /// ready however ready its predecessor was, and this says nothing about the headless banner
    /// (which only proves the channel is open) or about an animation settling. While a frame is
    /// drawing — including in its deferred paint phase — this is still the previous completed
    /// frame's verdict; the frame being drawn publishes its own only once its paint is done.
    /// </remarks>
    public bool LastFrameReady => _frame.LastFrameReady;

    /// <summary>True when no background operation is running and no apply callback is queued for this surface.</summary>
    public bool IsIdle => _frame.Work?.IsIdle ?? true;

    /// <summary>
    /// The dispatcher that owns this surface's background work, once it has started some: what a
    /// tool asks about when its question is "what is this app doing".
    /// </summary>
    internal IFrameWork? Work => _frame.Work;

    /// <summary>
    /// Exceptions contained while drawing a component or applying a background result.
    /// A render test can check <c>Assert.Empty(surface.Faults)</c> even when the frame drew.
    /// </summary>
    public IReadOnlyList<Exception> Faults => _faults;

    /// <summary>Creates a software surface with the default reading direction.</summary>
    // Keep the pre-direction CLR signature; only the longer overload has optional parameters.
    public static CuiSurface Create(
        int width,
        int height,
        float scale,
        int threads,
        Theme theme,
        Accent accent,
        bool loadSystemCjk) => Create(width, height, scale, threads, theme, accent, loadSystemCjk, Direction.Inherit);

    /// <summary>Creates a windowless context backed by the software rasterizer.</summary>
    /// <remarks>
    /// <paramref name="theme"/> and <paramref name="accent"/> are the same two a window takes, so
    /// a frame drawn here looks like the frame the app draws in a window.
    /// <paramref name="loadSystemCjk"/> is the same opt-in as
    /// <see cref="CuiAppOptions.LoadSystemCjk"/>: it loads the system's CJK face (17 to 20 MB)
    /// as a text fallback when the context is made.
    /// <paramref name="direction"/> is the context's base reading direction, inherited by the
    /// whole tree; <see cref="Direction.Inherit"/> leaves the root left to right.
    /// </remarks>
    public static CuiSurface Create(
        int width,
        int height,
        float scale = 1f,
        int threads = 1,
        Theme theme = Theme.Light,
        Accent accent = Accent.Neutral,
        bool loadSystemCjk = false,
        Direction direction = Direction.Inherit)
    {
        ValidateViewport(width, height, scale);

        nint sw = Native.SwCreate();
        if (sw == 0)
        {
            throw new InvalidOperationException("cui_sw_create failed.");
        }

        Native.SwSetThreads(sw, threads);

        NativeCtxDesc desc = new()
        {
            Renderer = Native.SwIface(sw),
            Theme = theme,
            Accent = accent,
            LoadSystemCjk = (byte)(loadSystemCjk && !OperatingSystem.IsLinux() ? 1 : 0),
            Direction = direction,
        };

        nint ctx = Native.Create(in desc);
        if (ctx == 0)
        {
            Native.SwDestroy(sw);
            throw new InvalidOperationException("cui_create failed.");
        }

        CuiSurface surface = new(sw, ctx, width, height, scale, RendererKind.Software);
        try
        {
            Native.SetViewport(ctx, width, height, scale);
            if (loadSystemCjk && OperatingSystem.IsLinux())
            {
                SystemFonts.InitializeCjk(ctx);
            }

            return surface;
        }
        catch
        {
            surface.Dispose();
            throw;
        }
    }

    /// <summary>Creates a GPU surface with the default reading direction.</summary>
    public static CuiSurface CreateGpu(
        int width,
        int height,
        in NativeRendererIface textures,
        float scale,
        Theme theme,
        Accent accent) => CreateGpu(width, height, in textures, scale, theme, accent, Direction.Inherit);

    /// <summary>Creates a windowless context for a GPU renderer (WebGL2 in the browser).</summary>
    /// <remarks>
    /// No rasterizer runs inside the process: the surface produces <c>cui_draw_data</c> and the
    /// host draws it — a JS WebGL2 renderer reads <see cref="GetDrawData"/> straight out of wasm
    /// memory. <paramref name="textures"/> must supply the texture callbacks (create, update,
    /// destroy), because CUI uploads its font atlas through them on the first text it draws.
    /// <paramref name="direction"/> is the context's base reading direction, inherited by the
    /// whole tree; <see cref="Direction.Inherit"/> leaves the root left to right.
    /// The desktop GL renderer is a different path: use a window, not this method.
    /// </remarks>
    public static CuiSurface CreateGpu(
        int width,
        int height,
        in NativeRendererIface textures,
        float scale = 1f,
        Theme theme = Theme.Light,
        Accent accent = Accent.Neutral,
        Direction direction = Direction.Inherit)
    {
        ValidateViewport(width, height, scale);
        if (textures.TextureCreate == 0 || textures.TextureUpdate == 0 || textures.TextureDestroy == 0)
        {
            throw new ArgumentException(
                "a GPU surface needs texture create, update and destroy callbacks", nameof(textures));
        }

        NativeCtxDesc desc = new()
        {
            Renderer = textures,
            Theme = theme,
            Accent = accent,
            Direction = direction,
        };

        nint ctx = Native.Create(in desc);
        if (ctx == 0)
        {
            throw new InvalidOperationException("cui_create failed.");
        }

        Native.SetViewport(ctx, width, height, scale);
        return new CuiSurface(0, ctx, width, height, scale, RendererKind.Gpu);
    }

    /// <summary>Replaces the native platform hooks for this windowless context.</summary>
    /// <remarks>
    /// Call between frames on the owning thread. CUI copies the table, but the host must keep its
    /// unmanaged callbacks and user data valid until replacement or disposal. Use <c>default</c>
    /// to clear the hooks. Callback ABIs must match the C header for the target platform.
    /// </remarks>
    public void SetPlatform(in NativePlatformIface platform)
    {
        ObjectDisposedException.ThrowIf(_ctx == 0, this);
        _frame.VerifyAccess();
        Native.SetPlatform(_ctx, in platform);
    }

    /// <summary>Starts a frame. Call <see cref="EndFrame"/> when the UI is built.</summary>
    /// <remarks>
    /// <see cref="EndFrame"/> runs layout and paint, so by the time the next
    /// frame starts the previous one's deferred canvas callbacks and arena
    /// strings are dead. Resetting both here is what keeps a headless loop from
    /// growing: without it the painter list and the arena would grow per frame.
    /// </remarks>
    public void BeginFrame(float deltaSeconds = 1f / 60f)
    {
        ObjectDisposedException.ThrowIf(_ctx == 0, this);
        _frame.VerifyAccess();
        if (!float.IsFinite(deltaSeconds) || deltaSeconds <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(deltaSeconds));
        }

        _drawScope.Dispose();
        _drawScope = default;
        _frame.Reset();
        Utf8.BeginFrame();

        // A name table published or edited since the last frame is handed to CUI before this
        // frame draws, and blocks the frame just presented could still read are freed here.
        _frame.SyncLocalization(_ctx);

        _recorderBelow = WidgetRecorder.BeginFrame(_recorder);

        Native.SetViewport(_ctx, _width, _height, _scale);
        Native.BeginFrame(_ctx, deltaSeconds);

        // Apply the owner's completions before timing or running application draw code.
        _drawScope = _frame.EnterDraw(_ctx, window: false);
        _frameAllocated = FrameStats.Begin();
    }

    /// <summary>Ends the frame, finalising layout and the draw list.</summary>
    public void EndFrame()
    {
        ObjectDisposedException.ThrowIf(_ctx == 0, this);
        _frame.VerifyAccess();
        try
        {
            // Closed before CUI lays out and paints, and before the recorder picks the frame's
            // text apart: these numbers are the app's own draw, which is what a budget is about.
            LastFrame = FrameStats.End(_frameAllocated, _frame.IsLive);
            _drawScope.Dispose();
            _drawScope = default;
            using (_frame.EnterPaint())
            {
                Native.EndFrame(_ctx);
            }
        }
        finally
        {
            WidgetRecorder.EndFrame(_recorder, _recorderBelow, _ctx);
            _recorderBelow = null;

            // Readiness is published here, last, rather than at MarkReady or before CUI paints:
            // the deferred canvas painters run inside EndFrame and may mark the frame they paint,
            // and until this line a reader still sees the previous completed frame's verdict.
            _frame.LastFrameReady = _frame.FrameReady;
        }
    }

    /// <summary>Resizes the logical viewport.</summary>
    public void Resize(int width, int height, float? scale = null)
    {
        ObjectDisposedException.ThrowIf(_ctx == 0, this);
        _frame.VerifyAccess();
        ValidateViewport(width, height, scale ?? _scale);
        _width = width;
        _height = height;
        if (scale.HasValue)
        {
            _scale = scale.Value;
        }
    }

    /// <summary>
    /// Rasterizes the last completed frame into <paramref name="pixels"/>.
    /// The buffer must hold at least <see cref="PixelWidth"/> * <see cref="PixelHeight"/> * 4 bytes.
    /// </summary>
    public void Render(byte[] pixels, PixelFormat format = PixelFormat.Bgra)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        ObjectDisposedException.ThrowIf(_ctx == 0, this);
        _frame.VerifyAccess();
        if (_sw == 0)
        {
            throw new InvalidOperationException("a GPU surface has no pixel buffer; draw the draw data instead.");
        }

        if (format is not (PixelFormat.Bgra or PixelFormat.Rgba))
        {
            throw new ArgumentOutOfRangeException(nameof(format));
        }
        int w = PixelWidth, h = PixelHeight;
        int bytes = checked(w * h * 4);
        if (pixels.Length < bytes)
        {
            throw new ArgumentException($"buffer too small: need {bytes} bytes", nameof(pixels));
        }

        nint drawData = Native.GetDrawData(_ctx);
        NativeDrawData* completed = (NativeDrawData*)drawData;
        if (completed is null || completed->WidthPx != w || completed->HeightPx != h)
        {
            throw new InvalidOperationException("Complete a frame at the current viewport before rendering.");
        }
        fixed (byte* p = pixels)
        {
            Native.SwRender(_sw, in *(NativeDrawData*)drawData, (nint)p, w, h, w * 4, (SwFormat)format);
        }
    }

    /// <summary>
    /// Renders only the part of the frame that changed since the last one.
    /// </summary>
    /// <remarks>
    /// Off by default: a test that compares whole frames wants all of them painted. When
    /// it is on, the software renderer keeps the previous buffer and repaints only the
    /// damaged rectangle, which is what a window does with a damaged region.
    /// </remarks>
    public bool Incremental
    {
        get => _incremental;
        set
        {
            if (_ctx == 0)
            {
                return;
            }

            _frame.VerifyAccess();
            if (_sw == 0)
            {
                throw new InvalidOperationException("incremental rendering is a software-renderer feature.");
            }

            if (_incremental == value)
            {
                return;
            }

            _incremental = value;
            Native.SwSetIncremental(_sw, (byte)(value ? 1 : 0));
        }
    }

    /// <summary>The rectangle the last render touched, or null when nothing was drawn.</summary>
    public RectF? LastDamage
    {
        get
        {
            if (_ctx == 0 || _sw == 0)
            {
                return null;
            }

            _frame.VerifyAccess();
            int x = 0, y = 0, w = 0, h = 0;
            return Native.SwLastDamage(_sw, ref x, ref y, ref w, ref h) == 0 ? null : new RectF(x, y, w, h);
        }
    }

    /// <summary>
    /// Records every widget this surface draws, so a test can find one by its label.
    /// </summary>
    /// <remarks>
    /// Off by default. Turning it on costs one branch per widget while it is off and one record
    /// per widget while it is on. Recording belongs to this surface: another one on the same
    /// thread keeps its own frame.
    /// </remarks>
    public bool RecordWidgets
    {
        get => _recordWidgets;
        set
        {
            ObjectDisposedException.ThrowIf(_ctx == 0, this);
            _frame.VerifyAccess();
            _recordWidgets = value;
            WidgetRecorder.Attach(_recorder, value);
        }
    }

    /// <summary>The controls the last completed frame drew, in drawing order.</summary>
    /// <remarks>A container is not a control: it appears in <see cref="SemanticFrame"/> instead.</remarks>
    public IReadOnlyList<SemanticWidget> Widgets => _recorder.Controls;

    /// <summary>
    /// Everything the last frame recorded, containers included and in drawing order: each
    /// entry's <see cref="SemanticWidget.Depth"/> is the nesting a tree can be rebuilt from.
    /// </summary>
    public IReadOnlyList<SemanticWidget> SemanticFrame => _recorder.Entries;

    /// <summary>Convenience: build one frame with <paramref name="draw"/>, end it and rasterize.</summary>
    public void Draw(DrawFn draw, byte[] pixels, PixelFormat format = PixelFormat.Bgra)
    {
        ArgumentNullException.ThrowIfNull(draw);

        BeginFrame();
        try
        {
            draw(Ui);
        }
        finally
        {
            EndFrame();
        }
        Render(pixels, format);
    }

    /// <summary>How many draw commands the last frame produced. Useful in assertions.</summary>
    public int CommandCount
    {
        get
        {
            ObjectDisposedException.ThrowIf(_ctx == 0, this);
            _frame.VerifyAccess();
            NativeDrawData* dd = (NativeDrawData*)Native.GetDrawData(_ctx);
            return dd == null ? 0 : dd->CommandCount;
        }
    }

    /// <summary>The draw data the last frame produced, for a GPU renderer.</summary>
    /// <remarks>
    /// The pointer and the memory behind it are valid until the next <see cref="BeginFrame"/>.
    /// A GPU renderer reads vertices, indices, commands and the font atlas id straight out of
    /// this structure — the same <c>cui_draw_data</c> the built-in renderers consume.
    /// </remarks>
    public nint GetDrawData()
    {
        // cui_get_draw_data returns &ui->draw_data: on a destroyed context that is not null,
        // it is the offset of the field inside a freed struct.
        ObjectDisposedException.ThrowIf(_ctx == 0, this);
        _frame.VerifyAccess();
        return Native.GetDrawData(_ctx);
    }

    private static void ValidateViewport(int width, int height, float scale)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        if (!float.IsFinite(scale) || scale <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(scale));
        }
        float scaledWidth = width * scale + 0.5f;
        float scaledHeight = height * scale + 0.5f;
        if (!float.IsFinite(scaledWidth) || !float.IsFinite(scaledHeight)
            || scaledWidth < 1 || scaledHeight < 1
            || scaledWidth >= int.MaxValue || scaledHeight >= int.MaxValue
            || (double)(int)scaledWidth * (int)scaledHeight > int.MaxValue / 4)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "The scaled viewport must fit one managed pixel buffer.");
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _frame.VerifyAccess();
        _disposed = true;
        // Recording is thread-owned and must be detached before a recursive state disposer runs.
        if (_recordWidgets)
        {
            _recordWidgets = false;
            WidgetRecorder.Attach(_recorder, false);
        }

        try
        {
            if (_ctx != 0)
            {
                _drawScope.Dispose();
                _drawScope = default;
                nint context = _ctx;
                _ctx = 0;
                try
                {
                    using (_frame.EnterPaint())
                    {
                        Native.Destroy(context);
                    }
                }
                finally
                {
                    _frame.Reset();
                    _frame.Release();
                }
            }
        }
        finally
        {
            if (_sw != 0)
            {
                nint renderer = _sw;
                _sw = 0;
                Native.SwDestroy(renderer);
            }
        }
    }
}
