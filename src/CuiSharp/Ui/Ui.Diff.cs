using CuiSharp.Interop;

namespace CuiSharp;

public unsafe ref partial struct Ui
{
    /// <summary>Copies the diff view's rows into the span, starting at the given row.</summary>
    /// <returns>The total number of rows the view has, which may exceed the span.</returns>
    /// <remarks>Call after DiffView in the same frame. Storage is reusable frame memory, not an unbounded stack allocation.</remarks>
    public int DiffRows(scoped UiText id, scoped Span<DiffRow> rows, int first = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(first);
        if (rows.IsEmpty)
        {
            return 0;
        }

        NativeDiffRow* native = Utf8.AllocFrame<NativeDiffRow>(rows.Length);
        int total = Native.DiffViewRows(Handle, Utf8.Get(id), (nint)native, first, rows.Length);
        int copy = Math.Min(Math.Max(0, total - first), rows.Length);
        for (int i = 0; i < copy; i++)
        {
            rows[i] = DiffRow.FromNative(native[i]);
        }

        return total;
    }
}
