using System.Runtime.CompilerServices;
using CuiSharp.Interop;

namespace CuiSharp;

/// <summary>
/// One thing a frame recorded: a control, or a container the app gave an id, with the text that
/// names it and where it was laid out.
/// </summary>
/// <remarks>
/// This is what a test finds a control by. A label is often the only stable name an app gives a
/// widget, so <see cref="Text"/> is the id when the widget takes one and the label when it does
/// not.
/// </remarks>
public readonly struct SemanticWidget
{
    /// <summary>The wrapper's name: <c>Button</c>, <c>Input</c>, <c>Card</c>.</summary>
    public readonly string Kind;

    /// <summary>The widget's id, or its label when it has no id.</summary>
    public readonly string Text;

    /// <summary>Where it was laid out, in points, in the frame that produced it.</summary>
    public readonly RectF Rect;

    /// <summary>
    /// How many containers were open around it: 0 for a widget at the top of the frame, 1 for
    /// one inside a card, and so on.
    /// </summary>
    public readonly int Depth;

    /// <summary>True for a container that recorded itself because the app named it.</summary>
    public readonly bool IsContainer;

    /// <summary>
    /// The id CUI laid this widget out under. Stable while the widget exists, and unrelated to
    /// the text, so it is what a test can hold on to when the label is translated.
    /// </summary>
    public readonly uint Id;

    /// <summary>
    /// True when the recorded id is one CUI laid this very widget out under — a container id its
    /// begin call returned, an id derived the way CUI derives it, or a kind proven to publish its
    /// own id as the last id. False means the id may be someone else's, so the rect is a hint
    /// about where to look, not a fact about this widget.
    /// </summary>
    public readonly bool HasOwnRect;

    /// <summary>
    /// True when the app supplied the rectangle itself (a custom hit region), so it is a fact
    /// even though CUI gave the node no id to read a layout rectangle from.
    /// </summary>
    internal readonly bool HasExplicitRect;

    /// <summary>
    /// True when CUI draws this widget on a floating layer of its own — a dialog, popover, menu,
    /// tooltip, toast or tour. The recorded nesting still shows where the app drew it, but its
    /// geometry belongs to its own layer, not to the containers it is nested under.
    /// </summary>
    public readonly bool Detached;

    /// <summary>
    /// Which native layout layer the widget was drawn on: the frame's own is 0, and each open
    /// floating scope — named or not — raises it. Two nodes share a layout only when they
    /// share a layer, so a dialog's buttons are never their nesting column's content.
    /// </summary>
    internal readonly int Layer;

    /// <summary>A stable id from a <c>ui.Id</c> or <c>ui.Automation</c> scope, or null.</summary>
    public readonly string? AutomationId;

    /// <summary>The value the control held this frame, when it exposes one.</summary>
    public readonly string? Value;

    /// <summary>The state observed while the control was drawn.</summary>
    public readonly SemanticState State;

    /// <summary>An explicit semantic role, overriding the default for <see cref="Kind"/>.</summary>
    public readonly SemanticRole? Role;

    /// <summary>A tooltip or extra description, when one was recorded.</summary>
    public readonly string? Tooltip;

    internal SemanticWidget(
        string kind, string text, RectF rect, int depth, bool container, uint id,
        bool hasOwnRect, bool detached, int layer, string? automationId = null,
        string? value = null, SemanticState state = SemanticState.None,
        SemanticRole? role = null, string? tooltip = null, bool hasExplicitRect = false)
    {
        Kind = kind;
        Text = text;
        Rect = rect;
        Depth = depth;
        IsContainer = container;
        Id = id;
        HasOwnRect = hasOwnRect;
        HasExplicitRect = hasExplicitRect;
        Detached = detached;
        Layer = layer;
        AutomationId = automationId;
        Value = value;
        State = state;
        Role = role;
        Tooltip = tooltip;
    }

    /// <summary>The point at the middle: where a simulated click goes.</summary>
    public (float X, float Y) Center => (Rect.X + (Rect.W / 2f), Rect.Y + (Rect.H / 2f));

    /// <summary>True when the point is inside it.</summary>
    public bool Contains(float x, float y) =>
        x >= Rect.X && y >= Rect.Y && x < Rect.X + Rect.W && y < Rect.Y + Rect.H;

    /// <summary>The kind and the text, e.g. <c>Button "Save"</c>.</summary>
    public override string ToString() => Text.Length == 0 ? Kind : $"{Kind} \"{Text}\"";
}

/// <summary>
/// The entry point every wrapper calls to record what it drew, and the switch that turns that
/// recording on for a surface.
/// </summary>
/// <remarks>
/// <para>
/// Off by default, and off costs one inlined null test: the wrappers call <see cref="Note(nint, string, UiText)"/>,
/// which returns before it touches its arguments while no surface is recording. Attaching a
/// recorder to a <see cref="CuiSurface"/> turns it on for the frames that surface draws and for
/// nothing else — two surfaces on one thread keep their own frames.
/// </para>
/// <para>
/// CUI records a widget's rectangle when the frame's layout runs, so a widget reports its text
/// while the frame is built and the rectangle is read at <c>EndFrame</c>. That is also why the
/// first frame a test draws already has usable rectangles.
/// </para>
/// </remarks>
public static class WidgetRecorder
{
    [ThreadStatic] private static FrameRecorder? _current;

    /// <summary>How many surfaces on this thread are recording; > 0 means <see cref="Note(nint, string, UiText)"/> works.</summary>
    [ThreadStatic] private static int _recording;

