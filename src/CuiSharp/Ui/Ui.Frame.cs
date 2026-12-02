using System.Runtime.InteropServices;
using CuiSharp.Interop;

namespace CuiSharp;

/// <summary>
/// What a custom control needs from the frame and the input state: the clock, the
/// pointer, the keyboard, measurement, and the disabled gate. These are the C functions
/// a hand-written widget calls from inside <see cref="Ui"/>.
/// </summary>
public unsafe ref partial struct Ui
{
    // ---- the clock ---------------------------------------------------------

    /// <summary>Seconds since the app started. Monotonic; use it for animation phases.</summary>
    public double Time => Native.Time(Handle);

    /// <summary>Seconds since the previous frame, clamped by the host.</summary>
    public float DeltaTime => Native.DeltaTime(Handle);

    /// <summary>Frames presented so far, counted by CUI.</summary>
    public ulong FrameCount => Native.FrameCount(Handle);

    /// <summary>Device pixels per logical point for the window this frame draws into.</summary>
    public float DpiScale => Native.DpiScale(Handle);

    // ---- readiness ---------------------------------------------------------

    /// <summary>
    /// Declares that this frame shows complete, current app data. This is what
    /// <c>dotnet cui --wait ready</c> waits for: readiness is a property of the frame that marks
    /// it, so the next frame starts unready and a screen that goes back to loading is never seen
    /// as ready on the strength of an older mark.
    /// </summary>
    /// <remarks>
    /// Mark it in the branch that decides the frame has drawn everything it was waiting for.
    /// This is not the headless banner, which only says the channel is open, and not an animation
    /// settling — it is the app's own claim about its own data.
    /// </remarks>
    /// <example><code>
    /// ui.Label(page.Data);
    /// if (page.IsLoaded) ui.MarkReady();
    /// </code></example>
    public void MarkReady() => _frame.FrameReady = true;

    // ---- pointer and keyboard ---------------------------------------------

    /// <summary>Pointer position in points, top-left origin.</summary>
    public (float X, float Y) MousePosition
    {
        get
        {
            NativeVec2 p = Native.MousePos(Handle);
            return (p.X, p.Y);
        }
    }

    /// <summary>True while a mouse button is held.</summary>
    public bool MouseDown(MouseButton button) => Native.MouseDown(Handle, button) != 0;

    /// <summary>True on the frame a mouse button went down.</summary>
    public bool MouseClicked(MouseButton button) => Native.MouseClicked(Handle, button) != 0;

    /// <summary>True while the key is held (with auto-repeat).</summary>
    public bool KeyDown(Key key) => Native.KeyDown(Handle, key) != 0;

    /// <summary>True on the frame the key went down, including repeats.</summary>
    public bool KeyPressed(Key key) => Native.KeyPressed(Handle, key) != 0;

    /// <summary>The modifier keys held right now.</summary>
    public Mods Modifiers => (Mods)Native.KeyMods(Handle);

    /// <summary>True when the pointer is over this window and the UI wants it.</summary>
    public bool WantsMouse => Native.WantsMouse(Handle) != 0;

    /// <summary>True when the window (or surface) has OS focus.</summary>
    public bool IsWindowFocused => Native.WindowFocused(Handle) != 0;

    /// <summary>The <c>cui_id</c> of the focused component, or 0 when nothing is focused.</summary>
    public uint FocusedId => Native.FocusedId(Handle);

    /// <summary>The backdrop in use on this window, or <see cref="Backdrop.None"/> on a headless surface.</summary>
    public Backdrop WindowBackdrop => Window?.Backdrop ?? Backdrop.None;

    /// <summary>
    /// What a container that covers the whole window paints: <see cref="Color.Background"/> only
    /// while the window is inactive and its material turns neutral, and <see cref="Color.Transparent"/> otherwise.
    /// </summary>
    /// <remarks>
    /// Windows replaces Mica, Mica Alt, Acrylic and <see cref="Backdrop.Blur"/> with a neutral colour of
    /// its own while the window is inactive, so an app that wants its own background there paints this.
    /// An always-on blur and a translucent background keep showing when the window is inactive, so this
    /// stays clear for them, and so it does with no backdrop: the window is opaque anyway.
    /// </remarks>
    public Color WindowBackground => WindowBackgroundFor(IsWindowFocused, WindowBackdrop);

    /// <summary>The rule behind <see cref="WindowBackground"/>, so a test can pin it without a window.</summary>
    internal static Color WindowBackgroundFor(bool focused, Backdrop backdrop) =>
        focused || backdrop is Backdrop.BlurAlways or Backdrop.Translucent ? Color.Transparent : Color.Background;

    /// <summary>
    /// The cursor this frame asks for (<c>ui.Cursor = Cursor.Hand</c>), or the one the previous
    /// frame asked for when a host reads it after the frame ends.
    /// </summary>
    public Cursor Cursor
    {
        readonly get => Native.GetCursor(Handle);
        set => Native.SetCursor(Handle, value);
    }

    /// <summary>The name of a key as the UI shows it: <c>A</c>, <c>Space</c>, <c>F5</c>.</summary>
    public static string KeyName(Key key) => Marshal.PtrToStringUTF8(Native.KeyName(key)) ?? "";

    // ---- measurement -------------------------------------------------------

    /// <summary>Width and height of a single line of text, without wrapping.</summary>
    /// <remarks>
    /// Shaping, kerning and the font's own metrics are CUI's, so a hand-written control
    /// lays text out the same way the built-in components do. There is no allocation: the
    /// text is measured in the frame arena.
    /// </remarks>
    public TextMetrics MeasureText(UiText text, float size = 12f, Font font = Font.Body) =>
        TextMetrics.FromNative(Native.MeasureText(Handle, font, size, Utf8.Get(text), -1));

    // ---- disabled ----------------------------------------------------------

    /// <summary>True inside a <c>Disabled</c> scope (or one a parent opened).</summary>
    public bool IsDisabled => Native.IsDisabled(Handle) != 0;

    /// <summary>
    /// Draws <paramref name="body"/> with every control inside it disabled: it still
    /// lays out and paints, but clicks, keys and hover do nothing.
    /// </summary>
    /// <example><code>
    /// using (ui.Disabled(busy)) { ui.Button("Save"); }
    /// </code></example>
    public DisabledScope Disabled(bool disabled, DrawFn body)
    {
        Native.PushDisabled(Handle, (byte)(disabled ? 1 : 0));
        try
        {
            body(this);
        }
        finally
        {
            Native.PopDisabled(Handle);
        }

        return default;
    }

    /// <summary>Opens a disabled gate that <c>using</c> closes.</summary>
    public DisabledScope Disabled(bool disabled)
    {
        Native.PushDisabled(Handle, (byte)(disabled ? 1 : 0));
        return new DisabledScope(Handle);
    }

    /// <summary>Rectangle of any widget by id, for hit tests and overlays.</summary>
    public RectF RectOf(uint id)
    {
        NativeRect r = Native.GetRect(Handle, id);
        return new RectF(r.X, r.Y, r.W, r.H);
    }

    /// <summary>Rectangle of the widget with this string id.</summary>
    public RectF RectOf(UiText id) => RectOf(MakeId(id));

    // ---- theme -------------------------------------------------------------

    /// <summary>
    /// The theme this frame draws with. Assign to switch, from anywhere inside a frame.
    /// </summary>
    /// <remarks>
    /// The switch takes effect on the next frame, and CUI animates every colour token across the
    /// change, so there is no flag to keep and nothing to invalidate: assign it in the branch that
    /// decides it. Reading it costs one call, and is what a theme switch's selected item wants.
    /// </remarks>
    /// <example><code>
    /// if (ui.Shortcut(Mods.Primary, Key.J)) ui.ToggleTheme();
    ///
    /// int mode = ui.Theme == Theme.Dark ? 1 : 0;
    /// if (ui.Segmented("theme", Modes, ref mode)) ui.Theme = mode == 1 ? Theme.Dark : Theme.Light;
    /// </code></example>
    public Theme Theme
    {
        readonly get => Native.GetThemeMode(Handle);
        set
        {
            CheckStyleChange();
            Native.SetTheme(Handle, value);
        }
    }

    /// <summary>The accent in use, and the way to change it. See <see cref="Theme"/>. </summary>
    public Accent Accent
    {
        readonly get => Native.GetAccent(Handle);
        set
        {
            CheckStyleChange();
            Native.SetAccent(Handle, value);
        }
    }

    /// <summary>Switches to the other theme: what a "dark mode" command is.</summary>
    public readonly void ToggleTheme()
    {
        CheckStyleChange();
        Native.SetTheme(Handle, Theme == Theme.Dark ? Theme.Light : Theme.Dark);
    }

    private readonly void CheckStyleChange()
    {
        if (_frame?.HasStyleOverride == true)
        {
            throw new InvalidOperationException("close the OverrideStyle scope before changing the theme, accent or reduced motion");
        }
    }

    /// <summary>
    /// The design tokens this frame draws with — radii, control heights, text and heading sizes, the
    /// motion multiplier and the palette — as a live view to read and to assign.
    /// </summary>
    /// <remarks>
    /// Take it into a local first: it is a pointer into CUI's own theme, so the local allocates
    /// nothing and an assignment through it applies from the next frame. <see cref="ThemeStyle"/> says
    /// what each member means and how a theme switch treats it. To restyle one widget and put the
    /// tokens back, use <see cref="OverrideStyle"/> instead: a write here is the app's, and an
    /// enclosing scope reverts it when it closes.
    /// </remarks>
    /// <example><code>
    /// var style = ui.Style;
    /// style.RadiusControl = 6;
    /// style.ControlMd = 32;
    /// style.FontScale = 1.1f;
    /// </code></example>
    public readonly ThemeStyle Style
    {
        get
        {
            if (Handle == 0)
            {
                throw new InvalidOperationException("a theme belongs to a frame; there is no context to read it from");
            }

            return new ThemeStyle((NativeTheme*)Native.ThemeGet(Handle));
        }
    }

    /// <summary>
    /// The same tokens for one block: assign what the block needs, draw in it, and closing it puts
    /// back what was there before. The way to restyle a single widget without a second theme.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The scope starts from the tokens in use, not from CUI's defaults, so restyling one button is
    /// one assignment and everything above it is untouched. Closing it restores those tokens on the
    /// same frame — a widget built inside draws with the overrides, a widget built after it does
    /// not — and <c>using</c> restores them when the body throws.
    /// </para>
    /// <para>
    /// Scopes nest: an inner one starts from the outer one's tokens, and closing it restores those
    /// rather than the app's own. Only the innermost scope can be written, so an outer variable kept
    /// across an inner block throws instead of losing a write the next close would undo.
    /// </para>
    /// <para>
    /// Open only while building widgets, not before the frame or in a paint callback. Tokens read
    /// at paint time use the restored theme. Change <see cref="Theme"/>, <see cref="Accent"/> and
    /// <see cref="SetReducedMotion(bool)"/> outside the scope.
    /// </para>
    /// <para>
    /// The frame reuses snapshot storage, so overrides allocate nothing after warming up to the
    /// needed nesting depth.
    /// </para>
    /// </remarks>
    /// <example><code>
    /// using (var style = ui.OverrideStyle())
    /// {
    ///     style.RadiusControl = 4;
    ///     style[Token.Danger] = Color.Rgb(0xB42318);
    ///     if (ui.Button("Delete", new ButtonOpts { Variant = ButtonVariant.Danger })) Delete();
    /// }
    /// </code></example>
    public readonly StyleScope OverrideStyle()
    {
        if (Handle == 0)
        {
            throw new InvalidOperationException("a theme belongs to a frame; there is no context to borrow it from");
        }

        return _frame.PushStyle(Handle);
    }

    /// <summary>Resolves a semantic token to its channels; other colors come back unchanged.</summary>
    public Color ColorOf(Color color)
    {
        if (!color.IsToken)
        {
            return color;
        }

        return UiMarshal.FromNative(Native.ColorOf(Handle, UiMarshal.ToNative(color)));
    }

    /// <summary>The channels a theme token resolves to this frame.</summary>
    public Color TokenColor(Token token) => UiMarshal.FromNative(Native.TokenColor(Handle, token));

    /// <summary>Turns off animation (transitions, springs and spinners) for accessibility.</summary>
    public void SetReducedMotion(bool reduced)
    {
        CheckStyleChange();
        Native.SetReducedMotion(Handle, (byte)(reduced ? 1 : 0));
    }

    /// <summary>The name of an accent as the UI shows it: "Violet".</summary>
    public static string AccentName(Accent accent) => Marshal.PtrToStringUTF8(Native.AccentName(accent)) ?? "";
}

