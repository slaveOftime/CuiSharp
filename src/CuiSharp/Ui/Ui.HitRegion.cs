using CuiSharp.Interop;

namespace CuiSharp;

/// <summary>Optional semantic and input details for a custom-drawn <see cref="Ui.HitRegion(UiText, RectF, HitRegionOpts)"/>.</summary>
public readonly struct HitRegionOpts
{
    /// <summary>The label exposed to queries and assistive tooling; defaults to the id.</summary>
    public string? Label { get; init; }

    /// <summary>A semantic role such as <c>button</c>, <c>gridcell</c>, <c>event</c>, or a custom role name.</summary>
    public string? Role { get; init; }

    /// <summary>A tooltip or extra description.</summary>
    public string? Tooltip { get; init; }

    /// <summary>Additional observed state, such as <see cref="SemanticState.Selected"/>.</summary>
    public SemanticState State { get; init; }

    /// <summary>The value a custom control holds this frame, when it has one.</summary>
    public string? Value { get; init; }

    /// <summary>Optional callback invoked on a left-click inside the region. Pure semantic reporting does not require it.</summary>
    public Action? OnClick { get; init; }

    /// <summary>Optional callback invoked while the left button is held inside the region. Pure semantic reporting does not require it.</summary>
    public Action? OnDrag { get; init; }
}

/// <summary>What happened inside a custom hit region this frame.</summary>
public readonly struct HitRegionResult
{
    /// <summary>A left-click happened inside the region.</summary>
    public bool Clicked { get; init; }

    /// <summary>The left button is held inside the region.</summary>
    public bool Dragging { get; init; }
}

public unsafe partial struct Ui
{
    /// <summary>
    /// Registers a custom-drawn hit target and semantic node for this frame. Call inside or outside a canvas;
    /// <paramref name="rect"/> is in window logical points. The region is not hit-tested twice by app code.
    /// </summary>
    public HitRegionResult HitRegion(UiText id, RectF rect, HitRegionOpts o = default)
    {
        // Decoding the id and parsing the role are only needed when a recorder is attached.
        // A frame that records nothing must not allocate a string per region.
        bool record = WidgetRecorder.IsCapturing;
        string idText = record ? Decode(id) : "";
        UiText label = string.IsNullOrWhiteSpace(o.Label) ? id : o.Label;
        string? roleName = record && o.Role is { Length: > 0 } role ? role : null;
        SemanticRole? semanticRole = null;
        if (roleName is not null && SemanticRoles.TryParse(roleName, out SemanticRole parsed))
        {
            semanticRole = parsed;
        }

        bool inside = Contains(rect, MousePosition);
        bool clicked = inside && MouseClicked(MouseButton.Left);
        bool dragging = inside && MouseDown(MouseButton.Left);
        if (record)
        {
            WidgetRecorder.NoteRegion(
                Handle, "HitRegion", label, rect, o.State, semanticRole, roleName, o.Value, o.Tooltip, idText);
        }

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

    /// <summary>Records a custom-drawn semantic node without making it an input target.</summary>
    public void Semantic(
        string kind, UiText label, RectF rect, SemanticState state = SemanticState.None,
        string? role = null, string? value = null, string? tooltip = null, string? automationId = null)
    {
        string? roleName = role is { Length: > 0 } named ? named : null;
        SemanticRole? parsedRole = null;
        if (roleName is not null && SemanticRoles.TryParse(roleName, out SemanticRole parsed))
        {
            parsedRole = parsed;
        }

        WidgetRecorder.NoteRegion(Handle, kind, label, rect, state, parsedRole, roleName, value, tooltip, automationId);
    }

    private static string Decode(UiText text)
    {
        nint pointer = text.GetPointer(out int length);
        return length == 0 ? "" : System.Text.Encoding.UTF8.GetString((byte*)pointer, length);
    }

    private static bool Contains(RectF rect, (float X, float Y) p) =>
        p.X >= rect.X && p.Y >= rect.Y && p.X < rect.X + rect.W && p.Y < rect.Y + rect.H;
}
