using CuiSharp.Interop;

namespace CuiSharp;

/// <summary>
/// A rectangle in desktop coordinates — the space <see cref="WindowPlacement.X"/> and
/// <see cref="WindowPlacement.Y"/> live in.
/// </summary>
/// <remarks>
/// Windows reports both a monitor and its work area in physical pixels, which is why a placement's
/// position and its size are in different units: the position is a pixel in this rectangle, while
/// the size is logical points. See <c>skills/cui-dotnet/hosting.md</c>, "Window placement, monitors
/// and units".
/// </remarks>
public readonly record struct ScreenRectangle(int X, int Y, int Width, int Height)
{
    /// <summary>The right edge: <c>X + Width</c>.</summary>
    public int Right => X + Width;

    /// <summary>The bottom edge: <c>Y + Height</c>.</summary>
    public int Bottom => Y + Height;

    /// <summary>True when the point is inside the rectangle; the right and bottom edges are outside.</summary>
    public bool Contains(int x, int y) => x >= X && x < Right && y >= Y && y < Bottom;

    /// <summary>True when the two rectangles share any area.</summary>
    public bool Intersects(ScreenRectangle other) =>
        X < other.Right && other.X < Right && Y < other.Bottom && other.Y < Bottom;

    /// <summary><c>(x, y) wxh</c>, the shape a debugger or a log line reads fastest.</summary>
    public override string ToString() => $"({X}, {Y}) {Width}x{Height}";
}

/// <summary>One display: where it is, what area its windows may use, and how dense it is.</summary>
/// <remarks>
/// Answers on Windows today, where Win32 reports every field. Everywhere else
/// <see cref="Monitors.All"/> is empty, because CUI publishes no monitor and the platform APIs behind
/// a portable answer (NSScreen, RANDR, output management on Wayland) would each need a native call
/// this framework does not make. A null answer means "ask the system instead", never "there is no
/// display".
/// </remarks>
public sealed record MonitorInfo
{
    /// <summary>
    /// The identity to save in a placement, so a rearranged desktop reopens on the same screen.
    /// <para>
    /// On Windows this is the display's device name (<c>\\.\DISPLAY2</c>), which is stable across
    /// restarts and survives a monitor changing position — that is what makes rebasing by offset
    /// possible. It is assigned by the OS rather than by the monitor's EDID, so unplugging cables
    /// into different ports can swap two displays' names.
    /// </para>
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// What to show a person: the display's name as the platform words it — the same device name as
    /// <see cref="Id"/> on Windows, a monitor's product name where a platform reports one. Empty when
    /// the platform has no separate name, so never parse it and never save it.
    /// </summary>
    public string Name { get; init; } = "";

    /// <summary>True for the display the system treats as its main one.</summary>
    public bool IsPrimary { get; init; }

    /// <summary>False only for a display the system remembers but does not currently drive.</summary>
    public bool IsConnected { get; init; } = true;

    /// <summary>The whole display, in physical pixels of the desktop.</summary>
    public ScreenRectangle Bounds { get; init; }

    /// <summary>The part of the display a maximized window may use: <see cref="Bounds"/> minus the taskbar.</summary>
    public ScreenRectangle WorkArea { get; init; }

    /// <summary>
    /// Physical pixels per logical point on this display: 1 at 96 DPI, 1.25 at 125%. Single
    /// precision, the unit <c>Ui.DpiScale</c> and the layout use, so it multiplies without a cast.
    /// </summary>
    public float DpiScale { get; init; } = 1f;
}

