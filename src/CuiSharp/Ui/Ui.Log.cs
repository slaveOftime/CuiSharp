using CuiSharp.Interop;

namespace CuiSharp;

public ref partial struct Ui
{
    /// <summary>Draws the log with level filters, search, Follow, Copy and Clear.</summary>
    /// <remarks>Scrolling up turns Follow off; reaching the bottom turns it back on.</remarks>
    public void LogView(scoped UiText id, LogBuffer log, LogViewOpts o = default)
    {
        ArgumentNullException.ThrowIfNull(log);
        log.Draw(Handle, Utf8.Get(id), o.ToNative());
        WidgetRecorder.Note(Handle, "LogView", id);
    }
}
