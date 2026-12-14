using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using CuiSharp.Interop;

namespace CuiSharp.Gallery.NetWasm;

/// <summary>Runs the real gallery on a windowless CUI surface and presents its pixels to the page.</summary>
/// <remarks>
/// The Blazor sample's host, with one difference the NetWasm boundary forces: memory crosses to the
/// page as <c>Span&lt;byte&gt;</c> views instead of pinned addresses or a heap JavaScript can index.
/// Both renderers therefore hand the page its input rather than a pointer: the software path passes
/// the framebuffer, and the WebGL2 path passes the frame's vertices, indices and commands, which
/// the page reads as typed arrays. Views are valid for the call only, which is exactly how long the
/// page uses them.
/// </remarks>
public static unsafe partial class GalleryHost
{
    private static CuiSurface? _surface;
    private static GalleryApp? _gallery;
    private static byte[]? _pixels;
    private static double _lastTimestamp;
    private static bool _forcePresent = true;
    private static bool _stopped;
    private static bool _gpu;
    private static string? _failure;

    // The caret CUI reported this frame, in points. Written by the platform hook during
    // EndFrame's paint and handed to the page once the frame is done, so the hidden textarea
    // the browser opens the IME candidate window at sits on the caret instead of a corner.
    private static (float X, float Y, float Height)? _caret;
    private static (float X, float Y, float Height)? _publishedCaret;

    /// <summary>Creates the surface for the renderer the page chose, and the gallery. Safe to call again.</summary>
    [JSExport]
    public static void Initialize(bool useGpu, bool recordWidgets)
    {
        _gallery?.Dispose();
        _surface?.Dispose();
        _pixels = null;
        _failure = null;
        _stopped = false;
        _lastTimestamp = 0;
        _forcePresent = true;

        _gpu = useGpu;
        _surface = useGpu
            ? CuiSurface.CreateGpu(1, 1, GpuTextures(), theme: Theme.Light, accent: Accent.Violet)
            : CuiSurface.Create(1, 1, theme: Theme.Light, accent: Accent.Violet);
        _surface.SetPlatform(new NativePlatformIface
        {
            User = (nint)(delegate* unmanaged[Cdecl]<float, float, float, void>)&TextInputRectThunk,
            SetTextInputRect = GetCaretHook(),
            DrawEmoji = (nint)(delegate* unmanaged[Cdecl]<void*, byte*, int, int, byte*, byte>)&DrawEmojiThunk,
        });
        _surface.RecordWidgets = recordWidgets;
        if (!useGpu)
        {
            // Incremental rasterization is a software-renderer feature: the GL path redraws the
            // whole frame from draw data instead.
            _surface.Incremental = true;
        }

        _caret = _publishedCaret = null;
        _gallery = new GalleryApp();
    }

