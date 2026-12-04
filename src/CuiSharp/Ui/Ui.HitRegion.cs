using CuiSharp.Interop;

namespace CuiSharp;

/// <summary>
/// What a custom-drawn region is and what it reports, for
/// <see cref="Ui.HitRegion(UiText, RectF, HitRegionOpts)"/> and <see cref="Ui.Semantic(string, UiText, RectF, HitRegionOpts)"/>.
/// </summary>
/// <remarks>
/// The text fields are managed strings, exactly like every generated option struct: a per-frame
/// label belongs in the frame arena through a widget's own <c>UiText</c> parameter, and a region's
/// label is what a query matches on, so one copy per region is the price of asking for one.
/// </remarks>
public readonly struct HitRegionOpts
{
    /// <summary>The label queries and assistive tooling read; the region's id when null.</summary>
    public string? Label { get; init; }

    /// <summary>
    /// The role to record instead of the one the kind maps to, e.g. <see cref="SemanticRole.GridCell"/>
    /// for a cell of a canvas-drawn grid. Leave it null and the kind decides.
    /// </summary>
    public SemanticRole? Role { get; init; }

    /// <summary>A tooltip or extra description.</summary>
    public string? Tooltip { get; init; }

    /// <summary>Additional observed state, such as <see cref="SemanticState.Selected"/>.</summary>
    public SemanticState State { get; init; }

    /// <summary>The value a custom control holds this frame, when it has one.</summary>
    public string? Value { get; init; }

    /// <summary>Optional callback invoked on a left-click inside the region. Pure semantic reporting does not require it.</summary>
    public Action? OnClick { get; init; }

    /// <summary>Optional callback invoked while a drag that began inside the region holds the left button.</summary>
    public Action? OnDrag { get; init; }
}

/// <summary>What happened inside a custom hit region this frame.</summary>
public readonly struct HitRegionResult
{
    /// <summary>A left press that began inside the region was released inside it on this frame.</summary>
    public bool Clicked { get; init; }

    /// <summary>The left button is held by a press that began inside the region, wherever the pointer is now.</summary>
    public bool Dragging { get; init; }
}

public unsafe partial struct Ui
{
    /// <summary>
    /// Registers a custom-drawn hit target and the semantic node that describes it, for a control
    /// the app draws itself: a week-calendar event, a month cell, a heat-map square. Call it inside
    /// or outside a canvas; <paramref name="rect"/> is in window logical points, the units the
    /// pointer and every recorded rectangle use.
    /// </summary>
    /// <remarks>
    /// The answer is what the region saw, so the app does not hit-test the same rectangle a second
    /// time. A gesture belongs to the region it began in: <see cref="HitRegionResult.Clicked"/> is a
    /// press released on the same region - the frame a <c>dotnet cui click</c> reports - and
    /// <see cref="HitRegionResult.Dragging"/> stays true for the whole drag, so dragging an event
    /// across a week does not press every cell it passes over.
    /// </remarks>
    public HitRegionResult HitRegion(UiText id, RectF rect, HitRegionOpts o = default)
    {
        // Recorded as frame memory, decoded once the frame ends: the id is a UiText that already
        // lives in the arena, and copying it here would make the frame that drew it allocate.
        WidgetRecorder.NoteRegion(
            Handle, "HitRegion", Label(id, o.Label), rect, o.State, o.Role, o.Value, o.Tooltip, id);

        // A region inside a ui.Disabled scope takes no input, exactly as the widget it stands in
        // for would not. The node is still recorded, with the state that scope already implies.
        bool takesInput = Native.IsDisabled(Handle) == 0;
        bool clicked = takesInput && _frame.PressStartedInside(rect) && _frame.ReleasedInside(rect);
        bool dragging = takesInput && _frame.PressHoldingInside(rect);
        if (clicked)
        {
            o.OnClick?.Invoke();
        }

        if (dragging)
        {
            o.OnDrag?.Invoke();
        }

        return new HitRegionResult { Clicked = clicked, Dragging = dragging };
    }

    /// <summary>
    /// Records a node for what the app drew by hand without making it an input target: a legend
    /// entry, a caption over a canvas, a cell whose clicks are handled by the canvas as a whole.
    /// </summary>
    /// <param name="kind">What drew it, in the words a query names: <c>Semantic("HeatCell", …)</c>.</param>
    /// <param name="id">The stable id, also the label when <see cref="HitRegionOpts.Label"/> is null.</param>
    /// <param name="rect">Where it was drawn, in window logical points.</param>
    /// <param name="o">Role, state, value and tooltip; no callbacks, because nothing is hit-tested.</param>
    public void Semantic(string kind, UiText id, RectF rect, HitRegionOpts o = default) =>
        WidgetRecorder.NoteRegion(
            Handle, kind, Label(id, o.Label), rect, o.State, o.Role, o.Value, o.Tooltip, id);

    private static UiText Label(UiText id, string? label) =>
        string.IsNullOrWhiteSpace(label) ? id : label;
}
