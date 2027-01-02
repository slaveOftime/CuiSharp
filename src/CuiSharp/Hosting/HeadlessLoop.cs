using System.Globalization;
using System.Text;

namespace CuiSharp.Hosting;

/// <summary>
/// Runs an app with no window and answers commands on a stream, so a tool — <c>dotnet cui</c>,
/// an MCP server, a shell script — can look at a frame and act on it.
/// </summary>
/// <remarks>
/// <para>
/// One command per line in, one framed answer out:
/// </para>
/// <code>
/// in:  tree
/// out: CUI-OK 27
///      Frame
///        Button "Save"
/// </code>
/// <para>
/// The header carries the payload length in bytes, so a label that contains anything at all
/// still round-trips: the reader takes exactly that many bytes and never has to guess where an
/// answer ended. <c>CUI-ERR</c> carries the message of a command that could not be obeyed.
/// </para>
/// <para>
/// An app turns this on by running headless — <see cref="Requested"/> reads
/// <c>CUISHARP_HEADLESS=1</c> or a <c>--headless</c> argument — and
/// <see cref="CuiApplication"/> then serves these commands instead of opening a window.
/// </para>
/// </remarks>
public static class HeadlessLoop
{
    /// <summary>The environment variable an app checks to run without a window.</summary>
    public const string EnvironmentVariable = "CUISHARP_HEADLESS";

    /// <summary>The environment variable a headless app reads for its viewport, as <c>WxH</c>.</summary>
    public const string ViewportEnvironmentVariable = "CUISHARP_VIEWPORT";

    /// <summary>The largest viewport dimension a headless run accepts.</summary>
    internal const int MaxViewportDimension = 16_384;