/// <summary>Closes a disabled gate opened by <see cref="Ui.Disabled(bool)"/>.</summary>
public ref struct DisabledScope : IDisposable
{
    private nint _ui;

    internal DisabledScope(nint ui) { _ui = ui; }

    /// <summary>Pops the gate. Disposing twice does nothing.</summary>
    public void Dispose()
    {
        nint ui = _ui;
        if (ui == 0)
        {
            return;
        }

        _ui = 0;
        Native.PopDisabled(ui);
    }
}

/// <summary>The measurements CUI reports for one run of text.</summary>
public readonly struct TextMetrics
{
    public readonly float Width;
    public readonly float Height;
    public readonly float Ascent;
    public readonly float Descent;
    public readonly float LineHeight;

    internal TextMetrics(float width, float height, float ascent, float descent, float lineHeight)
    {
        Width = width;
        Height = height;
        Ascent = ascent;
        Descent = descent;
        LineHeight = lineHeight;
    }

    internal static TextMetrics FromNative(NativeTextMetrics m) =>
        new(m.Width, m.Height, m.Ascent, m.Descent, m.LineHeight);

    /// <summary>How many lines of this text fit in <paramref name="height"/>.</summary>
    public int LinesThatFit(float height) => LineHeight <= 0 ? 1 : Math.Max(1, (int)(height / LineHeight));
}
