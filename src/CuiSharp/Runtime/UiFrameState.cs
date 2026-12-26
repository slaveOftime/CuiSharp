using System.Runtime.InteropServices;
using CuiSharp.Hosting;
using CuiSharp.Interop;

namespace CuiSharp;

/// <summary>A synchronous frame body. The UI cannot be captured or retained.</summary>
public delegate void DrawFn(Ui ui);

/// <summary>A canvas painter, invoked after layout with a fresh stack-only UI value.</summary>
public delegate void PaintFn(Ui ui, RectF rect);

// Managed state belongs to the runtime, not to the stack-only Ui. Native CUI
// stores each painter's slot until EndFrame/AppFrame runs the paint phase.
internal sealed class UiFrameState
{
    [ThreadStatic] private static UiFrameState? _painting;
    internal static UiFrameState? Painting => _painting;
    [ThreadStatic] private static UiFrameState? _drawing;
    internal static UiFrameState? Drawing => _drawing;
    private UiFrameState? _drawBelow;
    private bool _drawingThis;

    // Installed by the first background operation this host starts. The interface leaves the
    // dispatcher and its queues out of a plain window's AOT image.
    internal IFrameWork? Work;
    internal NativeAppWake? Wake;
    internal CuiWindow? Window;
    internal bool HasCustomTitleBar;
    internal CuiWindow? CaptionWindow;
    internal bool CaptionFixedSize;
    internal IComposedTitleBar? ComposedTitleBar;
    internal bool WantsFrames;

    // Where the left button went down and came up, and whether it is still held. A custom-drawn
    // region chose its rectangle itself, so "this drag began in me" cannot come from CUI's hit
    // list the way it can for a widget with an id; one gesture per surface is enough because there
    // is one pointer. Read at frame entry, so a frame that draws no region still tracks a press.
    private float _pressX;
    private float _pressY;
    private bool _hasPress;
    private bool _held;
    private float _releasedX;
    private float _releasedY;
    private bool _released;

    // One entry per open OverrideStyle scope, innermost last: the theme as it was when that scope
    // opened, so closing it puts back exactly what the block drew over. Empty for an app that
    // never borrows the style, which is why a plain window never allocates the list.
    private List<StyleSave>? _styles;
    private ulong _nextStyleId;
    internal List<Exception>? Faults;
    internal bool IsLive => WantsFrames || Work is { NextFrameSeconds: >= 0f };

    internal readonly List<PaintFn> Painters = new();
    internal bool InCanvasPainter;
    internal FrameCallbacks.WidgetSlots? Callbacks;

    // Reorder handles have identities so a copied, closed handle cannot close a later list
    // at the same nesting depth. These scalar fields do not root the optional reorder control.
    internal ulong NextReorderId;
    internal ulong CurrentReorderId;
    internal int ReorderDepth;
    internal bool Released;
    private readonly int _threadId = Environment.CurrentManagedThreadId;

    internal void VerifyAccess()
    {
        if (Environment.CurrentManagedThreadId != _threadId)
        {
            throw new InvalidOperationException("UI contexts are accessed on their owning thread; publish worker results through an operation.");
        }
    }

    /// <summary>Per-id UTF-8 buffers for the pooled <c>ref string</c> text inputs.</summary>
    internal readonly TextFieldPool Text = new();

    // Context-owned, not frame-local: both successful and unsuccessful font searches are memoized.
    internal SystemFontFallbackState? SystemFontFallbacks;

    /// <summary>
    /// Whether the frame drawing right now has called <c>Ui.MarkReady</c>. Cleared at every
    /// <see cref="Reset"/>, so a frame that goes back to loading is not ready on the strength of
    /// an earlier frame's mark.
    /// </summary>
    internal bool FrameReady;

    /// <summary>
    /// Whether the latest completed frame was ready. Published at the very end of
    /// <c>EndFrame</c> — after CUI's deferred painters and the recorder are done — so a mark
    /// made from a painter counts for the frame being painted, and mid-frame a reader still
    /// sees the previous completed frame's verdict.
    /// </summary>
    internal bool LastFrameReady;

    /// <summary>
    /// The name table this surface published. Kept for two reasons: it is what keeps the table's
    /// unmanaged block alive while CUI holds the pointer, and it is the one that is asked for the
    /// new block when a name changed.
    /// </summary>
    internal Localization? Localization;

    /// <summary>The block native was last handed, so re-syncing an unchanged table is a no-op.</summary>
    internal nint LocalizationBlock;

    // A table that was disposed while published: native still reads its block, so the pointer is
    // cleared at the next boundary, and only then can the block go.
    private bool _localizationClear;

