using System.Globalization;
using System.Text;

namespace CuiSharp.Hosting;

/// <summary>
/// Remembers a window's size and place in a small file, and hands them back the way
/// <see cref="CuiAppOptions"/> takes them: what every app wrote by hand before there was one.
/// </summary>
/// <remarks>
/// <para>
/// The store owns four jobs the app would otherwise repeat: reading the file at startup,
/// rebasing a saved position onto the monitor it was saved on, writing the file atomically, and
/// saving once the window has settled instead of on every frame of a drag.
/// </para>
/// <para>
/// Three calls is the whole integration. The window is still readable when the close request
/// arrives, so <see cref="Closed"/> is the save that does not depend on sampling frames; the
/// per-frame <see cref="Observe"/> is what keeps the file current for a session that ends
/// without a close (a logoff, a crash, a machine that goes to sleep).
/// </para>
/// <example><code>
/// WindowPlacementStore placement = new(Path.Combine(folder, "window.txt"));
///
/// CuiAppOptions options = new()
/// {
///     Width = 1180,                      // a first run, before there is anything saved
///     Height = 760,
///     Placement = placement.Placement,   // size, place, monitor and maximized state
///     Closed = placement.Closed,
/// };
///
/// void Draw(Ui ui)
/// {
///     placement.Observe(ui);
///     ...
/// }
/// </code></example>
/// <para>
/// The file is the placement plus the display it was on, because a <see cref="WindowPlacement"/>
/// alone cannot say which monitor it belonged to. It is one line per field, so a person can read
/// and delete it:
/// </para>
/// <code>
/// # CuiSharp window placement. Deleting this file only forgets where the window was.
/// version=1
/// x=384
/// y=251
/// width=1086
/// height=692
/// state=normal
/// hasPosition=true
/// monitor=\\.\DISPLAY2
/// monitorX=1920
/// monitorY=0
/// </code>
/// <para>
/// A missing, corrupt or newer file is not an error: the store starts with nothing saved and the
/// app opens at its own defaults. <see cref="Monitors"/> is the platform part, so the monitor is
/// rebased on Windows and the placement is passed through unchanged where the monitors are unknown.
/// </para>
/// </remarks>
public sealed class WindowPlacementStore
{
    /// <summary>How long the window must stay still before <see cref="Observe"/> writes the file.</summary>
    public const float DefaultSettleSeconds = 0.5f;

    /// <summary>The version this build writes; a newer file is ignored rather than guessed at.</summary>
    private const int FileVersion = 1;

    /// <summary>
    /// How much of the window is kept on the monitor when a saved place has to be pulled back, in
    /// logical points: scaled by the display's DPI where it is applied, because a work area is in
    /// pixels.
    /// </summary>
    private const int MinimumVisibleWidth = 160;

    private const int MinimumVisibleHeight = 80;

    private readonly string _path;
    private Saved? _saved;
    private WindowPlacement? _placement;
    private WindowPlacement? _sampled;
    private long _settledAt;
    private bool _dirty;

    /// <summary>Opens the store at <paramref name="path"/>, reading what it holds now.</summary>
    /// <param name="path">The file to read and write. Its directory is created when it is written.</param>
    public WindowPlacementStore(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        _path = System.IO.Path.GetFullPath(path);
        Load();
    }

    /// <summary>The file this store reads and writes.</summary>
    public string Path => _path;

    /// <summary>
    /// Seconds the window must stay still before <see cref="Observe"/> saves. Default
    /// <see cref="DefaultSettleSeconds"/>; a drag therefore writes once, not once per mouse sample.
    /// </summary>
    public float SettleSeconds { get; set; } = DefaultSettleSeconds;

