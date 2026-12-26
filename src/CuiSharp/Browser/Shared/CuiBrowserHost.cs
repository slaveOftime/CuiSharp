using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using System.Text;
using CuiSharp.Interop;

[assembly: SupportedOSPlatform("browser")]

namespace CuiSharp.Browser;

/// <summary>
/// Runs an application's frame callback on a windowless <see cref="CuiSurface"/> and presents it
/// to the page through the flavor's JavaScript bridge. Application code gives the callback once
/// with <see cref="Configure"/>; the browser bootstrap calls the exported members.
/// </summary>
public static unsafe partial class CuiBrowserHost
{
    private static CuiSurface? _surface;
    private static DrawFn? _draw;
    private static Action? _dispose;
    private static CuiBrowserOptions _options = new();
    private static byte[]? _pixels;
    private static readonly Dictionary<int, int> TextureFormats = [];
    private static double _lastTimestamp;
    private static bool _forcePresent = true;
    private static bool _stopped;
    private static bool _gpu;
    private static string? _failure;
    private static int _presentedBackground = -1;
    private static nint _drawData;
    private static uint _touchScrollTarget;

    // The caret CUI reported this frame, in points. Written by the platform hook during
    // EndFrame's paint and handed to the page once the frame is done, so the hidden textarea
    // the browser opens the IME candidate window at sits on the caret instead of a corner.
    private static (float X, float Y, float Height)? _caret;
    private static (float X, float Y, float Height)? _publishedCaret;

    // Both clipboard hooks are synchronous in CUI; the browser API is not. The page stores the
    // text in this cache on copy (through the JS hook) and on paste (through PasteClipboard), so
    // get_clipboard can hand CUI a stable UTF-8 pointer during a frame.
    private static GCHandle _clipboardHandle;

    /// <summary>Registers the frame callback and options for the browser host.</summary>
    public static void Configure(DrawFn draw, Action? dispose = null, CuiBrowserOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(draw);
        _draw = draw;
        _dispose = dispose;
        _options = options ?? new CuiBrowserOptions();
    }

