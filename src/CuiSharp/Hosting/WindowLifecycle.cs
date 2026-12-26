using CuiSharp.Interop;

namespace CuiSharp.Hosting;

/// <summary>The close decision and final placement of one app, while its native handle is still valid.</summary>
internal sealed class WindowLifecycle(CuiAppOptions options, Func<CuiWindow?> window)
{
    private bool _closed;

    /// <summary>Called only on the owning frame thread, never from a native window procedure.</summary>
    internal bool ProcessClose(nint app)
    {
        // Read both: a programmatic request and an OS request in the same frame coalesce.
        bool requested = window()?.TakeCloseRequest() == true;
        requested |= Native.AppCloseRequested(app) != 0;
        if (!requested || options.Closing is { } closing && window() is { } open && !closing(open))
        {
            return false;
        }

        Native.AppQuit(app);
        return true;
    }

    internal WindowPlacement? Capture() =>
        window() is { } open && open.TryGetPlacement(out WindowPlacement placement) ? placement : null;

    internal void Close(WindowPlacement? placement)
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        options.Closed?.Invoke(placement);
    }

    internal void CloseNow() => Close(options.Closed is null ? null : Capture());
}