    /// <summary>True while some surface on this thread records what it draws.</summary>
    public static bool Enabled => _recording > 0;

    /// <summary>True inside a frame that is actually collecting records on this thread.</summary>
    internal static bool IsCapturing => _current is not null;

    /// <summary>
    /// Called by every generated wrapper (and by the hand-written ones) with the text that
    /// identifies the widget.
    /// </summary>
    /// <remarks>
    /// The kind is an interned literal the wrapper passes. Nothing is copied here: the text is
    /// frame memory, and it is decoded when the frame ends, so recording never makes a frame
    /// allocate.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Note(nint ui, string kind, UiText text)
    {
        FrameRecorder? frame = _current;
        if (frame is null)
        {
            return;
        }

        frame.Note(ui, kind, text);
    }

    /// <summary>Records the state of a control that exposes no separate value.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Note(nint ui, string kind, UiText text, SemanticState state)
    {
        FrameRecorder? frame = _current;
        if (frame is null)
        {
            return;
        }

        frame.Note(ui, kind, text, state);
    }

    /// <summary>
    /// Records a custom-drawn semantic region with an explicit rectangle, for canvases and custom controls.
    /// </summary>
    /// <remarks>
    /// <paramref name="automationId"/> is frame memory, decoded with every other label once the
    /// frame ends: it is the id the app already passed as a <see cref="UiText"/>, and copying it
    /// here would make the frame that drew the region allocate.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void NoteRegion(
        nint ui, string kind, UiText text, RectF rect, SemanticState state = SemanticState.None,
        SemanticRole? role = null, string? value = null, string? tooltip = null, UiText automationId = default)
    {
        FrameRecorder? frame = _current;
        if (frame is null)
        {
            return;
        }

        frame.NoteRegion(ui, kind, text, rect, state, role, value, tooltip, automationId);
    }

    /// <summary>Records a text value, e.g. an input's current text.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void NoteValue(nint ui, string kind, UiText text, string value, SemanticState state = SemanticState.None)
    {
        FrameRecorder? frame = _current;
        if (frame is null)
        {
            return;
        }

        frame.NoteValue(ui, kind, text, value, state);
    }

    /// <summary>Records a numeric value; formatting happens after the draw, not in the frame.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void NoteValue(nint ui, string kind, UiText text, double value, SemanticState state = SemanticState.None)
    {
        FrameRecorder? frame = _current;
        if (frame is null)
        {
            return;
        }

        frame.NoteValue(ui, kind, text, value, state);
    }

    /// <summary>Records a boolean value, e.g. a checkbox's on/off.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void NoteValue(nint ui, string kind, UiText text, bool value, SemanticState state = SemanticState.None)
    {
        FrameRecorder? frame = _current;
        if (frame is null)
        {
            return;
        }

        frame.NoteValue(ui, kind, text, value, state);
    }

    /// <summary>
    /// Whether the surface drawing right now is enabled before a container's <c>begin</c> runs.
    /// A menu's <c>begin</c> draws its trigger in the flow and then opens the popup, which pushes
    /// <c>disabled</c> while the popup animates closed; reading the flag first keeps the trigger's
    /// own state instead of the closing popup's. Costs nothing while recording is off.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsEnabled(nint ui) => _current is not null && Native.IsDisabled(ui) == 0;

    /// <summary>
    /// Records the trigger a container's own <c>begin</c> drew before opening its body.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void NoteTrigger(nint ui, string kind, UiText text, bool enabled, bool bodyBuilt)
    {
        FrameRecorder? frame = _current;
        if (frame is null)
        {
            return;
        }

        frame.NoteTrigger(ui, kind, text, enabled, bodyBuilt);
    }

    /// <summary>
    /// A button applies its own disabled option only inside the native call, so record that
    /// option separately from the surrounding disabled scope.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Note(nint ui, string kind, UiText text, bool selfDisabled)
    {
        FrameRecorder? frame = _current;
        if (frame is null)
        {
            return;
        }

        frame.Note(ui, kind, text, selfDisabled);
    }

    /// <summary>
    /// Called by the wrapper of a widget CUI builds only when it is given items (a toggle group).
    /// <paramref name="itemCount"/> is what native's "no items, no widget" return turns on, and it
    /// is the only evidence that this call built anything: the last id proves nothing, because
    /// <c>cui_make_id</c> hashes only the text after <c>###</c>, so a widget drawn before this one
    /// can leave behind exactly the id this widget's name hashes to.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Note(nint ui, string kind, UiText text, int itemCount)
    {
        FrameRecorder? frame = _current;
        if (frame is null)
        {
            return;
        }

        frame.Note(ui, kind, text, itemCount, SemanticState.None);
    }

    /// <summary>
    /// Called by the wrappers whose widget draws one control per item (a tab strip, a segmented
    /// control): the strip is a container and each item is a control a test can click.
    /// </summary>
    /// <param name="ui">The frame.</param>
    /// <param name="kind">The wrapper: <c>Tabs</c>, <c>Segmented</c>.</param>
    /// <param name="item">What one item is called: <c>Tab</c>, <c>Segment</c>.</param>
    /// <param name="id">The widget's id, which its items' ids are derived from.</param>
    /// <param name="items">The item labels, in order.</param>
    /// <param name="selected">The item that is selected, or -1.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void NoteItems(nint ui, string kind, string item, UiText id, ReadOnlySpan<string> items, int selected)
    {
        FrameRecorder? frame = _current;
        if (frame is null)
        {
            return;
        }

        frame.NoteItems(ui, kind, item, id, items, selected);
    }

    /// <summary>A container opened; the widgets drawn from here on sit inside it.</summary>
    /// <remarks>
    /// <paramref name="nativeId"/> is the id CUI returned for this container when its begin
    /// reports one; <paramref name="deriveNamedId"/> marks a container whose id CUI derives
    /// purely from the name (cui_make_id) although its begin returns void. <paramref name="extraState"/>
    /// is state the container itself reports before its body draws, such as a disclosure being open.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Push(nint ui, string kind, string? id, uint? nativeId = null, bool deriveNamedId = false, SemanticState extraState = SemanticState.None)
    {
        FrameRecorder? frame = _current;
        if (frame is null)
        {
            return;
        }

        frame.Push(ui, kind, id, nativeId, deriveNamedId, extraState);
    }

    /// <summary>A container opened under a markup id, which is the name most of them take.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Push(nint ui, string kind, UiText id, uint? nativeId = null, bool deriveNamedId = false, SemanticState extraState = SemanticState.None)
    {
        FrameRecorder? frame = _current;
        if (frame is null)
        {
            return;
        }

        frame.Push(ui, kind, id, nativeId, deriveNamedId, extraState);
    }

    /// <summary>Records the stable automation id for the widgets drawn inside a scope.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void PushAutomation(nint ui, UiText id)
    {
        FrameRecorder? frame = _current;
        if (frame is null)
        {
            return;
        }

        frame.PushAutomation(id);
    }

    /// <summary>Records an integer automation id, e.g. one row key.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void PushAutomation(nint ui, int key)
    {
        FrameRecorder? frame = _current;
        if (frame is null)
        {
            return;
        }

        frame.PushAutomation(key);
    }

    /// <summary>Closes the innermost automation id scope.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void PopAutomation(nint ui)
    {
        FrameRecorder? frame = _current;
        if (frame is null)
        {
            return;
        }

        frame.PopAutomation();
    }

    /// <summary>
    /// A container closed. Counted even when nothing is recording: a scope may be disposed by a
    /// path that never opened it, and the counter is per frame anyway.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Pop()
    {
        FrameRecorder? frame = _current;
        if (frame is null)
        {
            return;
        }

        frame.Pop();
    }

    /// <summary>Starts or stops recording for <paramref name="recorder"/>'s surface.</summary>
    internal static void Attach(FrameRecorder recorder, bool enabled)
    {
        if (recorder.Attached == enabled)
        {
            return;
        }

        recorder.Attached = enabled;
        _recording += enabled ? 1 : -1;
        if (enabled)
        {
            return;
        }

        // A surface that stopped recording has no frame to report: keeping the old one would let
        // a test read controls from a frame it never recorded.
        recorder.Reset();
        if (ReferenceEquals(_current, recorder))
        {
            _current = null;
        }
    }

    /// <summary>
    /// Makes <paramref name="recorder"/> the one the wrappers talk to, and starts its frame. The
    /// previous one comes back at <see cref="EndFrame"/>, so a surface inside a surface still
    /// records into the surface that is drawing.
    /// </summary>
    internal static FrameRecorder? BeginFrame(FrameRecorder recorder)
    {
        if (!recorder.Attached)
        {
            return null;
        }

        FrameRecorder? previous = _current;
        _current = recorder;
        recorder.Begin();
        return previous;
    }

    /// <summary>Publishes the frame that just ended and hands the wrappers back to the caller.</summary>
    internal static void EndFrame(FrameRecorder recorder, FrameRecorder? previous, nint ui)
    {
        if (!ReferenceEquals(_current, recorder))
        {
            return;
        }

        recorder.End(ui);
        _current = previous;
    }
}

