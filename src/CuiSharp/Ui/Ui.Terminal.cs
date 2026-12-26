using CuiSharp.Interop;

namespace CuiSharp;

public unsafe ref partial struct Ui
{
    /// <summary>Draws the terminal and reports its interaction result.</summary>
    /// <remarks>The app owns the terminal's scrollback; the widget borrows it for this call.</remarks>
    public TerminalResult Terminal(scoped UiText id, Terminal terminal, TerminalOpts o = default)
    {
        ArgumentNullException.ThrowIfNull(terminal);
        TerminalResult result = terminal.Draw(Handle, Utf8.Get(id), o.ToNative());
        WidgetRecorder.Note(Handle, "Terminal", id);
        return result;
    }

    /// <summary>Asks for another frame after the delay, even when nothing else would wake the window.</summary>
    /// <remarks>The nearest deadline wins when several are pending.</remarks>
    public void RequestWakeup(float seconds) => Native.RequestWakeup(Handle, seconds);
}