    /// <summary>Creates the surface for the renderer the page chose, and the application. Safe to call again.</summary>
    [JSExport]
    public static void Initialize(bool useGpu, bool recordWidgets)
    {
        _surface?.Dispose();
        TextureFormats.Clear();
        _pixels = null;
        _failure = null;
        _stopped = false;
        _lastTimestamp = 0;
        _forcePresent = true;
        _presentedBackground = -1;
        _drawData = 0;
        _touchScrollTarget = 0;
        ClearClipboardCache();

        _gpu = useGpu;
        _surface = useGpu
            ? CuiSurface.CreateGpu(1, 1, GpuTextures(), theme: _options.Theme, accent: _options.Accent)
            : CuiSurface.Create(1, 1, theme: _options.Theme, accent: _options.Accent);
        _surface.SetPlatform(new NativePlatformIface
        {
            User = (nint)(delegate* unmanaged[Cdecl]<float, float, float, void>)&TextInputRectThunk,
            SetClipboard = (nint)(delegate* unmanaged[Cdecl]<void*, byte*, void>)&SetClipboardThunk,
            GetClipboard = (nint)(delegate* unmanaged[Cdecl]<void*, nint>)&GetClipboardThunk,
            SetTextInputRect = GetCaretHook(),
            DrawEmoji = GetDrawEmojiThunkPointer(),
        });
        _surface.RecordWidgets = recordWidgets;
        _drawData = _surface.GetDrawData();
        if (!useGpu)
        {
            // Incremental rasterization is a software-renderer feature: the GL path redraws the
            // whole frame from draw data instead.
            _surface.Incremental = _options.Incremental;
        }

        _caret = _publishedCaret = null;
        if (_draw is null)
        {
            throw new InvalidOperationException("CuiBrowserHost.Configure was not called before page startup.");
        }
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
        // CUI's texture format enum values are the byte width: 1 for the single-channel glyph
        // atlas, 4 for RGBA8 images. A null pointer is a texture CUI fills in later, which is why
        // it crosses as an empty span.
        int bytesPerPixel = format == 1 ? 1 : 4;
        int length = pixels is null ? 0 : checked(width * height * bytesPerPixel);
        int texture = TextureCreateBridge(width, height, format, (nint)pixels, length);
        if (texture != 0)
        {
            TextureFormats[texture] = bytesPerPixel;
        }

        return (nuint)texture;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void TextureUpdateThunk(void* user, nuint texture, int x, int y, int width, int height, void* pixels, int stride)
    {
        _ = user;
        // The callback carries no format, so remember what each texture was created with: an R8
        // atlas update is one byte per pixel wide, and using four would hand the page a view past
        // the dirty rectangle.
        int bytesPerPixel = TextureFormats.TryGetValue((int)texture, out int format) ? format : 4;
        int length = checked((height - 1) * stride + width * bytesPerPixel);
        TextureUpdateBridge((int)texture, x, y, width, height, (nint)pixels, stride, length);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void TextureDestroyThunk(void* user, nuint texture)
    {
        _ = user;
        TextureFormats.Remove((int)texture);
        TextureDestroyBridge((int)texture);
    }

    // browser_platform.c receives CUI's by-value cui_rect; only scalars cross into managed code.
    [LibraryImport("cui", EntryPoint = "cui_browser_caret_hook")]
    private static partial nint GetCaretHook();

    // Browser-only touch scroll helpers in browser_platform.c: they lock the scroll area
    // under the first touch, move it in pixels and report whether it can move further.
    // Float coordinates cross as bit patterns to stay on the integer interp-to-native
    // trampolines .NET WebAssembly already generates (new float signatures are not added).
    [LibraryImport("cui", EntryPoint = "cui_browser_touch_scroll_begin")]
    private static partial int BrowserTouchScrollBegin(nint drawData, int xBits, int yBits, int dxBits, int dyBits);

    [LibraryImport("cui", EntryPoint = "cui_browser_touch_scroll_move")]
    private static partial int BrowserTouchScrollMove(nint drawData, int target, int dxBits, int dyBits);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void TextInputRectThunk(float x, float y, float height) => _caret = (x, y, height);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void SetClipboardThunk(void* user, byte* utf8)
    {
        _ = user;
        string text = utf8 is null ? string.Empty : Marshal.PtrToStringUTF8((nint)utf8) ?? string.Empty;
        SetClipboardCache(text);
        SetClipboardBridge(text);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint GetClipboardThunk(void* user)
    {
        _ = user;
        return _clipboardHandle.IsAllocated ? _clipboardHandle.AddrOfPinnedObject() : 0;
    }

    private static void SetClipboardCache(string text)
    {
        byte[] bytes = new byte[Encoding.UTF8.GetByteCount(text) + 1];
        Encoding.UTF8.GetBytes(text, bytes);
        if (_clipboardHandle.IsAllocated)
        {
            _clipboardHandle.Free();
        }

        _clipboardHandle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
    }

    private static void ClearClipboardCache()
    {
        if (_clipboardHandle.IsAllocated)
        {
            _clipboardHandle.Free();
        }

        _clipboardHandle = default;
    }

    /// <summary>Builds, rasterizes, and presents one frame; called by the page's animation loop.</summary>
    [JSExport]
    public static void Frame(double timestampMilliseconds)
    {
        CuiSurface? surface = _surface;
        DrawFn? draw = _draw;
        if (_stopped || _failure is not null || surface is null || draw is null || (!_gpu && _pixels is null))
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
            draw(surface.Ui);
            surface.EndFrame();
            PublishCaret();
            PublishBackground();

            if (_gpu)
            {
                PresentFrame(surface);
            }
            else
            {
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
                    PresentSoftwareBridge(
                        _pixels!, surface.PixelWidth, surface.PixelHeight, x, y, dirtyWidth, dirtyHeight);
                    _forcePresent = false;
                }
            }

            if (surface.Faults.Count != 0)
            {
                throw new InvalidOperationException(surface.Faults[0].ToString());
            }
        }
        catch (Exception error)
        {
            _failure = error.ToString();
            FailBridge(_failure);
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
        PresentGpuBridge(
            (nint)data->Vertices, checked(data->VertexCount * sizeof(NativeVertex)),
            (nint)data->Indices, checked(data->IndexCount * sizeof(uint)),
            (nint)data->Commands, checked(data->CommandCount * sizeof(NativeDrawCmd)),
            data->WidthPx,
            data->HeightPx,
            data->CommandCount,
            clear.R | (clear.G << 8) | (clear.B << 16),
            (int)data->FontAtlas);
    }

    /// <summary>Keeps the page surround and browser chrome on the color CUI clears the frame with.</summary>
    private static unsafe void PublishBackground()
    {
        NativeDrawData* data = (NativeDrawData*)_drawData;
        if (data is null)
        {
            return;
        }

        NativeColor clear = data->ClearColor;
        int rgb = clear.R | (clear.G << 8) | (clear.B << 16);
        if (rgb == _presentedBackground)
        {
            return;
        }

        _presentedBackground = rgb;
        SetBackgroundBridge(rgb);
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
            SetTextInputRectBridge(caret.X, caret.Y, caret.Height, true);
        }
        else
        {
            SetTextInputRectBridge(0, 0, 0, false);
        }
    }

    /// <summary>Installs the page's CJK or emoji asset as a fallback for the bundled Latin faces.</summary>
    /// <returns>The face handle, or 0 when the bytes are not a font CUI can read.</returns>
    [JSExport]
    public static int AddFont(byte[] data)
    {
        CuiSurface? surface = _surface;
        if (surface is null || data.Length == 0)
        {
            return 0;
        }

        Font face = surface.Ui.LoadFont(data);
        if ((int)face <= (int)Font.Icons)
        {
            return 0;
        }

        Ui ui = surface.Ui;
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
        CuiSurface? surface = _surface;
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

    /// <summary>Forwards the page's requested page index to <see cref="CuiBrowserOptions.PageSelected"/>.</summary>
    [JSExport]
    public static void SetPage(int page)
    {
        if (_draw is not null)
        {
            _options.PageSelected?.Invoke(page);
        }
    }

    // Enabled only by ?smoke, so test geometry and values come from the real app.
    [JSExport]
    public static double[] SmokeBounds(string id)
    {
        CuiSurface? surface = _surface;
        if (surface is not { RecordWidgets: true })
        {
            return [];
        }

        RectF rect = surface.Ui.RectOf(id);
        return [rect.X, rect.Y, rect.W, rect.H];
    }

    [JSExport]
    public static string? SmokeInputValue() => SmokeInput().Value;

    private static SemanticWidget SmokeInput()
    {
        if (_surface is { RecordWidgets: true } surface)
        {
            foreach (SemanticWidget widget in surface.Widgets)
            {
                if (widget.Kind == "Input"
                    && (string.IsNullOrEmpty(_options.SmokeInputId) || widget.Text == _options.SmokeInputId))
                {
                    return widget;
                }
            }
        }

        throw new InvalidOperationException("Smoke test could not find the configured Input widget.");
    }

    /// <summary>The browser bridge's string settings: title, font URLs and smoke-test hooks.</summary>
    [JSExport]
    public static string? Setting(string name) => name switch
    {
        "title" => _options.Title,
        "cjkFont" => _options.CjkFontUrl,
        "emojiFont" => _options.EmojiFontUrl,
        "smoke.inputId" => _options.SmokeInputId,
        "smoke.inputPage" => _options.SmokeInputPage >= 0
            ? _options.SmokeInputPage.ToString(CultureInfo.InvariantCulture)
            : null,
        "smoke.emojiId" => _options.SmokeEmojiId,
        "smoke.emojiPage" => _options.SmokeEmojiPage >= 0
            ? _options.SmokeEmojiPage.ToString(CultureInfo.InvariantCulture)
            : null,
        _ => null,
    };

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

    /// <summary>
    /// Locks the scroll area under a touch point for a finger gesture moving by
    /// <paramref name="dx"/>, <paramref name="dy"/> pixels. Returns 1 when a scroll area took the
    /// gesture and 0 otherwise.
    /// </summary>
    [JSExport]
    public static int TouchScrollBegin(float x, float y, float dx, float dy)
    {
        CuiSurface? surface = _surface;
        if (_stopped || surface is null || _drawData == 0)
        {
            _touchScrollTarget = 0;
            return 0;
        }

        _touchScrollTarget = unchecked((uint)BrowserTouchScrollBegin(
            _drawData,
            BitConverter.SingleToInt32Bits(x),
            BitConverter.SingleToInt32Bits(y),
            BitConverter.SingleToInt32Bits(dx),
            BitConverter.SingleToInt32Bits(dy)));
        return _touchScrollTarget != 0 ? 1 : 0;
    }

    /// <summary>
    /// Moves the locked touch scroll area by a finger delta in pixels and returns 1 while it can
    /// still move further in that direction; 0 at the edge lets inertia stop instead of waking
    /// frames against a clamp.
    /// </summary>
    [JSExport]
    public static int TouchScrollMove(float dx, float dy)
    {
        if (_stopped || _surface is null || _touchScrollTarget == 0 || _drawData == 0)
        {
            return 0;
        }

        return BrowserTouchScrollMove(
            _drawData,
            unchecked((int)_touchScrollTarget),
            BitConverter.SingleToInt32Bits(dx),
            BitConverter.SingleToInt32Bits(dy)) != 0 ? 1 : 0;
    }

    /// <summary>Ends a touch scroll gesture and releases the locked scroll area.</summary>
    [JSExport]
    public static void TouchScrollEnd() => _touchScrollTarget = 0;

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

    /// <summary>Hands the browser's pasted text to CUI's synchronous clipboard getter.</summary>
    [JSExport]
    public static void PasteClipboard(string text) => SetClipboardCache(text ?? string.Empty);

    /// <summary>Releases the application and the framebuffer when the page goes away.</summary>
    [JSExport]
    public static void Shutdown()
    {
        if (_stopped)
        {
            return;
        }

        _stopped = true;
        _dispose?.Invoke();
        _dispose = null;
        _draw = null;
        _surface?.Dispose();
        _surface = null;
        _drawData = 0;
        _touchScrollTarget = 0;
        TextureFormats.Clear();
        _pixels = null;
        ClearClipboardCache();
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

    private static partial void PresentSoftwareBridge(
        byte[] pixels, int width, int height, int x, int y, int dirtyWidth, int dirtyHeight);

    private static partial void PresentGpuBridge(
        nint vertices,
        int vertexBytes,
        nint indices,
        int indexBytes,
        nint commands,
        int commandBytes,
        int width,
        int height,
        int commandCount,
        int clearColor,
        int atlas);

    private static partial int TextureCreateBridge(
        int width, int height, int format, nint pixels, int byteLength);

    private static partial void TextureUpdateBridge(
        int texture, int x, int y, int width, int height, nint pixels, int stride, int byteLength);

    private static partial void TextureDestroyBridge(int texture);

    private static partial nint GetDrawEmojiThunkPointer();

    private static partial void SetTextInputRectBridge(float x, float y, float height, bool focused);

    private static partial void SetClipboardBridge(string text);

    private static partial void SetBackgroundBridge(int rgb);

    private static partial void FailBridge(string message);
}