    /// <summary>
    /// The texture interface CUI calls for its font atlas and any image a page draws. The page owns
    /// the GL texture objects; this only carries the pixels across as a view.
    /// </summary>
    private static NativeRendererIface GpuTextures() => new()
    {
        User = 0,
        TextureCreate = (nint)(delegate* unmanaged[Cdecl]<void*, int, int, int, void*, nuint>)&TextureCreateThunk,
        TextureUpdate = (nint)(delegate* unmanaged[Cdecl]<void*, nuint, int, int, int, int, void*, int, void>)&TextureUpdateThunk,
        TextureDestroy = (nint)(delegate* unmanaged[Cdecl]<void*, nuint, void>)&TextureDestroyThunk,
    };

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nuint TextureCreateThunk(void* user, int width, int height, int format, void* pixels)
    {
        _ = user;
        // 1 is CUI's single-channel format (glyph coverage); anything else is RGBA8. A null
        // pointer is a texture CUI fills in later, which is why it crosses as an empty span.
        int length = format == 1 ? checked(width * height) : checked(width * height * 4);
        ReadOnlySpan<byte> view = pixels is null ? default : new ReadOnlySpan<byte>(pixels, length);
        return (nuint)TextureCreate(width, height, format, view);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void TextureUpdateThunk(void* user, nuint texture, int x, int y, int width, int height, void* pixels, int stride)
    {
        _ = user;
        int length = checked((height - 1) * stride + width * 4);
        TextureUpdate((int)texture, x, y, width, height, new ReadOnlySpan<byte>(pixels, length), stride);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void TextureDestroyThunk(void* user, nuint texture)
    {
        _ = user;
        TextureDestroy((int)texture);
    }

    [JSImport("textures.create", "app.host")]
    private static partial int TextureCreate(int width, int height, int format, ReadOnlySpan<byte> pixels);

    [JSImport("textures.update", "app.host")]
    private static partial void TextureUpdate(int texture, int x, int y, int width, int height, ReadOnlySpan<byte> pixels, int stride);

    [JSImport("textures.destroy", "app.host")]
    private static partial void TextureDestroy(int texture);

    /// <summary>
    /// Hands the page one frame of GL draw data: the vertices, the index buffer and the command
    /// list, each as a view over the surface's memory, plus what the page cannot compute itself.
    /// </summary>
    [JSImport("presentGpu", "app.host")]
    private static partial void PresentGpu(
        ReadOnlySpan<byte> vertices,
        ReadOnlySpan<byte> indices,
        ReadOnlySpan<byte> commands,
        int width,
        int height,
        int commandCount,
        uint clearColor,
        uint atlas);

    // browser_platform.c receives CUI's by-value cui_rect; only scalars cross into managed code.
    [LibraryImport("cui", EntryPoint = "cui_browser_caret_hook")]
    private static partial nint GetCaretHook();

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void TextInputRectThunk(float x, float y, float height) => _caret = (x, y, height);

    /// <summary>Renders one emoji with the browser's font; <paramref name="rgba"/> is px by px, straight alpha.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte DrawEmojiThunk(void* user, byte* utf8, int length, int size, byte* rgba)
    {
        _ = user;
        var text = new ReadOnlySpan<byte>(utf8, length);
        var pixels = new Span<byte>(rgba, checked(size * size * 4));
        return (byte)(EmojiDraw(text, size, pixels) ? 1 : 0);
    }

    [JSImport("emoji.draw", "app.host")]
    private static partial bool EmojiDraw(ReadOnlySpan<byte> utf8, int size, Span<byte> rgba);

    [JSImport("ime.place", "app.host")]
    private static partial void TextInputRect(float x, float y, float height, bool focused);

    [JSImport("present", "app.host")]
    private static partial void Present(ReadOnlySpan<byte> rgba, int width, int height, int x, int y, int dirtyWidth, int dirtyHeight);

    [JSImport("fail", "app.host")]
    private static partial void Fail(string message);

    /// <summary>Builds, rasterizes, and presents one frame; called by the page's animation loop.</summary>
    [JSExport]
    public static void Frame(double timestampMilliseconds)
    {
        var surface = _surface;
        var gallery = _gallery;
        if (_stopped || _failure is not null || surface is null || gallery is null || (!_gpu && _pixels is null))
        {
            return;
        }

        try
        {
            float delta = _lastTimestamp == 0
                ? 1f / 60f
                : (float)Math.Clamp((timestampMilliseconds - _lastTimestamp) / 1000.0, 1.0 / 240.0, 0.1);
            _lastTimestamp = timestampMilliseconds;

            _caret = null;
            surface.BeginFrame(delta);
            gallery.Frame(surface.Ui);
            surface.EndFrame();
            PublishCaret();

            if (_gpu)
            {
                PresentFrame(surface);
                return;
            }

            surface.Render(_pixels!, PixelFormat.Rgba);

            RectF? damage = surface.LastDamage;
            int x = 0, y = 0, dirtyWidth = 0, dirtyHeight = 0;
            if (_forcePresent)
            {
                dirtyWidth = surface.PixelWidth;
                dirtyHeight = surface.PixelHeight;
            }
            else if (damage is { } rect && rect.W > 0 && rect.H > 0)
            {
                x = (int)rect.X;
                y = (int)rect.Y;
                dirtyWidth = (int)rect.W;
                dirtyHeight = (int)rect.H;
            }

            if (dirtyWidth > 0 && dirtyHeight > 0)
            {
                Present(_pixels, surface.PixelWidth, surface.PixelHeight, x, y, dirtyWidth, dirtyHeight);
                _forcePresent = false;
            }

            if (surface.Faults.Count != 0)
            {
                throw new InvalidOperationException(surface.Faults[0].ToString());
            }
        }
        catch (Exception error)
        {
            _failure = error.ToString();
            Fail(_failure);
        }
    }

    private static unsafe void PresentFrame(CuiSurface surface)
    {
        NativeDrawData* data = (NativeDrawData*)surface.GetDrawData();
        if (data is null)
        {
            return;
        }

        NativeColor clear = data->ClearColor;
        PresentGpu(
            new ReadOnlySpan<byte>((void*)data->Vertices, checked(data->VertexCount * sizeof(NativeVertex))),
            new ReadOnlySpan<byte>((void*)data->Indices, checked(data->IndexCount * sizeof(uint))),
            new ReadOnlySpan<byte>((void*)data->Commands, checked(data->CommandCount * sizeof(NativeDrawCmd))),
            data->WidthPx,
            data->HeightPx,
            data->CommandCount,
            (uint)(clear.R | (clear.G << 8) | (clear.B << 16)),
            (uint)data->FontAtlas);
    }

    /// <summary>Hands the page this frame's caret, once, and only when it moved or a field lost focus.</summary>
    private static void PublishCaret()
    {
        if (_caret == _publishedCaret)
        {
            return;
        }

        _publishedCaret = _caret;
        if (_caret is { } caret)
        {
            TextInputRect(caret.X, caret.Y, caret.Height, true);
        }
        else
        {
            TextInputRect(0, 0, 0, false);
        }
    }

    /// <summary>Installs the page's CJK or emoji asset as a fallback for the bundled Latin faces.</summary>
    /// <returns>The face handle, or 0 when the bytes are not a font CUI can read.</returns>
    [JSExport]
    public static int AddFont(byte[] data)
    {
        var surface = _surface;
        if (surface is null || data.Length == 0)
        {
            return 0;
        }

        Font face = surface.Ui.LoadFont(data);
        if ((int)face <= (int)Font.Icons)
        {
            return 0;
        }

        var ui = surface.Ui;
        ui.AddFontFallback(Font.Body, face);
        ui.AddFontFallback(Font.Medium, face);
        ui.AddFontFallback(Font.Display, face);
        ui.AddFontFallback(Font.Mono, face);
        return (int)face;
    }

    /// <summary>Updates the logical viewport, the device-pixel scale and the framebuffer.</summary>
    [JSExport]
    public static void Resize(int width, int height, float scale)
    {
        var surface = _surface;
        if (_stopped || surface is null)
        {
            return;
        }

        width = Math.Max(1, width);
        height = Math.Max(1, height);
        scale = float.IsFinite(scale) && scale > 0 ? scale : 1;
        surface.Resize(width, height, scale);

        if (!_gpu)
        {
            int length = checked(surface.PixelWidth * surface.PixelHeight * 4);
            if (_pixels is null || _pixels.Length != length)
            {
                _pixels = new byte[length];
            }
        }

        _forcePresent = true;
    }

    [JSExport]
    public static void SetPage(int page)
    {
        if (_gallery is not null && page is >= 0 and < GalleryApp.PageCount)
        {
            _gallery.Page = page;
        }
    }

    // Enabled only by ?smoke, so test geometry and values come from the real gallery.
    [JSExport]
    public static double[] SmokeBounds(string id)
    {
        var surface = _surface;
        if (surface is not { RecordWidgets: true })
        {
            return [];
        }

        var rect = surface.Ui.RectOf(id);
        return [rect.X, rect.Y, rect.W, rect.H];
    }

    [JSExport]
    public static string? SmokeInputValue() => SmokeInput().Value;

    private static SemanticWidget SmokeInput()
    {
        if (_surface is { RecordWidgets: true } surface)
        {
            foreach (var widget in surface.Widgets)
            {
                if (widget.Kind == "Input" && widget.Text == "name")
                {
                    return widget;
                }
            }
        }

        throw new InvalidOperationException("Smoke test could not find the Inputs page's name field.");
    }

    [JSExport]
    public static void PointerMove(float x, float y) => _surface?.MouseMove(x, y);

    [JSExport]
    public static void PointerDown(int button) =>
        _surface?.MouseDown(button switch { 1 => MouseButton.Right, 2 => MouseButton.Middle, _ => MouseButton.Left });

    [JSExport]
    public static void PointerUp(int button) =>
        _surface?.MouseUp(button switch { 1 => MouseButton.Right, 2 => MouseButton.Middle, _ => MouseButton.Left });

    [JSExport]
    public static void PointerLeave() => _surface?.MouseLeave();

    [JSExport]
    public static void Scroll(float dy, float dx) => _surface?.Scroll(dy, dx);

    [JSExport]
    public static void Focus(bool focused) => _surface?.Focus(focused);

    [JSExport]
    public static void KeyDown(string code, int modifiers) =>
        _surface?.KeyDown(MapKey(code), (Mods)modifiers);

    [JSExport]
    public static void KeyUp(string code, int modifiers) =>
        _surface?.KeyUp(MapKey(code), (Mods)modifiers);

    [JSExport]
    public static void TypeText(string text)
    {
        if (text.Length != 0)
        {
            _surface?.Type(text);
        }
    }

    /// <summary>Releases the gallery and the framebuffer when the page goes away.</summary>
    [JSExport]
    public static void Shutdown()
    {
        if (_stopped)
        {
            return;
        }

        _stopped = true;
        _gallery?.Dispose();
        _gallery = null;
        _surface?.Dispose();
        _surface = null;
        _pixels = null;
    }

    private static Key MapKey(string code)
    {
        if (code.Length == 4 && code.StartsWith("Key", StringComparison.Ordinal)
            && code[3] is >= 'A' and <= 'Z')
        {
            return (Key)((int)Key.A + code[3] - 'A');
        }

        if (code.Length == 6 && code.StartsWith("Digit", StringComparison.Ordinal)
            && code[5] is >= '0' and <= '9')
        {
            return (Key)((int)Key.D0 + code[5] - '0');
        }

        if (code.Length >= 2 && code[0] == 'F' && int.TryParse(code.AsSpan(1), out int functionKey)
            && functionKey is >= 1 and <= 12)
        {
            return (Key)((int)Key.F1 + functionKey - 1);
        }

        return code switch
        {
            "Tab" => Key.Tab,
            "Enter" => Key.Enter,
            "Escape" => Key.Escape,
            "Backspace" => Key.Backspace,
            "Delete" => Key.Delete,
            "Space" => Key.Space,
            "ArrowLeft" => Key.Left,
            "ArrowRight" => Key.Right,
            "ArrowUp" => Key.Up,
            "ArrowDown" => Key.Down,
            "Home" => Key.Home,
            "End" => Key.End,
            "PageUp" => Key.PageUp,
            "PageDown" => Key.PageDown,
            "Minus" => Key.Minus,
            "Equal" => Key.Equal,
            "Comma" => Key.Comma,
            "Period" => Key.Period,
            "Slash" => Key.Slash,
            _ => Key.None,
        };
    }
}

// watch probe