    // Blocks native may still be reading — replaced or orphaned during the frame just gone. They
    // are freed at the boundary that follows it, never inside the frame that dropped them.
    private readonly List<nint> _retiredBlocks = [];

    /// <summary>
    /// Frame start: tells the context which table to read, then frees the blocks only the frame
    /// that already presented could have been reading. Everything before this point in the frame
    /// sees the same table the rest of it does.
    /// </summary>
    internal void SyncLocalization(nint ctx)
    {
        if (_localizationClear)
        {
            Native.SetStrings(ctx, 0);
            _localizationClear = false;
        }

        if (Localization is { } table)
        {
            nint block = table.Publish();
            if (block != LocalizationBlock)
            {
                LocalizationBlock = block;
                Native.SetStrings(ctx, block);
            }
        }

        FreeRetired();
    }

    /// <summary>Keeps a replaced block until the frame that could still read it has painted.</summary>
    internal void Retire(nint block) => _retiredBlocks.Add(block);

    /// <summary>
    /// Takes the block of a table that is going away. Native reads it until the next boundary, so
    /// the pointer is cleared there and the block freed with the rest.
    /// </summary>
    internal void Orphan(Localization table, nint block)
    {
        if (!ReferenceEquals(Localization, table))
        {
            return;
        }

        Localization = null;
        LocalizationBlock = 0;
        _localizationClear = true;
        if (block != 0)
        {
            _retiredBlocks.Add(block);
        }
    }

    /// <summary>
    /// Lets the published table go when the surface is disposed, so the app may dispose it too.
    /// The context is already gone here, so there is nothing to tell native.
    /// </summary>
    internal void Release()
    {
        Released = true;
        // The native context is gone: invalidate handles without writing back through them.
        _styles = null;
        if (_drawingThis)
        {
            ExitDraw();
        }

        CloseWork();
        Localization?.Detach(this);
        Localization = null;
        LocalizationBlock = 0;
        _localizationClear = false;
        FrameReady = false;
        LastFrameReady = false;
        CaptionWindow = null;
        ComposedTitleBar = null;
        SystemFontFallbacks?.ReleaseAfterContextDestroyed();
        SystemFontFallbacks = null;
        Callbacks?.Release();
        Callbacks = null;
        Text.Clear();
        FreeRetired();
    }

    internal void Reset()
    {
        FrameReady = false;
        Painters.Clear();
        Callbacks?.Reset();
        CurrentReorderId = 0;
        ReorderDepth = 0;
        Text.BeginFrame();
    }
    internal PaintScope EnterPaint() => new(this);

    internal DrawScope EnterDraw(nint context, bool window)
    {
        // A modal OS resize can re-enter the same window callback. Only the outer draw owns
        // the boundary: no re-entrant completion delivery into a callback already on the stack.
        if (_drawingThis)
        {
            return default;
        }

        // A frame drawn with no CUI context - a bare recorder in a test - has no pointer to read,
        // so the press it could report cannot have started inside anything.
        if (context != 0)
        {
            TrackLeftPress(context);
        }

        _drawingThis = true;
        _drawBelow = _drawing;
        _drawing = this;
        WantsFrames = false;
        try
        {
            Work?.Drain();
            return new DrawScope(this, context, window);
        }
        catch
        {
            ExitDraw();
            throw;
        }
    }

    internal void CloseWork() => Work?.Close();

    /// <summary>True when the gesture this frame reports went down inside <paramref name="rect"/>.</summary>
    internal bool PressStartedInside(RectF rect) => _hasPress && Inside(rect, _pressX, _pressY);

    /// <summary>True while that same gesture still holds the left button.</summary>
    internal bool PressHoldingInside(RectF rect) => _held && PressStartedInside(rect);

    /// <summary>True when the left button came up inside <paramref name="rect"/> on this frame.</summary>
    internal bool ReleasedInside(RectF rect) => _released && Inside(rect, _releasedX, _releasedY);

    private static bool Inside(RectF rect, float x, float y) =>
        x >= rect.X && y >= rect.Y && x < rect.X + rect.W && y < rect.Y + rect.H;

    /// <summary>
    /// Follows the left button across frames, so a region can tell a press that landed on it from
    /// one that swept over it. The frame a release lands on keeps the gesture's origin (that is
    /// the frame a click is reported on); the frame after it forgets.
    /// </summary>
    private void TrackLeftPress(nint context)
    {
        NativeVec2 at = Native.MousePos(context);
        bool held = Native.MouseDown(context, MouseButton.Left) != 0;
        if (_released)
        {
            _released = false;
            _hasPress = false;
        }

        if (held && !_held && Native.MouseClicked(context, MouseButton.Left) != 0)
        {
            _pressX = at.X;
            _pressY = at.Y;
            _hasPress = true;
        }

        if (!held && _held)
        {
            _releasedX = at.X;
            _releasedY = at.Y;
            _released = true;
        }

        _held = held;
    }

