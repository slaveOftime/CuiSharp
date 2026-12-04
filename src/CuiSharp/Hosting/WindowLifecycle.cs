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
/// way. Where there is no window procedure to hook, <see cref="Sample"/> keeps the last placement a
/// frame could read, so the same callback still arrives with one.
/// </remarks>
internal sealed class WindowLifecycle(CuiAppOptions options, Func<CuiWindow?> window)
{
    private bool _closed;
    private WindowPlacement? _final;

    /// <summary>The veto to run from the window procedure, or null when the app asked for none.</summary>
    internal Func<bool>? Closing => options.Closing is null ? null : Allow;

    /// <summary>The placement as it is right now, while the window can still answer.</summary>
    internal WindowPlacement? Capture() =>
        window() is { } open && open.TryGetPlacement(out WindowPlacement placement) ? placement : null;

    /// <summary>
    /// Keeps the placement a frame could read, for the platforms whose close this framework cannot
    /// see. On Windows the window procedure reads it at the destroy instead, so this costs a frame
    /// nothing there.
    /// </summary>
    internal void Sample()
    {
        if (OperatingSystem.IsWindows() || _closed || _final is not null || options.Closed is null)
        {
            return;
        }

        _final = Capture();
    }

    /// <summary>
    /// Runs <see cref="CuiAppOptions.Closed"/> once, with <paramref name="placement"/> or with the
    /// last one a frame sampled. A later call does nothing.
    /// </summary>
    internal void Close(WindowPlacement? placement)
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        options.Closed?.Invoke(placement ?? _final);
    }

    /// <summary>Reads the placement, then closes.</summary>
    internal void CloseNow() => Close(Capture());

    private bool Allow() =>
        options.Closing is not { } closing || window() is not { } open || closing(open);
}