    /// <summary>
    /// The placement to hand <see cref="CuiAppOptions.Placement"/>: the saved normal bounds with the
    /// size already applied, rebased onto the same monitor when it is still there, and clamped so a
    /// minimum strip stays on a work area. Null when nothing usable was saved.
    /// </summary>
    /// <remarks>
    /// <see cref="CuiAppOptions.Placement"/> is the whole record: it restores the size as well as the
    /// place, so the app's own width and height are only the fallback for a first run. Compare it
    /// with <see cref="SavedPlacement"/> to see what the restore decided: a saved position whose
    /// display is gone comes back with <see cref="WindowPlacement.HasPosition"/> false, which is the
    /// system being asked to choose the screen.
    /// </remarks>
    public WindowPlacement? Placement => _placement;

    /// <summary>The placement as the file has it, before the monitor rebase and the clamp.</summary>
    public WindowPlacement? SavedPlacement => _saved?.Placement;

    /// <summary>The display id stored beside the placement, or null when there was none.</summary>
    public string? MonitorId => _saved?.Monitor;

    /// <summary>
    /// Saves <paramref name="placement"/>, with the display it is on. Returns false when the
    /// placement has no size, or when the file could not be written.
    /// </summary>
    /// <remarks>
    /// The file is written beside its destination and renamed over it, so an interrupted save leaves
    /// the previous file intact rather than a half-written one.
    /// </remarks>
    public bool Save(WindowPlacement placement)
    {
        if (placement.Width <= 0 || placement.Height <= 0)
        {
            return false;
        }

        Saved saved = Capture(placement);
        if (!Write(saved))
        {
            return false;
        }

        _saved = saved;

        // What a restart would open with, so Placement never reports a minimized state or a place the
        // restore would have pulled back.
        _placement = Restore(saved.Placement, saved.Monitor, saved.MonitorX, saved.MonitorY, Monitors.All());
        _dirty = false;
        return true;
    }

    /// <summary>
    /// The handler for <see cref="CuiAppOptions.Closed"/>: saves the placement the window had when it
    /// closed, or what <see cref="Observe"/> last saw when the closed window could not be asked.
    /// </summary>
    public void Closed(WindowPlacement? placement)
    {
        if (placement is { } final)
        {
            Save(final);
            return;
        }

        Flush();
    }

    /// <summary>Saves the last placement <see cref="Observe"/> saw, if it has not been saved yet.</summary>
    /// <returns>True when a file was written.</returns>
    public bool Flush()
    {
        if (!_dirty || _sampled is not { } pending)
        {
            return false;
        }

        _dirty = false;
        return Save(pending);
    }

    /// <summary>
    /// Reads the window's placement once this frame and saves it when it has stopped moving. Call it
    /// from Draw; a frame with no window (a headless surface) is a no-op.
    /// </summary>
    /// <remarks>
    /// CUI sleeps when nothing changes, so while a save is pending this asks for one more frame after
    /// <see cref="SettleSeconds"/>. Nothing polls the window, and the read itself allocates nothing.
    /// </remarks>
    public void Observe(Ui ui)
    {
        if (ui.Window is not { } window || !window.TryGetPlacement(out WindowPlacement placement))
        {
            return;
        }

        if (!Same(placement, _sampled))
        {
            _sampled = placement;
            _settledAt = Environment.TickCount64;
            _dirty = true;
        }

        if (!_dirty)
        {
            return;
        }

        ui.RequestWakeup(SettleSeconds);
        if (Environment.TickCount64 - _settledAt >= (long)(SettleSeconds * 1000))
        {
            _dirty = false;
            Save(placement);
        }
    }

    private static bool Same(WindowPlacement left, WindowPlacement? right) =>
        right is { } other
        && left.X == other.X
        && left.Y == other.Y
        && left.Width == other.Width
        && left.Height == other.Height
        && left.State == other.State
        && left.HasPosition == other.HasPosition;

