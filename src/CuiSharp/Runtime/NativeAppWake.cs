using CuiSharp.Interop;

namespace CuiSharp;

/// <summary>A cross-thread wake that cannot race the destruction of its native app.</summary>
internal sealed class NativeAppWake(nint app)
{
    private readonly Lock _gate = new();
    private nint _app = app;

    internal bool Wake()
    {
        lock (_gate)
        {
            // Browser hosts own a surface, not a cui_app; keep desktop imports out of that path.
            if (_app == 0 || OperatingSystem.IsBrowser())
            {
                return false;
            }

            Native.AppWake(_app);
            return true;
        }
    }

    /// <summary>Join any wake in progress before the owning thread frees the native pointer.</summary>
    internal void Stop()
    {
        lock (_gate)
        {
            _app = 0;
        }
    }
}
