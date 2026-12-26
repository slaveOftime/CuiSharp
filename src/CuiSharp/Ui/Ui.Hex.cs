using CuiSharp.Interop;

namespace CuiSharp;

public unsafe ref partial struct Ui
{
    /// <summary>Draws the bytes and lets the user overwrite them in place.</summary>
    /// <remarks>The caller's memory stays pinned through the call; edits must not land in an arena copy.</remarks>
    public HexResult HexView(scoped UiText id, scoped Span<byte> bytes, ref HexSelection selection, HexViewOpts o = default)
    {
        fixed (byte* p = bytes)
        {
            NativeHexSelection sel = selection.ToNative();
            NativeHexViewOpts opts = o.ToNative();
            opts.Edit = (nint)p;
            NativeHexResult result = Native.HexView(Handle, Utf8.Get(id), (nint)p, (nuint)bytes.Length, ref sel, in opts);
            selection = HexSelection.FromNative(sel);
            WidgetRecorder.Note(Handle, "HexView", id);
            return HexResult.FromNative(result);
        }
    }
}