    /// <summary>
    /// Applies <see cref="ViewportEnvironmentVariable"/> to the window description. The tool uses
    /// this to screenshot the same app at several sizes without editing the app; an app that does
    /// not set it keeps its own width and height.
    /// </summary>
    private static CuiAppOptions WithViewport(CuiAppOptions window)
    {
        string? text = Environment.GetEnvironmentVariable(ViewportEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(text))
        {
            return window;
        }

        string[] parts = text.Trim().Split(['x', 'X']);
        if (parts.Length != 2
            || parts[0].Length == 0
            || parts[1].Length == 0
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int width)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int height)
            || width <= 0
            || height <= 0
            || width > MaxViewportDimension
            || height > MaxViewportDimension)
        {
            throw new InvalidOperationException(
                $"{ViewportEnvironmentVariable} must be a positive WxH size (at most {MaxViewportDimension}x{MaxViewportDimension}), not \"{text}\".");
        }

        return window with { Width = width, Height = height, Placement = null };
    }

    /// <summary>
    /// The longest answer the loop will send. A whole-page tree of a large window is kilobytes; a
    /// megabyte means the caller asked for something that cannot travel down this pipe, and a
    /// client that pre-allocates the announced length should not be told to allocate it.
    /// </summary>
    internal const int MaxAnswerBytes = 16 * 1024 * 1024;

    /// <summary>
    /// The longest command line the loop will read. A command is a word and a label; anything past
    /// this is a stream with no newline in it, and reading it to the end would be the app's memory.
    /// </summary>
    internal const int MaxCommandChars = 64 * 1024;

    private static readonly string[] Commands =
    [
        "tree", "print", "layout", "find", "click", "press", "release", "drag", "hold", "double-click", "right-click", "clear", "select-all", "value", "type", "key", "focus", "move", "wheel", "frame", "pulse", "wait", "waittext", "wait-idle", "faults", "ops", "png", "quit",
    ];

    /// <summary>True when this process was asked to run without a window.</summary>
    public static bool Requested(string[]? args = null) =>
        Environment.GetEnvironmentVariable(EnvironmentVariable) is "1" or "true" or "yes" or "on"
        || (args ?? Environment.GetCommandLineArgs()).Contains("--headless", StringComparer.Ordinal);

    /// <summary>The commands the loop understands, for a client that wants to list them.</summary>
    public static IReadOnlyList<string> Known => Commands;

    /// <summary>
    /// Serves commands for an app that draws with a callback: a gallery, a demo, a single-file
    /// tool, or a hosted component — the host is the callback either way.
    /// </summary>
    /// <remarks>
    /// <paramref name="window"/> is the same description the window would have been built from,
    /// so the size, the scale, the theme, the accent and <see cref="CuiAppOptions.LoadSystemCjk"/>
    /// of the frames here are the app's own. An app turns this on by running headless, so nothing
    /// in the app has to know the difference between a window and a tool.
    /// </remarks>
    /// <param name="draw">Drawn once per frame — for a hosted app, the host's frame.</param>
    /// <param name="window">The window the app asked for.</param>
    /// <param name="input">Commands; the process's standard input by default.</param>
    /// <param name="output">Answers; the process's standard output by default.</param>
    public static int Run(DrawFn draw, CuiAppOptions window, TextReader? input = null, TextWriter? output = null)
    {
        ArgumentNullException.ThrowIfNull(draw);
        ArgumentNullException.ThrowIfNull(window);
        window = WithViewport(window);
        if (input is null && output is null)
        {
            ClaimStandardOutput();
        }

        int width = window.Width;
        int height = window.Height;
        if (window.Placement is { } saved)
        {
            // Match cui_app_create for saved normal bounds. The explicit headless viewport
            // clears Placement above so that tools can still draw below the window minimums.
            width = Math.Max(saved.Width > 0 ? saved.Width : width > 0 ? width : 1080,
                window.MinWidth > 0 ? window.MinWidth : 360);
            height = Math.Max(saved.Height > 0 ? saved.Height : height > 0 ? height : 720,
                window.MinHeight > 0 ? window.MinHeight : 280);
        }
        using HeadlessApp app = HeadlessApp.Start(
            draw,
            width,
            height,
            theme: window.Theme,
            accent: window.Accent,
            loadSystemCjk: window.LoadSystemCjk,
            direction: window.Direction);
        try
        {
            return Run(app, input, output);
        }
        finally
        {
            // A headless run has no window to read a placement from, but it is still the end of the
            // app: the hook a window would fire here fires with null, once.
            window.Closed?.Invoke(null);
        }
    }

    /// <summary>Serves commands against an app the caller already started.</summary>
    public static int Run(HeadlessApp app, TextReader? input = null, TextWriter? output = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        // UTF-8 on the standard streams, explicitly: Console.Out follows the console code page
        // on Windows, so a label with a chevron in it would arrive as fewer bytes than the
        // header announced and the client would wait for bytes that never come.
        if (input is null && output is null)
        {
            ClaimStandardOutput();
        }

        using TextReader ownedSource = input is null
            ? new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false))
            : TextReader.Null;
        using TextWriter ownedSink = output is null
            ? new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = false }
            : TextWriter.Null;
        TextReader source = input ?? ownedSource;
        TextWriter sink = output ?? ownedSink;

        // The client waits for this before it sends anything, so a slow startup is never read
        // as a failure.
        sink.Write($"CUI-READY {app.Width} {app.Height}\n");
        sink.Flush();

        while (true)
        {
            string? read;
            try
            {
                read = ReadCommand(source);
            }
            catch (ArgumentException error)
            {
                // The stream is still at an unknown place in an over-long line, so the session
                // ends with the reason instead of answering commands parsed from its middle.
                Answer(sink, ok: false, error.Message);
                return 1;
            }

            if (read is null)
            {
                break;
            }

            string line = read.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            int space = line.IndexOf(' ', StringComparison.Ordinal);
            string command = (space < 0 ? line : line[..space]).ToLowerInvariant();
            string argument = space < 0 ? "" : line[(space + 1)..];

            if (command is "quit" or "exit")
            {
                Answer(sink, ok: true, "");
                return 0;
            }

            try
            {
                Answer(sink, ok: true, Execute(app, command, argument));
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException or FormatException or OverflowException)
            {
                Answer(sink, ok: false, error.Message);
            }
        }

        return 0;
    }

    /// <summary>
    /// One command, with a bound: a client that never sends a newline is answered with why its
    /// command was too long instead of growing the loop's buffer until the process dies.
    /// </summary>
    internal static string? ReadCommand(TextReader source)
    {
        StringBuilder line = new(128);
        while (true)
        {
            int next = source.Read();
            if (next < 0)
            {
                return line.Length == 0 ? null : line.ToString();
            }

            if (next == (char)10)
            {
                return line.ToString().TrimEnd((char)13);
            }

            if (line.Length >= MaxCommandChars)
            {
                throw new ArgumentException(
                    $"A command line longer than {MaxCommandChars} characters was not read. Commands end with a newline.");
            }

            line.Append((char)next);
        }
    }

    // The live listener must interrupt a partial line on disconnect/shutdown, not just check
    // cancellation between commands. Keep the same bound as the synchronous headless reader.
    internal static async Task<string?> ReadCommandAsync(TextReader source, CancellationToken ct)
    {
        StringBuilder line = new(128);
        char[] one = new char[1];
        while (await source.ReadAsync(one.AsMemory(), ct).ConfigureAwait(false) != 0)
        {
            if (one[0] == '\n')
            {
                return line.ToString().TrimEnd('\r');
            }

            if (line.Length >= MaxCommandChars)
            {
                throw new ArgumentException($"A command line longer than {MaxCommandChars} characters was not read. Commands end with a newline.");
            }

            line.Append(one[0]);
        }
        return line.Length == 0 ? null : line.ToString();
    }

    /// <summary>
    /// Anything the app prints belongs on stderr: stdout is the protocol, and a stray
    /// <c>Console.WriteLine</c> — in the app, in a service it resolved, in a logger — would
    /// otherwise land in the middle of a frame and corrupt it.
    /// </summary>
    internal static void ClaimStandardOutput() => Console.SetOut(Console.Error);

    private static string Execute(HeadlessApp app, string command, string argument) => command switch
    {
        "tree" or "print" => app.Print(details: string.Equals(argument, "details", StringComparison.OrdinalIgnoreCase)),
        "layout" => app.PrintLayout(),
        "find" => Find(app, argument),
        "click" => Click(app, argument),
        "press" => Press(app, argument),
        "release" => Release(app, argument),
        "drag" => Drag(app, argument),
        "hold" => Hold(app, argument),
        "double-click" => DoubleClick(app, argument),
        "right-click" => RightClick(app, argument),
        "clear" => ClearInput(app).Print(),
        "select-all" => SelectAll(app).Print(),
        "value" => Value(app, argument),
        "type" => app.Type(argument).Print(),
        "key" => Key(app, argument),
        "focus" => app.Focus().Print(),
        "move" => Move(app, argument),
        "wheel" => Wheel(app, argument),
        "frame" => Frame(app, argument),
        "pulse" => Pulse(app, argument),
        "wait" => WaitCommand(app, argument),
        "waittext" => WaitText(app, argument),
        "wait-idle" => WaitIdle(app, argument),
        "faults" => Faults(app, argument),
        "ops" => OperationRegistry.FormatFor(app.Surface.Work),
        "png" => SavePng(app, argument),
        _ => throw new InvalidOperationException($"Unknown command \"{command}\". Known: {string.Join(", ", Commands)}."),
    };

    private static string Find(HeadlessApp app, string argument)
    {
        WidgetTarget target = app.FindUnique(argument);
        return target.Node.Describe() + $" at {target.Rect}";
    }

    /// <summary>
    /// Draws frames without printing the tree: a client that wants to load the app should not
    /// have its measurement disturbed by the measuring — printing a two-thousand-node tree is
    /// work no real frame does. The answer carries the frame count and the managed heap size,
    /// so a sampler can watch allocation without touching the app.
    /// </summary>
    private static string Pulse(HeadlessApp app, string argument)
    {
        int frames = argument.Length == 0 ? 1 : int.Parse(argument, CultureInfo.InvariantCulture);
        if (frames < 1)
        {
            throw new ArgumentException($"pulse needs a count of at least 1, not {frames}.");
        }

        app.Frame(frames);
        return $"{frames} heap {GC.GetTotalMemory(false)}";
    }

    /// <summary>The window a wait gets when its command does not name one, in seconds.</summary>
    internal const double DefaultWaitSeconds = 10;

    /// <summary>
    /// The longest wait this protocol serves. A wait binds the answer deadline of the client on
    /// the other end, so the trust boundary needs a ceiling as well as a floor.
    /// </summary>
    internal const double MaxWaitSeconds = 3600;

    /// <summary>
    /// Draws real frames until one marks itself ready (<c>ui.MarkReady</c>). The answer is the
    /// frame that proved the wait right; a miss is an error that names what never happened.
    /// </summary>
    private static string WaitCommand(HeadlessApp app, string argument)
    {
        double seconds = argument.Length == 0 ? DefaultWaitSeconds : ParseWaitSeconds(argument);
        HeadlessApp.WaitOutcome outcome = app.WaitReady(TimeSpan.FromSeconds(seconds));
        if (!outcome.Satisfied)
        {
            throw new InvalidOperationException(
                $"No frame marked itself ready within {seconds}s ({outcome.Frames} frames drawn). " +
                "The app declares readiness with ui.MarkReady() once its data is complete.");
        }

        return app.Print();
    }

    /// <summary>
    /// Draws real frames until one draws the given text or query. The timeout is the command's
    /// first token by contract and the query is everything after it, verbatim: text with spaces,
    /// unicode, or a numeric tail (<c>waittext 5 共 3 items</c>) is never mistaken for a number.
    /// </summary>
    private static string WaitText(HeadlessApp app, string argument)
    {
        int space = argument.IndexOf(' ', StringComparison.Ordinal);
        if (space < 0)
        {
            throw new ArgumentException(
                "waittext needs a timeout in seconds and a query: `waittext 5 Button \"Save\"`.",
                nameof(argument));
        }

        double seconds = ParseWaitSeconds(argument[..space]);
        string query = argument[(space + 1)..];
        if (query.Trim().Length == 0)
        {
            throw new ArgumentException("waittext needs a query after the timeout.", nameof(argument));
        }

        HeadlessApp.WaitOutcome outcome = app.WaitFor(query, TimeSpan.FromSeconds(seconds));
        if (!outcome.Satisfied)
        {
            throw new InvalidOperationException(
                $"No frame drew \"{query}\" within {seconds}s ({outcome.Frames} frames drawn). " +
                $"The last frame drew:\n{app.Print()}");
        }

        return app.Print();
    }

    /// <summary>
    /// A wait window in seconds. <c>TryParse</c> accepts NaN and Infinity, and neither bounds a
    /// wait anyone could observe, so only finite positive numbers up to the ceiling pass.
    /// </summary>
    internal static double ParseWaitSeconds(string token)
    {
        if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds)
            || !double.IsFinite(seconds) || seconds <= 0 || seconds > MaxWaitSeconds)
        {
            throw new ArgumentException(
                $"wait needs a finite number of seconds between 0 and {MaxWaitSeconds:0}, not \"{token}\".",
                nameof(token));
        }

        return seconds;
    }

    private static string Click(HeadlessApp app, string argument)
    {
        // Clicking answers with the frame the click produced: that is what the caller wants to
        // read next, and it saves a round trip. CUI reports the click on the release frame, and
        // a widget drawn earlier in that frame still shows the state from before it, so one
        // more frame is what proves the handler ran.
        (float x, float y) = ArgumentOrPointer(app, argument, out MouseButton button);
        return app.MoveTo(x, y).Press(button).Release(button).Frame().Print();
    }

    private static string Press(HeadlessApp app, string argument)
    {
        (float x, float y) = ArgumentOrPointer(app, argument, out MouseButton button);
        return app.MoveTo(x, y).Press(button).Print();
    }

    private static string Hold(HeadlessApp app, string argument) => Press(app, argument);

    private static string Release(HeadlessApp app, string argument)
    {
        (float x, float y) = ArgumentOrPointer(app, argument, out MouseButton button);
        return app.MoveTo(x, y).Release(button).Print();
    }

    private static string Drag(HeadlessApp app, string argument)
    {
        (float x1, float y1, float x2, float y2, int steps, MouseButton button) = ParseDrag(argument);
        app.MoveTo(x1, y1);
        app.Press(button);
        for (int i = 1; i <= steps; i++)
        {
            float t = i / (float)steps;
            app.MoveTo(x1 + (x2 - x1) * t, y1 + (y2 - y1) * t);
        }

        app.Release(button);
        return app.Frame().Print();
    }

    private static string DoubleClick(HeadlessApp app, string argument)
    {
        (float x, float y) = ArgumentOrPointer(app, argument, out _);
        // Both clicks go in before the frame that reports them, and the frame after it is what
        // shows what the handler did - the same shape `click` answers with.
        return app.DoubleClickAt(x, y).Frame().Print();
    }

    private static string RightClick(HeadlessApp app, string argument)
    {
        (float x, float y) = ArgumentOrPointer(app, argument, out _);
        return app.MoveTo(x, y).Press(MouseButton.Right).Release(MouseButton.Right).Frame().Print();
    }

    /// <summary>
    /// Where a pointer command lands: the point it named, the middle of the control it named, or
    /// the pointer itself when it named neither - which is also what names only a button, as
    /// <c>release right</c> does: the gesture it ends is the one the pointer is already in.
    /// </summary>
    private static (float X, float Y) ArgumentOrPointer(HeadlessApp app, string argument, out MouseButton button)
    {
        if (TryPoint(argument, out float x, out float y, out button))
        {
            return (x, y);
        }

        if (string.IsNullOrWhiteSpace(argument) || TryButtonName(argument, out button))
        {
            return app.Pointer;
        }

        button = MouseButton.Left;
        // Resolved once: the gesture itself may remove or rename the control it aims at.
        WidgetTarget target = app.FindUnique(argument);
        return (target.Rect.X + (target.Rect.W / 2f), target.Rect.Y + (target.Rect.H / 2f));
    }

    private static HeadlessApp ClearInput(HeadlessApp app)
    {
        app.Key(global::CuiSharp.Key.A, Primary);
        app.Key(global::CuiSharp.Key.Backspace);
        return app;
    }

    private static HeadlessApp SelectAll(HeadlessApp app)
    {
        app.Key(global::CuiSharp.Key.A, Primary);
        return app;
    }

    private static string Value(HeadlessApp app, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            throw new ArgumentException("value needs a label, kind-and-label, id or path.", nameof(query));
        }

        SemanticNode node = app.FindUnique(query).Node;
        return node.Value ?? "";
    }

    private static string WaitIdle(HeadlessApp app, string argument)
    {
        double seconds = argument.Length == 0 ? DefaultWaitSeconds : ParseWaitSeconds(argument);
        HeadlessApp.WaitOutcome outcome = app.WaitForIdle(TimeSpan.FromSeconds(seconds));
        if (!outcome.Satisfied)
        {
            throw new InvalidOperationException(
                $"Background work did not become idle within {seconds}s ({outcome.Frames} frames drawn). Operations:\n{OperationRegistry.FormatFor(app.Surface.Work)}");
        }

        return app.Print();
    }

    private static string Faults(HeadlessApp app, string argument)
    {
        string drawing = app.Faults.Count == 0 ? "" : string.Join("\n", app.Faults);
        if (!argument.Contains("operations", StringComparison.OrdinalIgnoreCase)
            && !argument.Contains("all", StringComparison.OrdinalIgnoreCase)
            && !argument.Equals("ops", StringComparison.OrdinalIgnoreCase))
        {
            return drawing;
        }

        string operations = OperationRegistry.FormatFailuresFor(app.Surface.Work);
        if (operations.Length == 0)
        {
            return drawing;
        }

        return drawing.Length == 0 ? operations : drawing + "\n" + operations;
    }

    /// <summary>
    /// The modifier a shortcut written as "primary" means on this platform. Native spells it
    /// <c>CUI_MOD_PRIMARY</c>, which is Command on macOS and Ctrl everywhere else; the managed
    /// enum cannot carry that, because it is compiled once for every RID.
    /// </summary>
    internal static Mods Primary => KeyMods.Primary;

    internal static MouseButton ParseButton(string? text) =>
        TryButtonName(text, out MouseButton button)
            ? button
            : throw new ArgumentException($"Unknown mouse button \"{text}\". Use left, right or middle.", nameof(text));

    /// <summary>A button name on its own: <c>left</c>, <c>right</c>, <c>middle</c>, or one initial.</summary>
    internal static bool TryButtonName(string? text, out MouseButton button)
    {
        button = MouseButton.Left;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string name = text.Trim();
        if (name.Equals("left", StringComparison.OrdinalIgnoreCase) || name.Equals("l", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (name.Equals("right", StringComparison.OrdinalIgnoreCase) || name.Equals("r", StringComparison.OrdinalIgnoreCase))
        {
            button = MouseButton.Right;
            return true;
        }

        if (name.Equals("middle", StringComparison.OrdinalIgnoreCase) || name.Equals("m", StringComparison.OrdinalIgnoreCase))
        {
            button = MouseButton.Middle;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Reads a point: <c>x y [button]</c>, and nothing else. The shape is strict on purpose - a
    /// label is data the app chose, so a control called <c>10 30 Standup</c> is a control, not a
    /// point with a name for its button.
    /// </summary>
    internal static bool TryPoint(string argument, out float x, out float y, out MouseButton button)
    {
        button = MouseButton.Left;
        x = 0;
        y = 0;
        string[] parts = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length is < 2 or > 3 || !TryFloat(parts[0], out x) || !TryFloat(parts[1], out y))
        {
            return false;
        }

        return parts.Length == 2 || TryButtonName(parts[2], out button);
    }

    /// <summary>Reads <c>x1 y1 x2 y2 [steps] [button]</c>, the one drag grammar both drivers use.</summary>
    internal static (float X1, float Y1, float X2, float Y2, int Steps, MouseButton Button) ParseDrag(string argument)
    {
        string[] parts = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length is < 4 or > 6 || !TryFloat(parts[0], out float x1) || !TryFloat(parts[1], out float y1)
            || !TryFloat(parts[2], out float x2) || !TryFloat(parts[3], out float y2))
        {
            throw new ArgumentException("drag needs `drag x1 y1 x2 y2 [steps] [button]`.", nameof(argument));
        }

        int steps = 8;
        if (parts.Length >= 5
            && (!int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out steps) || steps < 1))
        {
            throw new ArgumentException($"drag steps must be a positive integer, not \"{parts[4]}\".", nameof(argument));
        }

        MouseButton button = parts.Length >= 6 ? ParseButton(parts[5]) : MouseButton.Left;
        return (x1, y1, x2, y2, steps, button);
    }

    /// <summary>
    /// A coordinate, from the invariant format CUI reports its own: only a finite one names a
    /// point, because <c>NaN</c> parses as a number and is not a place on any screen.
    /// </summary>
    private static bool TryFloat(string text, out float value) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);

    /// <summary>
    /// The keys, once: a command line names a key the way a person would (<c>Tab</c>,
    /// <c>PageDown</c>, <c>F5</c>), and CUI's own spelling of the same key answers the same
    /// question, so both are tried. A scan of the values in a type named <c>Key</c> is not
    /// reflection, and it keeps the binary smaller than a dictionary would.
    /// </summary>
    private static readonly Key[] Keys = Enum.GetValues<Key>();

    internal static Key ParseKey(string argument)
    {
        string wanted = argument.Trim();
        foreach (Key key in Keys)
        {
            if (key.ToString().Equals(wanted, StringComparison.OrdinalIgnoreCase) ||
                Ui.KeyName(key).Equals(wanted, StringComparison.OrdinalIgnoreCase))
            {
                return key;
            }
        }

        throw new ArgumentException($"Unknown key \"{argument}\".", nameof(argument));
    }

    private static string Key(HeadlessApp app, string argument)
    {
        (Key key, Mods mods) = ParseKeyMods(argument);
        return app.Key(key, mods).Print();
    }

    internal static (Key Key, Mods Mods) ParseKeyMods(string argument)
    {
        string[] parts = argument.Split(['+', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Mods mods = 0;
        Key key = global::CuiSharp.Key.None;
        foreach (string part in parts)
        {
            if (part.Equals("ctrl", StringComparison.OrdinalIgnoreCase) || part.Equals("control", StringComparison.OrdinalIgnoreCase)
                || part.Equals("primary", StringComparison.OrdinalIgnoreCase))
            {
                mods |= Mods.Ctrl;
            }
            else if (part.Equals("shift", StringComparison.OrdinalIgnoreCase))
            {
                mods |= Mods.Shift;
            }
            else if (part.Equals("alt", StringComparison.OrdinalIgnoreCase))
            {
                mods |= Mods.Alt;
            }
            else if (part.Equals("super", StringComparison.OrdinalIgnoreCase) || part.Equals("meta", StringComparison.OrdinalIgnoreCase))
            {
                mods |= Mods.Super;
            }
            else
            {
                key = ParseKey(part);
            }
        }

        if (key == global::CuiSharp.Key.None)
        {
            throw new ArgumentException($"Unknown key \"{argument}\".", nameof(argument));
        }

        return (key, mods);
    }

    /// <summary>
    /// Puts the pointer somewhere without clicking: hover states, tooltips, and getting it off a
    /// control before a screenshot so the picture is not of a hover.
    /// </summary>
    private static string Move(HeadlessApp app, string argument)
    {
        string[] parts = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length != 2)
        {
            throw new ArgumentException("move needs two numbers: `move 10 20`.", nameof(argument));
        }

        return app.MoveTo(
            float.Parse(parts[0], CultureInfo.InvariantCulture),
            float.Parse(parts[1], CultureInfo.InvariantCulture)).Print();
    }

    /// <summary>
    /// Draws <paramref name="argument"/> frames and answers with the tree. One is the default;
    /// a count of zero or less is a client bug, and saying so beats drawing nothing quietly.
    /// </summary>
    private static string Frame(HeadlessApp app, string argument)
    {
        int frames = argument.Length == 0 ? 1 : int.Parse(argument, CultureInfo.InvariantCulture);
        if (frames < 1)
        {
            throw new ArgumentException($"frame needs a count of at least 1, not {frames}.");
        }

        return app.Frame(frames).Print();
    }

    /// <summary>
    /// Scrolls at a point: <c>wheel 120 400 -8</c> hovers the sidebar and turns the wheel eight
    /// notches down. That is how a control below a scroll area's fold is reached before it can
    /// be clicked; give the spring a <c>frame</c> or two to settle.
    /// </summary>
    private static string Wheel(HeadlessApp app, string argument)
    {
        string[] parts = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length is < 3 or > 4)
        {
            throw new ArgumentException("wheel needs three numbers and an optional fourth: `wheel 120 400 -8 [0]`.", nameof(argument));
        }

        return app.ScrollAt(
            float.Parse(parts[0], CultureInfo.InvariantCulture),
            float.Parse(parts[1], CultureInfo.InvariantCulture),
            float.Parse(parts[2], CultureInfo.InvariantCulture),
            parts.Length == 4 ? float.Parse(parts[3], CultureInfo.InvariantCulture) : 0f).Print();
    }

    private static string SavePng(HeadlessApp app, string argument)
    {
        string path = app.SavePng(argument.Length == 0 ? null : argument);
        return path;
    }

    internal static void Answer(TextWriter sink, bool ok, string payload, int limit = MaxAnswerBytes)
    {
        sink.Write(FrameAnswer(ok, payload, limit));
        sink.Flush();
    }

    internal static async Task AnswerAsync(TextWriter sink, bool ok, string payload, CancellationToken ct)
    {
        await sink.WriteAsync(FrameAnswer(ok, payload, MaxAnswerBytes).AsMemory(), ct).ConfigureAwait(false);
        await sink.FlushAsync(ct).ConfigureAwait(false);
    }

    private static string FrameAnswer(bool ok, string payload, int limit)
    {
        int bytes = Encoding.UTF8.GetByteCount(payload);
        if (bytes > limit)
        {
            // Bounded, and honest about it: a client that asked for too much learns the size and
            // the limit rather than reading a tree that quietly stops halfway.
            payload =
                $"The answer is {bytes} bytes, past this protocol's {limit}-byte limit. " +
                "Ask for less: one control, one page of the tree, or a smaller window.";
            ok = false;
            bytes = Encoding.UTF8.GetByteCount(payload);
        }

        return $"{(ok ? "CUI-OK" : "CUI-ERR")} {bytes}\n{payload}\n";
    }
}