/// <summary>
/// One surface's recording of one frame: the widgets it drew and the order they nest in.
/// </summary>
/// <remarks>
/// Owned by a <see cref="CuiSurface"/>, not by the thread, so two apps in one test do not read
/// each other's frames and disposing one does not switch the other off.
/// </remarks>
internal sealed class FrameRecorder
{
    /// <summary>
    /// One widget, with its text still unpicked. The text of a widget is frame memory, so it is
    /// decoded once at <see cref="End"/>: decoding inside the frame would make the frame allocate,
    /// and a page whose own numbers read 0 B has to read 0 B here too.
    /// </summary>
    private readonly struct Pending
    {
        internal readonly string Kind;
        internal readonly nint Pointer;
        internal readonly int Length;
        internal readonly string? Text;
        internal readonly uint Id;
        internal readonly int Depth;
        internal readonly bool Container;
        internal readonly bool OwnRect;
        internal readonly bool Detached;
        internal readonly int Layer;
        internal readonly AutomationRef Automation;
        internal readonly string? TextValue;
        internal readonly double? NumberValue;
        internal readonly bool? BoolValue;
        internal readonly SemanticState State;
        internal readonly SemanticRole? Role;
        internal readonly string? Tooltip;
        internal readonly RectF? ExplicitRect;

        // The region's own id, as frame memory: an explicit one beats the automation id the
        // scopes pushed, and both are decoded together at End.
        internal readonly AutomationRef AutomationId;

        internal Pending(
            string kind, nint pointer, int length, string? text, uint id, int depth, bool container,
            bool ownRect, bool detached, int layer, AutomationRef automation = default,
            string? textValue = null, double? numberValue = null, bool? boolValue = null,
            SemanticState state = SemanticState.None, SemanticRole? role = null,
            string? tooltip = null, RectF? explicitRect = null, AutomationRef automationId = default)
        {
            Kind = kind;
            Pointer = pointer;
            Length = length;
            Text = text;
            Id = id;
            Depth = depth;
            Container = container;
            OwnRect = ownRect;
            Detached = detached;
            Layer = layer;
            Automation = automation;
            TextValue = textValue;
            NumberValue = numberValue;
            BoolValue = boolValue;
            State = state;
            Role = role;
            Tooltip = tooltip;
            ExplicitRect = explicitRect;
            AutomationId = automationId;
        }

        /// <summary>Already a managed string, or a copy of the frame arena.</summary>
        internal string Decode() => Text ?? (Length == 0 ? "" : FromUtf8(Pointer, Length));
    }