    /// <summary>
    /// The placement the app should open with: the saved one, rebased by the offset of the monitor it
    /// was on, then kept partially visible on that monitor's work area.
    /// </summary>
    /// <remarks>
    /// The monitor is identified by <paramref name="monitorId"/> and remembered with its origin at
    /// save time, so moving that display in the arrangement moves the window with it instead of
    /// dropping the place. A display that is gone keeps the size and lets the system pick the screen.
    /// The clamp is DPI aware because it is the one place the two units meet: the saved position is
    /// in desktop pixels, the saved size in points, and the display reports the scale between them.
    /// </remarks>
    internal static WindowPlacement Restore(
        WindowPlacement saved,
        string? monitorId,
        int monitorX,
        int monitorY,
        IReadOnlyList<MonitorInfo> monitors)
    {
        WindowState state = saved.State == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
        if (monitors.Count == 0)
        {
            return new WindowPlacement(saved.X, saved.Y, saved.Width, saved.Height, state, saved.HasPosition);
        }

        int x = saved.X;
        int y = saved.Y;
        MonitorInfo? target = null;
        if (!string.IsNullOrEmpty(monitorId) && Find(monitors, monitorId) is { } known)
        {
            x += known.Bounds.X - monitorX;
            y += known.Bounds.Y - monitorY;
            target = known;
        }
        else if (saved.HasPosition)
        {
            // No monitor id, as in a file written before there was one: the display under the middle
            // of the saved bounds is the best answer, because a corner may sit past its edge.
            target = PointIn(monitors, Middle(saved.X, saved.Width), Middle(saved.Y, saved.Height));
        }

        if (target is not { } screen)
        {
            return new WindowPlacement(x, y, saved.Width, saved.Height, state, false);
        }

        // The position is a desktop pixel and the size a point, so the window's width on the work
        // area is its width at this display's scale. Without the scale the clamp under-pulls a
        // window on a 150% display by a third of the width it meant to keep visible.
        ScreenRectangle work = screen.WorkArea;
        float scale = screen.DpiScale > 0 ? screen.DpiScale : 1f;
        int windowWidth = (int)(saved.Width * scale);
        int windowHeight = (int)(saved.Height * scale);
        int visibleWidth = Math.Min((int)(MinimumVisibleWidth * scale), Math.Min(windowWidth, work.Width));
        int visibleHeight = Math.Min((int)(MinimumVisibleHeight * scale), Math.Min(windowHeight, work.Height));

        // Pulled in until a strip of the window is on the work area, but its left and top edges may
        // still overhang: a window the user left half off a display stays where it was, as long as
        // the strip — its caption — is reachable. The minimums above keep Math.Clamp's bounds ordered
        // on a display narrower than that strip.
        int maxX = Math.Max(work.X, work.Right - visibleWidth);
        int maxY = Math.Max(work.Y, work.Bottom - visibleHeight);
        x = Math.Clamp(x, Math.Min(maxX, work.X + visibleWidth - windowWidth), maxX);
        y = Math.Clamp(y, Math.Min(maxY, work.Y), maxY);
        return new WindowPlacement(x, y, saved.Width, saved.Height, state, true);
    }

    /// <summary>The middle of a saved length from its corner: what names a display, not a pixel.</summary>
    private static int Middle(int start, int length) => start + Math.Max(1, length) / 2;

    private static MonitorInfo? Find(IReadOnlyList<MonitorInfo> monitors, string id)
    {
        foreach (MonitorInfo monitor in monitors)
        {
            if (string.Equals(monitor.Id, id, StringComparison.OrdinalIgnoreCase))
            {
                return monitor;
            }
        }

        return null;
    }

    private static MonitorInfo? PointIn(IReadOnlyList<MonitorInfo> monitors, int x, int y)
    {
        foreach (MonitorInfo monitor in monitors)
        {
            if (monitor.Bounds.Contains(x, y) || monitor.WorkArea.Contains(x, y))
            {
                return monitor;
            }
        }

        return null;
    }