    private void ExitDraw()
    {
        // Even a caller that forgot to dispose a scope must not style paint or the next frame.
        if (_styles is { Count: > 0 })
        {
            RestoreStyles();
        }

        // Explicit surfaces may finish out of order. Unlink only this one so ending the
        // first cannot replace the active second, or resurrect a frame that already ended.
        if (_drawing == this)
        {
            _drawing = _drawBelow;
        }
        else
        {
            for (UiFrameState? above = _drawing; above is not null; above = above._drawBelow)
            {
                if (above._drawBelow != this)
                {
                    continue;
                }

                above._drawBelow = _drawBelow;
                break;
            }
        }

        _drawBelow = null;
        _drawingThis = false;
    }

    internal bool HasStyleOverride => _styles is { Count: > 0 };

    internal unsafe StyleScope PushStyle(nint context)
    {
        // Painting tracks painter lookup for the whole native Run loop, not just paint.
        if (_drawing != this || InCanvasPainter)
        {
            throw new InvalidOperationException(
                "OverrideStyle requires the widget-building frame: call it inside Draw, not before the frame or in a paint callback");
        }

        NativeTheme* theme = (NativeTheme*)Native.ThemeGet(context);
        List<StyleSave> saves = _styles ??= [];
        int index = saves.Count;
        // An identity per opening, not just a depth: a copy of a closed scope must never
        // read, write or close the next override that reuses its stack slot.
        ulong id = ++_nextStyleId;
        saves.Add(new StyleSave(theme, *theme, id));
        return new StyleScope(this, index, id);
    }

    internal unsafe NativeTheme* StyleTheme(int index, ulong id, bool writable)
    {
        Span<StyleSave> saves = CollectionsMarshal.AsSpan(_styles);
        if ((uint)index >= (uint)saves.Length || saves[index].Id != id)
        {
            throw new InvalidOperationException("this style scope has closed");
        }

        if (writable && index != saves.Length - 1)
        {
            throw new InvalidOperationException("only the innermost OverrideStyle scope can be written");
        }

        return saves[index].Theme;
    }

    internal unsafe void PopStyle(int index, ulong id)
    {
        Span<StyleSave> saves = CollectionsMarshal.AsSpan(_styles);
        if ((uint)index >= (uint)saves.Length || saves[index].Id != id)
        {
            return;
        }

        if (index != saves.Length - 1)
        {
            throw new InvalidOperationException("OverrideStyle scopes close in the reverse order they opened");
        }

        saves[index].Restore();
        _styles!.RemoveAt(index);
    }

    private void RestoreStyles()
    {
        // All scopes in this stack target one context. The oldest snapshot is its original theme.
        CollectionsMarshal.AsSpan(_styles)[0].Restore();
        _styles!.Clear();
    }

    private readonly unsafe struct StyleSave(NativeTheme* theme, NativeTheme saved, ulong id)
    {
        internal readonly NativeTheme* Theme = theme;
        internal readonly ulong Id = id;
        internal void Restore() => *Theme = saved;
    }

    internal readonly struct DrawScope(UiFrameState frame, nint context, bool window) : IDisposable
    {
        public void Dispose()
        {
            if (frame is null)
            {
                return;
            }

            frame.ExitDraw();
            if (context == 0)
            {
                return;
            }

            // A manually driven surface only requests animation frames, never wall-clock
            // worker waits. Read demand once; a worker cannot touch the native context.
            float seconds = window ? frame.Work?.NextFrameSeconds ?? -1f : -1f;
            if (frame.WantsFrames || seconds == 0f)
            {
                Native.RequestRedraw(context);
            }
            else if (seconds > 0f)
            {
                Native.RequestWakeup(context, seconds);
            }
        }
    }

    private unsafe void FreeRetired()
    {
        if (_retiredBlocks.Count == 0)
        {
            return;
        }

        foreach (nint block in _retiredBlocks)
        {
            NativeMemory.Free((void*)block);
        }

        _retiredBlocks.Clear();
    }

    internal readonly ref struct PaintScope : IDisposable
    {
        private readonly UiFrameState? _previous;

        internal PaintScope(UiFrameState state)
        {
            _previous = _painting;
            _painting = state;
        }

        public void Dispose() => _painting = _previous;
    }
}

// The core owns the draw boundary, but only the optional hosting layer implements its work.
internal interface IFrameWork
{
    float NextFrameSeconds { get; }
    bool IsIdle { get; }
    void Drain();
    void Close();
}