    /// <summary>
    /// The automation id a widget was drawn under, kept as frame memory until the tree is built.
    /// A string scope carries a pointer and a length; an integer scope (<c>ui.Id(42)</c>,
    /// <c>ui.Keyed</c>) carries the number, which is formatted at the same boundary.
    /// </summary>
    private readonly struct AutomationRef(nint pointer, int length, string? text, int? key)
    {
        internal readonly string Decode() => text ?? (key is { } number
            ? "#" + number.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : length == 0 ? "" : FromUtf8(pointer, length));

        internal readonly bool IsEmpty => length == 0 && text is null && key is null;
    }

    private readonly List<Pending> _pending = [];
    private readonly List<SemanticWidget> _entries = [];
    private readonly List<SemanticWidget> _controls = [];
    private readonly List<AutomationRef> _automation = [];
    private int _depth;

    /// <summary>A recording path that does not know how many items native was given.</summary>
    private const int UnknownItemCount = -1;

    // The native layout layer the widgets drawn right now belong to: a floating scope raises
    // it for everything drawn inside, named or not, because cui__float_begin detaches the
    // whole layer whether or not the app gave the scope a name. Each open depth remembers
    // the layer outside it, so Pop restores it even for a scope that recorded no entry. The
    // table has one entry per depth CUI nests layouts (CUI_PARENT_STACK), is allocated with
    // the recorder, and so costs a recording frame nothing.
    private int _layer;
    private readonly int[] _layerAtDepth = new int[GeometryProvenance.MaxNativeLayoutDepth];

    // Deeper than the table, and the recorder cannot save what to go back to, so it claims no
    // layer at all: every scope below moves to a number nothing else has ever used. A lost
    // boundary then costs an ancestor a union, it never lends a floating body to a flow's bounds.
    private int _unknownLayer;

    /// <summary>Whether this surface records; kept by <see cref="WidgetRecorder"/>.</summary>
    internal bool Attached { get; set; }

    /// <summary>Every entry of the frame that ended last, containers included, in drawing order.</summary>
    internal IReadOnlyList<SemanticWidget> Entries => _entries;

    /// <summary>Only the controls of the frame that ended last.</summary>
    internal IReadOnlyList<SemanticWidget> Controls => _controls;

    /// <summary>Forgets what was recorded, so nothing stale is offered as a frame.</summary>
    internal void Reset()
    {
        _pending.Clear();
        _entries.Clear();
        _controls.Clear();
        _automation.Clear();
        _depth = 0;
        _layer = 0;
        _unknownLayer = 0;
    }

    internal void Begin()
    {
        _pending.Clear();
        // A scope the caller leaked would otherwise indent the rest of the app.
        _depth = 0;
        _layer = 0;
        _unknownLayer = 0;
        _entries.Clear();
        _controls.Clear();
        _automation.Clear();
    }

    /// <summary>The innermost non-empty automation id, or default.</summary>
    private AutomationRef CurrentAutomation
    {
        get
        {
            for (int i = _automation.Count - 1; i >= 0; i--)
            {
                if (!_automation[i].IsEmpty)
                {
                    return _automation[i];
                }
            }

            return default;
        }
    }

    internal void PushAutomation(UiText id)
    {
        nint pointer = id.GetPointer(out int length);
        _automation.Add(new AutomationRef(pointer, length, null, null));
    }

    internal void PushAutomation(int key) => _automation.Add(new AutomationRef(0, 0, null, key));

    internal void PopAutomation()
    {
        if (_automation.Count > 0)
        {
            _automation.RemoveAt(_automation.Count - 1);
        }
    }

    /// <summary>
    /// Copies every pending label out of the frame arena into a managed string, once, at the
    /// caller's word. A <see cref="CuiSurface"/> decodes at <see cref="End"/> because it ends the
    /// frame before the arena is reused; a live window cannot — CUI ends its own frames, and the
    /// arena is reset before the next managed point, so the capture seals at the end of the draw
    /// callback and lets <see cref="End"/> decode the copies.
    /// </summary>
    internal void SealPendingText()
    {
        for (int i = 0; i < _pending.Count; i++)
        {
            Pending widget = _pending[i];
            if ((widget.Text is null && widget.Length > 0) || !widget.Automation.IsEmpty || !widget.AutomationId.IsEmpty)
            {
                _pending[i] = new Pending(
                    widget.Kind, 0, 0, widget.Decode(), widget.Id, widget.Depth,
                    widget.Container, widget.OwnRect, widget.Detached, widget.Layer,
                    Seal(widget.Automation), widget.TextValue, widget.NumberValue,
                    widget.BoolValue, widget.State, widget.Role, widget.Tooltip,
                    widget.ExplicitRect, Seal(widget.AutomationId));
            }
        }
    }

    private static AutomationRef Seal(AutomationRef automation) =>
        automation.IsEmpty ? default : new AutomationRef(0, 0, automation.Decode(), null);

    private static SemanticState Enabled(nint ui) =>
        Native.IsDisabled(ui) == 0 ? SemanticState.Enabled : SemanticState.None;

