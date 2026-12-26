namespace CuiSharp;

public ref partial struct Ui
{
    /// <summary>Returns the chosen index on a change, otherwise null.</summary>
    public int? Segmented(scoped UiText id, scoped ReadOnlySpan<string> items, int value, SegmentedOpts o = default)
        => Segmented(id, items, ref value, o) ? value : null;
}