/// <summary>
/// The displays a window can be placed on, with a stable identity per display.
/// </summary>
/// <remarks>
/// <para>
/// This is what a saved <see cref="WindowPlacement"/> is missing on its own: a position and a size,
/// but not the screen they belonged to. <see cref="Hosting.WindowPlacementStore"/> reads
/// <see cref="All"/> at save time and stores the id beside the placement, so a reopened window can
/// be rebased onto the same monitor wherever the arrangement moved it. An app that keeps its own
/// settings file does the same with two calls.
/// </para>
/// <para>
/// Windows only today; see <see cref="MonitorInfo"/>. Check <see cref="IsSupported"/> before showing
/// a monitor picker, and keep the placement working when it is false — CUI itself still opens a
/// window at a saved position, and <see cref="WindowPlacement.HasPosition"/> false lets the system
/// place it.
/// </para>
/// </remarks>
/// <example><code>
/// foreach (MonitorInfo monitor in Monitors.All())
///     ui.Label($"{monitor.Id} {monitor.Bounds} {(monitor.IsPrimary ? "primary" : "")}");
///
/// if (Monitors.ForWindow(ui.Window) is { } here)
///     ui.Label($"on {here.Name}, work area {here.WorkArea}");
/// </code></example>
public static class Monitors
{
    /// <summary>True when this platform answers: today, Windows.</summary>
    public static bool IsSupported => OperatingSystem.IsWindows();

    /// <summary>Every connected display, in the order the platform lists them.</summary>
    public static IReadOnlyList<MonitorInfo> All()
    {
        if (!IsSupported)
        {
            return [];
        }

        Win32.MonitorEntry[] entries = Win32.Monitors();
        MonitorInfo[] monitors = new MonitorInfo[entries.Length];
        for (int i = 0; i < entries.Length; i++)
        {
            monitors[i] = Describe(entries[i]);
        }

        return monitors;
    }

    /// <summary>The display whose <see cref="MonitorInfo.Id"/> is <paramref name="id"/>, or null.</summary>
    /// <remarks>The comparison ignores case, because a saved name and a reported one only differ in case.</remarks>
    public static MonitorInfo? Find(string? id)
    {
        if (!IsSupported || string.IsNullOrEmpty(id))
        {
            return null;
        }

        foreach (MonitorInfo monitor in All())
        {
            if (string.Equals(monitor.Id, id, StringComparison.OrdinalIgnoreCase))
            {
                return monitor;
            }
        }

        return null;
    }

    /// <summary>The display a window is on, or null when the platform does not answer.</summary>
    public static MonitorInfo? ForWindow(CuiWindow? window) => window is null ? null : ForWindow(window.NativeWindow);

    /// <summary>The display a native window handle is on, or null when the platform does not answer.</summary>
    public static MonitorInfo? ForWindow(nint nativeWindow)
    {
        if (!IsSupported || nativeWindow == 0)
        {
            return null;
        }

        nint monitor = Win32.MonitorFromWindow(nativeWindow, Win32.MonitorDefaultToNearest);
        return Win32.ReadMonitor(monitor, out Win32.MonitorEntry entry) ? Describe(entry) : null;
    }

    /// <summary>
    /// The display a desktop point is on. With <paramref name="nearest"/> false, a point on no
    /// display answers null instead of the closest one.
    /// </summary>
    public static MonitorInfo? ForPoint(int x, int y, bool nearest = true)
    {
        if (!IsSupported)
        {
            return null;
        }

        uint flags = nearest ? Win32.MonitorDefaultToNearest : Win32.MonitorDefaultToNull;
        nint monitor = Win32.MonitorFromPoint(x, y, flags);
        return Win32.ReadMonitor(monitor, out Win32.MonitorEntry entry) ? Describe(entry) : null;
    }

    private static MonitorInfo Describe(Win32.MonitorEntry entry) => new()
    {
        Id = entry.Name,
        Name = entry.Name,
        IsPrimary = (entry.Flags & Win32.MonitorInfoPrimary) != 0,
        Bounds = new ScreenRectangle(entry.Bounds.Left, entry.Bounds.Top, entry.Bounds.Width, entry.Bounds.Height),
        WorkArea = new ScreenRectangle(entry.Work.Left, entry.Work.Top, entry.Work.Width, entry.Work.Height),
        DpiScale = Win32.ScaleOf(entry.Handle),
    };
}