    /// <summary>
    /// Opens a scope's layer bookkeeping: a floating kind raises the layer for its whole body
    /// and returns true, so even an unnamed dialog is a boundary the frame ends at. Every depth
    /// CUI can nest is tracked; past that the scope gets a layer of its own, because the honest
    /// answer there is "not the flow's" rather than a restored value the recorder lost.
    /// </summary>
    private bool OpenLayer(string kind)
    {
        bool floating = GeometryProvenance.IsFloating(kind);
        if (_depth < _layerAtDepth.Length)
        {
            _layerAtDepth[_depth] = _layer;
            if (floating)
            {
                _layer++;
            }
        }
        else
        {
            _layer = --_unknownLayer;
        }

        return floating;
    }

    internal void Push(nint ui, string kind, string? id, uint? nativeId = null, bool deriveNamedId = false, SemanticState extraState = SemanticState.None)
    {
        bool floating = OpenLayer(kind);
        if (!string.IsNullOrEmpty(id))
        {
            // The container's own native id when its begin reported one (a box - even an
            // explicit 0 there stays 0, so no stale last_id is ever borrowed), else the pure
            // cui_make_id of the app's name when that is how CUI derives it (a named scroll),
            // else the last_id the container set for itself - which is this container's own id
            // only for the kinds GeometryProvenance has read and proven (a card).
            uint native = ContainerId(ui, kind, id, nativeId, deriveNamedId, out bool own);
            _pending.Add(new Pending(
                kind, default, 0, id, native, _depth, container: true,
                own, floating, _layer, CurrentAutomation,
                state: Enabled(ui) | extraState));
        }
        _depth++;
    }

    internal void Push(nint ui, string kind, UiText id, uint? nativeId = null, bool deriveNamedId = false, SemanticState extraState = SemanticState.None)
    {
        bool floating = OpenLayer(kind);
        nint pointer = id.GetPointer(out int length);
        if (length > 0)
        {
            uint native = ContainerId(ui, kind, pointer, nativeId, deriveNamedId, out bool own);
            _pending.Add(new Pending(
                kind, pointer, length, null, native, _depth, container: true,
                own, floating, _layer, CurrentAutomation,
                state: Enabled(ui) | extraState));
        }
        _depth++;
    }

    /// <summary>
    /// The id CUI laid a named container out under, and whether that id is this container's own.
    /// </summary>
    private static uint ContainerId(nint ui, string kind, nint pointer, uint? nativeId, bool deriveNamedId, out bool own)
    {
        if (nativeId is not null || deriveNamedId)
        {
            own = true;
            return nativeId ?? Native.MakeId(ui, pointer);
        }

        // A container upstream names with its own title and never publishes as last_id - an
        // accordion's header, an expandable card's - is laid out under cui_make_id(title) folded
        // with a constant of its own. Deriving it here is what gives the header a readable
        // rectangle and a click target that lands on the control rather than on nothing.
        if (GeometryProvenance.NameIdSalt(kind) is { } salt)
        {
            own = true;
            return Native.MakeId(ui, pointer) ^ salt;
        }

        // Otherwise it is the last id a container set for itself - which is this container's own
        // only for the kinds GeometryProvenance has read and proven (a card).
        own = GeometryProvenance.HasOwnLastId(kind);
        return Native.LastId(ui);
    }

    /// <summary>The same answer for a container whose name is a managed string.</summary>
    private static uint ContainerId(nint ui, string kind, string id, uint? nativeId, bool deriveNamedId, out bool own)
    {
        if (nativeId is not null || deriveNamedId || GeometryProvenance.NameIdSalt(kind) is not null)
        {
            return ContainerId(ui, kind, Utf8.Get(id), nativeId, deriveNamedId, out own);
        }

        own = GeometryProvenance.HasOwnLastId(kind);
        return Native.LastId(ui);
    }

    internal void Pop()
    {
        if (_depth == 0)
        {
            return;
        }

        _depth--;
        if (_depth < _layerAtDepth.Length)
        {
            _layer = _layerAtDepth[_depth];
        }
        else
        {
            _layer = --_unknownLayer;
        }
    }

    internal void Note(nint ui, string kind, UiText text) => Note(ui, kind, text, UnknownItemCount, SemanticState.None);

    internal void Note(nint ui, string kind, UiText text, SemanticState state) =>
        Note(ui, kind, text, UnknownItemCount, state);

    internal void Note(nint ui, string kind, UiText text, bool selfDisabled) =>
        Note(ui, kind, text, UnknownItemCount, selfDisabled: selfDisabled);

    internal void NoteTrigger(nint ui, string kind, UiText text, bool enabled, bool bodyBuilt)
    {
        nint pointer = text.GetPointer(out int length);
        if (length == 0)
        {
            return;
        }

        // cui_menu_begin draws the trigger under the caller's disabled state, then calls
        // cui__popup_begin, which pushes disabled = true when the popup is only fading out
        // (!p->open). So an enabled trigger whose begin left the context enabled has genuinely
        // opened its popup; one whose begin disabled the context is already closed and animating out.
        SemanticState state = enabled
            ? SemanticState.Enabled | (bodyBuilt && Native.IsDisabled(ui) == 0 ? SemanticState.Expanded : SemanticState.None)
            : SemanticState.None;
        _pending.Add(new Pending(
            kind, pointer, length, null, Native.LastId(ui), _depth, container: false,
            GeometryProvenance.HasOwnLastId(kind), GeometryProvenance.IsFloating(kind),
            _layer, CurrentAutomation, state: state));
    }

