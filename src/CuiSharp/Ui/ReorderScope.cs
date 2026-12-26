using CuiSharp.Interop;

namespace CuiSharp;

/// <summary>A reorderable list. Use using; call Finish inside the body to observe a committed move.</summary>
public ref struct ReorderScope : IDisposable
{
    private nint _ui;
    private readonly UiFrameState _frame;
    private readonly ulong _nativeFrame;
    private readonly ulong _id;
    private readonly ulong _previousId;
    private readonly int _depth;
    private bool _changed;

    internal ReorderScope(nint ui, UiFrameState frame, scoped UiText id, uint nativeId)
    {
        _ui = ui;
        _frame = frame;
        _nativeFrame = Native.FrameCount(ui);
        _id = ++frame.NextReorderId;
        _previousId = frame.CurrentReorderId;
        _depth = ++frame.ReorderDepth;
        frame.CurrentReorderId = _id;
        WidgetRecorder.Push(ui, "Reorder", id, nativeId);
    }

    /// <summary>Closes once and reports whether CUI moved an item. The caller's order is already updated.</summary>
    /// <remarks>Nested lists finish in reverse order. A stale or copied closed handle never closes another list.</remarks>
    public bool Finish()
    {
        nint ui = _ui;
        if (ui == 0)
        {
            return _changed;
        }
        if (_frame.Released)
        {
            throw new ObjectDisposedException(nameof(ReorderScope));
        }
        if (Native.FrameCount(ui) != _nativeFrame)
        {
            throw new InvalidOperationException("A reorder scope belongs to the frame that opened it.");
        }
        if (_frame.ReorderDepth > _depth)
        {
            throw new InvalidOperationException("Reorder scopes close in the reverse order they opened.");
        }
        if (_frame.ReorderDepth < _depth || _frame.CurrentReorderId != _id)
        {
            _ui = 0;
            return _changed;
        }

        _ui = 0;
        _changed = Native.ReorderEnd(ui) != 0;
        WidgetRecorder.Pop();
        _frame.CurrentReorderId = _previousId;
        _frame.ReorderDepth--;
        return _changed;
    }

    /// <summary>Closes an open list, including on exceptions; nothing is touched after its context is destroyed.</summary>
    public void Dispose()
    {
        if (_ui == 0 || _frame.Released)
        {
            return;
        }
        // A late using must not end another frame's list; explicit Finish diagnoses this misuse.
        if (Native.FrameCount(_ui) == _nativeFrame)
        {
            Finish();
        }
    }
}
