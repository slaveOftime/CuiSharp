namespace CuiSharp.Hosting;

/// <summary>
/// The close hooks of one window: the veto <see cref="CuiAppOptions.Closing"/> asks for, and the
/// placement <see cref="CuiAppOptions.Closed"/> hands over, at the one moment the window can still
/// answer for itself.
/// </summary>
/// <remarks>
/// A window is destroyed by CUI inside the native loop, then <see cref="CuiApp.Run(CuiAppOptions, DrawFn)"/>
/// returns with the <c>cui_app*</c> already gone — which is why an app could not read its placement
/// in its own <c>finally</c>. This object is handed to the window-procedure hook, which sees the
/// close request before CUI does and the destroy before the pointer is freed, and it is also what
/// <see cref="CuiApp.Dispose"/> and a headless run call, so the app sees exactly one Closed either
/// way.
/// </remarks>
internal sealed class WindowLifecycle(CuiAppOptions options, Func<CuiWindow?> window)
{
    private bool _closed;

    /// <summary>The veto to run from the window procedure, or null when the app asked for none.</summary>
    internal Func<bool>? Closing => options.Closing is null ? null : Allow;

    /// <summary>The placement as it is right now, while the window can still answer.</summary>
    internal WindowPlacement? Capture() =>
        window() is { } open && open.TryGetPlacement(out WindowPlacement placement) ? placement : null;

    /// <summary>Runs <see cref="CuiAppOptions.Closed"/> once; a later call does nothing.</summary>
    internal void Close(WindowPlacement? placement)
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        options.Closed?.Invoke(placement);
    }

    /// <summary>Reads the placement, then closes.</summary>
    internal void CloseNow() => Close(Capture());

    private bool Allow() =>
        options.Closing is not { } closing || window() is not { } open || closing(open);
}