    internal void NoteRegion(
        nint ui, string kind, UiText text, RectF rect, SemanticState state, SemanticRole? role,
        string? value, string? tooltip, UiText automationId)
    {
        nint pointer = text.GetPointer(out int length);
        if (length == 0)
        {
            return;
        }

        AutomationRef id = default;
        if (!automationId.IsEmpty)
        {
            nint idPointer = automationId.GetPointer(out int idLength);
            id = new AutomationRef(idPointer, idLength, null, null);
        }

        _pending.Add(new Pending(
            kind, pointer, length, null, 0, _depth, container: false, ownRect: true,
            GeometryProvenance.IsFloating(kind), _layer, CurrentAutomation, value, state: state | Enabled(ui),
            role: role, tooltip: tooltip, explicitRect: rect, automationId: id));
    }

    internal void Note(nint ui, string kind, UiText text, int itemCount, SemanticState state = SemanticState.None,
        bool selfDisabled = false)
    {
        nint pointer = text.GetPointer(out int length);
        if (length == 0)
        {
            return;
        }
        // A group native skipped for want of items published no id, so the last id is whoever
        // drew before it - and it can be exactly this group's own hash, since cui_make_id folds
        // "label###id" down to the "###id" part. Only the count the wrapper handed native says
        // whether this call built the widget; a call that records without one claims nothing.
        bool own = GeometryProvenance.HasOwnLastId(kind)
            && (!GeometryProvenance.PublishesIdOnlyWhenBuilt(kind) || itemCount > 0);
        Add(ui, kind, pointer, length, null, container: false,
            own, GeometryProvenance.IsFloating(kind), state, selfDisabled: selfDisabled);
    }

    internal void NoteValue(nint ui, string kind, UiText text, string value, SemanticState state)
    {
        nint pointer = text.GetPointer(out int length);
        if (length == 0)
        {
            return;
        }

        Add(ui, kind, pointer, length, null, container: false,
            GeometryProvenance.HasOwnLastId(kind), GeometryProvenance.IsFloating(kind), state,
            textValue: value);
    }

    internal void NoteValue(nint ui, string kind, UiText text, double value, SemanticState state)
    {
        nint pointer = text.GetPointer(out int length);
        if (length == 0)
        {
            return;
        }

        Add(ui, kind, pointer, length, null, container: false,
            GeometryProvenance.HasOwnLastId(kind), GeometryProvenance.IsFloating(kind), state,
            numberValue: value);
    }

    internal void NoteValue(nint ui, string kind, UiText text, bool value, SemanticState state)
    {
        nint pointer = text.GetPointer(out int length);
        if (length == 0)
        {
            return;
        }

        Add(ui, kind, pointer, length, null, container: false,
            GeometryProvenance.HasOwnLastId(kind), GeometryProvenance.IsFloating(kind), state,
            boolValue: value);
    }

    /// <summary>
    /// Records a widget that draws one control per item — a tab strip, a segmented control — as
    /// a container holding one node per item.
    /// </summary>
    /// <remarks>
    /// The items are what a click lands on, so a test or an agent has to be able to name one:
    /// <c>click Markets</c> rather than "click the middle of the strip". Their ids are the ones
    /// CUI derives for them (<see cref="CuiHash"/>), which is how their rectangles are read back.
    /// </remarks>
    internal void NoteItems(nint ui, string kind, string item, UiText parent, ReadOnlySpan<string> items, int selected)
    {
        nint pointer = parent.GetPointer(out int length);
        if (length == 0)
        {
            return;
        }

        uint parentId = Native.MakeId(ui, pointer);
        bool floating = GeometryProvenance.IsFloating(kind);
        // The native strip builders return before creating a node or publishing an id when
        // given no items, and build at most 32 of them when given more: the count the wrapper
        // passed is the evidence, since no id on record can tell this call from the last one.
        bool built = items.Length > 0;
        Add(ui, kind, pointer, length, null, container: true,
            GeometryProvenance.HasOwnLastId(kind) && built, floating, Enabled(ui));
        _depth++;
        for (int k = 0; k < items.Length; k++)
        {
            // The item ids are CUI's own derivation (the mirrored CuiHash), not a last_id
            // anyone could have left behind, so each built item owns the rect read under its id.
            _pending.Add(new Pending(
                item, 0, 0, items[k], CuiHash.Of(k, parentId), _depth, container: false,
                ownRect: built && k < GeometryProvenance.MaxBuiltItems, floating, _layer,
                state: Enabled(ui) | (k == selected ? SemanticState.Selected : SemanticState.None)));
        }

        _depth--;
    }

    /// <summary>
    /// Publishes the frame that just ended, reading each widget's rectangle from the layout CUI
    /// has now finished.
    /// </summary>
    internal void End(nint ui)
    {
        if (_pending.Count == 0)
        {
            return;
        }

        foreach (Pending widget in _pending)
        {
            RectF rect = widget.ExplicitRect ?? UiMarshal.FromNative(Native.GetRect(ui, widget.Id));
            string? value = widget.TextValue
                ?? (widget.NumberValue is { } number
                    ? number.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
                    : widget.BoolValue is { } boolean ? (boolean ? "true" : "false") : null);
            string automation = widget.Automation.Decode();
            if (!widget.AutomationId.IsEmpty)
            {
                // The region's own id, which is what a custom-drawn control is addressed by.
                automation = widget.AutomationId.Decode();
            }

            SemanticWidget entry = new(
                widget.Kind, widget.Decode(), rect, widget.Depth, widget.Container, widget.Id,
                widget.OwnRect, widget.Detached, widget.Layer,
                automation.Length == 0 ? null : automation, value, widget.State, widget.Role, widget.Tooltip,
                hasExplicitRect: widget.ExplicitRect is not null);
            _entries.Add(entry);
            if (!widget.Container)
            {
                _controls.Add(entry);
            }
        }

        _pending.Clear();
    }