    private static Saved Capture(WindowPlacement placement)
    {
        Saved saved = new() { Placement = placement };
        if (!placement.HasPosition)
        {
            return saved;
        }

        // Named by the middle of the normal bounds rather than the corner: a window dragged until its
        // left edge hangs over the neighbouring display is still the first display's window.
        if (Monitors.ForPoint(Middle(placement.X, placement.Width), Middle(placement.Y, placement.Height))
            is { } monitor)
        {
            saved.Monitor = monitor.Id;
            saved.MonitorX = monitor.Bounds.X;
            saved.MonitorY = monitor.Bounds.Y;
        }

        return saved;
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return;
            }

            if (Read(File.ReadAllLines(_path)) is not { } saved)
            {
                return;
            }

            _saved = saved;
            _placement = Restore(
                saved.Placement, saved.Monitor, saved.MonitorX, saved.MonitorY, Monitors.All());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A state file a crash left half-written is worth less than a clean start: the app opens
            // at its own defaults.
        }
    }

    private static Saved? Read(string[] lines)
    {
        Dictionary<string, string> fields = new(StringComparer.OrdinalIgnoreCase);
        foreach (string line in lines)
        {
            int separator = line.IndexOf('=', StringComparison.Ordinal);
            if (separator > 0)
            {
                fields[line[..separator].Trim()] = line[(separator + 1)..].Trim();
            }
        }

        if (!fields.TryGetValue("version", out string? version)
            || !int.TryParse(version, NumberStyles.Integer, CultureInfo.InvariantCulture, out int fileVersion)
            || fileVersion < 1
            || fileVersion > FileVersion)
        {
            return null;
        }

        int width = Number(fields, "width");
        int height = Number(fields, "height");
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        Saved saved = new()
        {
            Placement = new WindowPlacement(
                Number(fields, "x"),
                Number(fields, "y"),
                width,
                height,
                fields.TryGetValue("state", out string? state)
                    && string.Equals(state, "maximized", StringComparison.OrdinalIgnoreCase)
                        ? WindowState.Maximized
                        : WindowState.Normal,
                fields.TryGetValue("hasPosition", out string? hasPosition)
                    && bool.TryParse(hasPosition, out bool placed)
                    && placed),
        };

        if (fields.TryGetValue("monitor", out string? monitor) && monitor.Length > 0)
        {
            saved.Monitor = monitor;
            saved.MonitorX = Number(fields, "monitorX");
            saved.MonitorY = Number(fields, "monitorY");
        }

        return saved;
    }

    private static int Number(Dictionary<string, string> fields, string name) =>
        fields.TryGetValue(name, out string? text)
        && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number)
            ? number
            : 0;

    private bool Write(Saved saved)
    {
        try
        {
            StringBuilder text = new();
            text.Append("# CuiSharp window placement. Deleting this file only forgets where the window was.\n");
            text.Append("version=").Append(FileVersion).Append('\n');
            text.Append("x=").Append(saved.Placement.X).Append('\n');
            text.Append("y=").Append(saved.Placement.Y).Append('\n');
            text.Append("width=").Append(saved.Placement.Width).Append('\n');
            text.Append("height=").Append(saved.Placement.Height).Append('\n');
            text.Append("state=")
                .Append(saved.Placement.State == WindowState.Maximized ? "maximized" : "normal")
                .Append('\n');
            text.Append("hasPosition=").Append(saved.Placement.HasPosition ? "true" : "false").Append('\n');
            if (saved.Monitor is { Length: > 0 } monitor)
            {
                text.Append("monitor=").Append(monitor).Append('\n');
                text.Append("monitorX=").Append(saved.MonitorX).Append('\n');
                text.Append("monitorY=").Append(saved.MonitorY).Append('\n');
            }

            string? directory = System.IO.Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // Rename over the destination: an interrupted save leaves the previous file, not a torn one.
            string temp = _path + ".tmp";
            File.WriteAllText(temp, text.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(temp, _path, overwrite: true);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>One saved placement and the display it was saved on.</summary>
    private sealed class Saved
    {
        internal WindowPlacement Placement { get; init; }

        internal string? Monitor { get; set; }

        internal int MonitorX { get; set; }

        internal int MonitorY { get; set; }
    }
}
