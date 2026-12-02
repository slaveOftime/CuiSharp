// Transitional wrappers that stay hand-written until Phase 2, Step 3.
// Charts, texture handles, text-buffer inputs and reorder keep ownership or
// pooling concerns the mechanical mapping cannot express yet.
using CuiSharp.Interop;

namespace CuiSharp;

public unsafe ref partial struct Ui
{
    public (float X, float Y) ViewportSize()
    {
        NativeVec2 v = Native.ViewportSize(Handle);
        return (v.X, v.Y);
    }

    public bool WantsKeyboard => Native.WantsKeyboard(Handle) != 0;
    public bool Shortcut(Mods mods, Key key) => Native.Shortcut(Handle, (int)mods, key) != 0;

    /// <summary>Rectangle of the most recent component.</summary>
    public RectF LastRect
    {
        get
        {
            NativeRect r = Native.LastRect(Handle);
            return new RectF(r.X, r.Y, r.W, r.H);
        }
    }

    public void Icon(UiText icon, float size = 16f, Color color = default) =>
        Native.Icon(Handle, Utf8.Get(icon), size,
            UiMarshal.ToNative(color.IsToken || color.A != 0 ? color : Color.Foreground));

    public bool DateToday(out Date value)
    {
        NativeDate d = Native.DateToday();
        value = new Date(d.Year, d.Month, d.Day);
        return d.Year != 0;
    }

    /// <summary>
    /// Pushes a string id for the widgets drawn inside the scope. It is also their automation id:
    /// <c>using (ui.Id("row:42")) ui.Button("Delete")</c> makes <c>id:row:42</c> find that button.
    /// </summary>
    public IdScope Id(UiText id)
    {
        WidgetRecorder.PushAutomation(Handle, id);
        Native.PushId(Handle, Utf8.Get(id));
        return new IdScope(Handle, automation: true);
    }

    /// <summary>Pushes an integer id, typically a row or item index; it is the automation id too.</summary>
    public IdScope Id(int key)
    {
        WidgetRecorder.PushAutomation(Handle, key);
        Native.PushIdInt(Handle, key);
        return new IdScope(Handle, automation: true);
    }

    /// <summary>
    /// Names the widgets drawn inside this scope for automation without changing their native
    /// identity. Use it when a label is readable but not unique; use <see cref="Id(UiText)"/> when
    /// the native state also has to be separated by the same key.
    /// </summary>
    public AutomationScope Automation(UiText id)
    {
        WidgetRecorder.PushAutomation(Handle, id);
        return new AutomationScope(Handle);
    }

    /// <summary>
    /// The id of the widget drawn last, which is what <see cref="TourStep.Target"/> and the
    /// other "point at this" APIs take. Read it immediately after the control.
    /// </summary>
    /// <example><code>
    /// ui.Button("Export");
    /// steps[1].Target = ui.LastId;
    /// </code></example>
    public uint LastId => Native.LastId(Handle);

    /// <summary>Number of files the window is tracking as dropped; a dropzone reports them first.</summary>
    public int DroppedFileCount => Native.DroppedFileCount(Handle);

    /// <summary>True while files are being dragged over the window, for a drop target to light up.</summary>
    public bool FileDragActive => Native.FileDragActive(Handle) != 0;

    /// <summary>The path of a dropped file, or null when the index is out of range.</summary>
    public string? DroppedFile(int index)
    {
        nint path = Native.DroppedFile(Handle, index);
        return path == 0 ? null : System.Runtime.InteropServices.Marshal.PtrToStringUTF8(path);
    }

    /// <summary>Enumerates items, each inside its own id scope derived from <paramref name="key"/>.</summary>
    public KeyedScope<T> Keyed<T>(T[] items, KeyFn<T> key)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(key);
        return new KeyedScope<T>(Handle, items, key);
    }

    /// <summary>
    /// Enumerates a span of items, each inside its own id scope derived from <paramref name="key"/>
    /// (or the item index when <paramref name="key"/> is omitted).
    /// </summary>
    public KeyedScope<T> Keyed<T>(ReadOnlySpan<T> items, Func<T, int>? key = null) =>
        new(Handle, items, key);

    /// <summary>
    /// Enumerates a read-only list of items without boxing an enumerator, each inside its own id
    /// scope derived from <paramref name="key"/> (or the item index when <paramref name="key"/> is
    /// omitted). Pass a <c>static</c> lambda (<c>static item =&gt; item.Id</c>) to allocate 0 B.
    /// </summary>
    public KeyedScope<T> Keyed<T>(IReadOnlyList<T> items, Func<T, int>? key = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        return new KeyedScope<T>(Handle, items, key);
    }

    // cui_reorder_begin keeps the order pointer until reorder_end, which is
    // past the P/Invoke pin. The frame arena copy is stable for the frame and
    // the managed array is rewritten when the list closes.
    public void ReorderBegin(UiText id, int[] order)
    {
        int* storage = Utf8.AllocFrame<int>(Math.Max(1, order.Length));
        for (int i = 0; i < order.Length; i++)
        {
            storage[i] = order[i];
        }

        _frame.ReorderOrder = order;
        _frame.ReorderStorage = storage;
        Native.ReorderBegin(Handle, Utf8.Get(id), ref *storage, order.Length);
    }

    public LayoutScope ReorderItem(int position)
    {
        Native.ReorderItemBegin(Handle, position);
        return new LayoutScope(Handle, &Native.ReorderItemEnd, "ReorderItem");
    }

    public bool ReorderEnd()
    {
        bool changed = Native.ReorderEnd(Handle) != 0;
        int[]? order = _frame.ReorderOrder;
        int* storage = _frame.ReorderStorage;
        if (order is not null && storage is not null)
        {
            for (int i = 0; i < order.Length; i++)
            {
                order[i] = storage[i];
            }
        }

        _frame.ReorderOrder = null;
        _frame.ReorderStorage = null;
        return changed;
    }

    /// <summary>Comma-separated tags in one field; enter or comma adds, backspace removes.</summary>
    public bool TagInput(UiText id, ref string value, TagOpts o = default)
    {
        uint key = Native.MakeId(Handle, Utf8.Get(id));
        TextFieldPool.Slot slot = _frame.Text.Rent(key, value, 256);
        NativeTagOpts n = o.ToNative();
        bool changed = Native.TagInput(Handle, Utf8.Get(id), (nint)slot.Buffer, (nuint)slot.Capacity, in n) != 0;
        if (changed)
        {
            value = TextFieldPool.Decode(slot);
        }

        WidgetRecorder.NoteValue(Handle, "TagInput", id, value);
        return changed;
    }

    /// <summary>One-time code input: <paramref name="length"/> boxes, buffer length + 1.</summary>
    public bool OtpInput(UiText id, ref string value, int length)
    {
        uint key = Native.MakeId(Handle, Utf8.Get(id));
        TextFieldPool.Slot slot = _frame.Text.Rent(key, value, length + 1);
        bool changed = Native.OtpInput(Handle, Utf8.Get(id), (nint)slot.Buffer, length) != 0;
        if (changed)
        {
            value = TextFieldPool.Decode(slot);
        }

        WidgetRecorder.NoteValue(Handle, "OtpInput", id, value);
        return changed;
    }
}