    private static unsafe string FromUtf8(nint pointer, int length) =>
        System.Text.Encoding.UTF8.GetString((byte*)pointer, length);

    private void Add(
        nint ui, string kind, nint pointer, int length, string? text, bool container, bool ownRect,
        bool detached, SemanticState state = SemanticState.None, string? textValue = null,
        double? numberValue = null, bool? boolValue = null, bool selfDisabled = false)
    {
        // A widget native creates under the hash of its own text and leaves last_id alone (a
        // menu item, an accordion's header) is recorded under that derived id, which CUI
        // computes here and now - the same call the wrapper's own argument just made, and only
        // while a frame is recording.
        bool derived = GeometryProvenance.DerivesNameId(kind);
        uint? salt = GeometryProvenance.NameIdSalt(kind);
        uint id = derived || salt is not null
            ? Native.MakeId(ui, pointer) ^ (salt ?? 0u)
            : Native.LastId(ui);
        _pending.Add(new Pending(
            kind, pointer, length, text, id,
            _depth, container, ownRect || derived || salt is not null, detached, _layer, CurrentAutomation,
            textValue, numberValue, boolValue, selfDisabled ? state & ~SemanticState.Enabled : state | Enabled(ui)));
    }
}

/// <summary>
/// What the id a wrapper records says about geometry, stamped by the recorder at the moment it
/// records. Everything starts unknown: a kind is <see cref="HasOwnLastId"/> only after the pinned
/// native source has been read and shows the widget laying itself out under the very id it
/// leaves as <c>last_id</c>, and <see cref="IsFloating"/> only after native shows it drawing on a
/// layer of its own (<c>cui__float_begin</c>), detached from the layout of whatever encloses it.
/// </summary>
/// <remarks>
/// <para>
/// The tables key on the kind literal the wrapper itself passes — no app can change it, and a
/// label never promotes or excuses a widget. Unknown is always safe: an unknown rect prints as
/// unverified and counts for nothing, and a floating widget not yet proven stays counted the way
/// it was before anyone had read the proof.
/// </para>
/// <para>
/// Entries were read out of the pinned <c>native/CUI</c> sources: an entry that drifts upstream
/// shows up as a missing or wrong rect in <c>LayoutInspectionTests</c>, never as a silent lie.
/// Growing these tables is a native-evidence task (the <c>cui-sync</c> runbook re-reads them on
/// a submodule bump); dropping an entry when evidence is doubted is always the honest default.
/// </para>
/// </remarks>
internal static class GeometryProvenance
{
    /// <summary>True when this wrapper's widget publishes its own layout id as the last id.</summary>
    internal static bool HasOwnLastId(string kind) => OwnLastId.Contains(kind);

    /// <summary>True when CUI draws this wrapper's widget on a layer detached from the flow.</summary>
    internal static bool IsFloating(string kind) => Floating.Contains(kind);

    /// <summary>
    /// True when CUI lays this wrapper's node out under the id it derives from the text itself,
    /// leaving <c>last_id</c> untouched — a menu item. Recording such a widget means deriving that
    /// id with CUI's own hash at Note time, not borrowing whoever drew before it.
    /// </summary>
    internal static bool DerivesNameId(string kind) => DerivesNameIdFromText.Contains(kind);

    /// <summary>
    /// The constant CUI folds into the id it derives from a container's own title, for a
    /// container that never publishes that id as <c>last_id</c>: <c>null</c> for every kind that
    /// publishes or derives its id another way.
    /// </summary>
    internal static uint? NameIdSalt(string kind) => NameSalt.TryGetValue(kind, out uint salt) ? salt : null;

    /// <summary>
    /// True when the native builder skips the whole widget — no node, no published id — unless
    /// it is given items to build. For such a kind the count the wrapper handed native is the
    /// only proof the widget exists: an id on record cannot tell this call from the one before
    /// it, because <c>cui_make_id</c> hashes only the <c>###id</c> part of a name, so another
    /// widget's id can be exactly the one this widget's name hashes to.
    /// </summary>
    internal static bool PublishesIdOnlyWhenBuilt(string kind) => BuiltOnlyWithItems.Contains(kind);

    /// <summary>
    /// The most items the native strip builders ever build, however many are passed.
    /// </summary>
    internal const int MaxBuiltItems = 32;

    /// <summary>
    /// The deepest layout nesting CUI can reach: its parent stack is this deep, so a recorder
    /// table with one entry per depth covers every nesting its layout can build. Past it the
    /// recorder stops claiming a layer it cannot restore.
    /// </summary>
    /// <remarks>cui_internal.h: <c>#define CUI_PARENT_STACK 256</c>, and cui_layout.c cui__open
    /// pushes onto <c>ui->parents</c> only while <c>parent_depth</c> is below it.</remarks>
    internal const int MaxNativeLayoutDepth = 256;

    private static readonly HashSet<string> OwnLastId =
    [
        // cui_widgets.c cui__button_impl: the button node is created under id and the call
        // ends ui->last_id = id.
        "Button", "IconButton",
        // cui_widgets.c cui_link: the text node carries the id and last_id is set to it.
        "Link",
        // cui_widgets.c cui_card_begin: the card node is created under make_id(name) and
        // the call ends with if (id) ui->last_id = id.
        "Card",
        // cui_controls.c cui__toggle_row: the row node is created under the control's id and
        // published as last_id; checkbox, switch and radio are its three callers.
        "Checkbox", "Switch", "Radio",
        // cui_controls.c cui_chip_ex: the chip node is created under its id, last_id = id.
        "Chip",
        // cui_actions.c cui_toggle_group_ex: the group row node is make_id(id_str), and the
        // call ends ui->last_id = gid - but only when it built one, which only the item count
        // the wrapper passed can say (see BuiltOnlyWithItems).
        "ToggleGroup",
        // cui_controls.c cui__segments: the strip row node is make_id(id_str) — the same id
        // the item hashes derive from — and the call ends ui->last_id = id - but only when
        // it built one (see BuiltOnlyWithItems).
        "Segmented",
        // cui_overlay.c cui_menu_begin: the node is the menu's own trigger, drawn by
        // cui_button_ex — by cui_icon_button_ex when icon_only, whose id hashes the glyph
        // with the tooltip — and the button builder ends ui->last_id = that id. Nothing in
        // cui__popup_begin writes last_id (cui_layout.c assigns it nowhere), so the id still
        // on record when the wrapper returns is the trigger's whether the popup drew or not.
        "MenuButton",
    ];

    // cui_actions.c cui_toggle_group_ex and cui_controls.c cui__segments both begin with
    // `if (count <= 0) return false;`, before any node is created or last_id touched: an
    // empty group records under whoever drew before it, and must not claim that rect.
    private static readonly HashSet<string> BuiltOnlyWithItems = ["Segmented", "ToggleGroup"];

    // cui_overlay.c cui_menu_item_ex: the item node is created under
    // cui_id id = cui_make_id(ui, label) and the call never assigns ui->last_id, so the id on
    // record when the wrapper returns is whoever drew before the menu - the trigger, with the
    // trigger's own rectangle. The item's id is the hash of its label, which the recording call
    // recomputes with native's own cui_make_id while the popup's id is still the seed on the
    // id stack: that is what makes the same label in two different menus two different nodes.
    private static readonly HashSet<string> DerivesNameIdFromText = ["MenuItem"];

    // A disclosure header is drawn under an id derived from its title and a constant of its own,
    // and the begin call leaves last_id to whoever drew before it - so the id has to be derived
    // here for the header's rectangle to be readable and for a click on the recorded node to land
    // on the header. Read out of the pinned sources; a drift upstream shows up as a rect that
    // stops matching in LayoutInspectionTests.
    private static readonly Dictionary<string, uint> NameSalt = new()
    {
        // cui_data.c cui_accordion_begin: cui_id id = cui_make_id(ui, title) ^ 0xACC00006u, the
        // header node (cui__node_new(ui, id)) is the interactive one, and nothing in the call
        // writes ui->last_id.
        ["Accordion"] = 0xACC00006u,
        // cui_disclosure.c cui_expandable_card_begin: make_id(title) ^ 0xEC4Du for the header
        // node; last_id is written only by an inner badge, when one is given.
        ["ExpandableCard"] = 0xEC4Du,
    };

    private static readonly HashSet<string> Floating =
    [
        // cui_overlay.c cui__modal_begin: dialogs and sheets float a full-screen layer.
        "Dialog", "Sheet",
        // cui_overlay.c and cui_disclosure.c cui__popup_begin: popups open their own layer.
        "Popover", "Menu", "ContextMenu", "HoverCard",
        // cui_chrome.c cui_menu_bar_menu_begin: the menu under a bar trigger is a popup layer;
        // the trigger itself is drawn by native and never recorded as its own node.
        "MenuBarMenu",
        // cui_actions.c cui_user_menu_begin: the account popup is a popup layer of its own.
        "UserMenu",
        // cui_treetable.c cui_path_bar_menu_begin: the overflow menu of a collapsed segment.
        "PathBarMenu",
        // cui_overlay.c: toasts and tooltips are drawn at frame end on layers of their own;
        // cui_tour.c draws its scrim and card inline, but each on a cui__float_begin layer.
        "Toast", "Tooltip", "Tour",
    ];
}

/// <summary>
/// The one piece of CUI's internals the managed side has to mirror: the id a widget derives for
/// its <c>k</c>th item, so a recorded item can be read back like any other widget.
/// </summary>
/// <remarks>
/// <para>
/// CUI names an item of a tab strip or a segmented control <c>cui__hash(&amp;k, sizeof k, id)</c>,
/// and does not expose it. Recording the item means computing the same number, so the hash is
/// ported here, byte for byte: FNV-1a over the four bytes of the index, then the same avalanche.
/// </para>
/// <para>
/// A port that drifts would not fail loudly — it would stop finding items — so
/// <c>WidgetRecordingTests</c> clicks a recorded item on a real surface and asserts that the
/// widget moved. If upstream changes the hash, that test fails rather than the feature rotting.
/// </para>
/// </remarks>
internal static class CuiHash
{
    /// <summary>The id CUI gives item <paramref name="index"/> of the widget identified by <paramref name="parent"/>.</summary>
    internal static uint Of(int index, uint parent)
    {
        // An int is four little-endian bytes, and that is what the native hash reads.
        uint h = 2166136261u ^ parent;
        for (int i = 0; i < 4; i++)
        {
            h ^= (byte)(index >> (i * 8));
            h *= 16777619u;
        }

        h ^= h >> 16;
        h *= 0x7feb352du;
        h ^= h >> 15;
        h *= 0x846ca68bu;
        h ^= h >> 16;
        return h == 0 ? 1 : h;
    }
}
