// Hand-written, not generated. Live attach: a tool on the same machine drives the window a human
// is looking at, without taking the loop from CUI. Steps must run outside a frame — CUI clears the
// per-frame input it reads at the end of one — so the session needs a safe point between frames,
// and there are two ways to get one (LiveSession.Boundary):
//
//  MessagePump    Windows. CUI pumps messages inside cui__plat_wait, between presenting a completed
//                 frame and beginning the next one (platform/cui_app_win32.c), so a message-only
//                 window on that thread is a boundary per frame — and posting to it wakes an idle
//                 loop from any thread.
//  FrameCallback  every other backend. No managed code runs between frames there and nothing can
//                 wake the wait, so the draw callback ends the frame, then runs the boundary. Input
//                 injected there survives until cui_begin_frame processes it (including hover and
//                 Tab navigation). The next callback records and ends the responding frame before
//                 capturing it. An idle heartbeat lets queued work reach a sleeping window.
//
// CUI still owns the loop and every cui_begin_frame; its later cui_end_frame is idempotent.
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using CuiSharp.Interop;

namespace CuiSharp.Hosting;

/// <summary>
/// A driven window: commands arrive from another thread or over a local named pipe, run as
/// multi-frame state machines on the window thread at CUI's own frame boundaries, and answer with
/// the frame that reacted.
/// </summary>
internal sealed class LiveSession : IDisposable
{
    /// <summary>Where the session gets its safe point between frames.</summary>
    internal enum Boundary
    {
        /// <summary>Windows: a message-only window pumped inside CUI's wait, woken by a post.</summary>
        MessagePump,

        /// <summary>Every other backend: after the draw callback ends the frame, pumped by a wakeup.</summary>
        FrameCallback,
    }

    /// <summary>Active session and generation as one published value, so readers never pair one with the other's stale half.</summary>
    private sealed record Published(long Generation, LiveSession? Session);

    private static readonly Lock StaticGate = new();
    private static Published _published = new(0, null);
    [ThreadStatic] private static LiveSession? _threadSession;

    /// <summary>
    /// The boundary a new session uses, forced so a test can drive the frame-callback boundary on a
    /// machine where the message pump is the default. Null picks it by platform.
    /// </summary>
    [ThreadStatic] internal static Boundary? ForcedBoundary;

    /// <summary>
    /// Longest an idle window sleeps between frames when the queue is empty, in seconds. The
    /// frame-callback boundary cannot be woken from another thread, so it wakes itself: this is the
    /// cost of a command reaching an idle window, and the only CPU an attached but idle app uses.
    /// </summary>
    internal const float IdleHeartbeatSeconds = 0.5f;

    // Callback guards belong to the window thread, never to a background surface's painter.
    internal static LiveSession? CurrentThread => _threadSession;
    internal static LiveSession? ForContext(nint ctx) =>
        _threadSession is { } session && session._ctx == ctx ? session : null;

    /// <summary>The session of the window this process is showing, or null when nothing is driven.</summary>
    internal static LiveSession? Active => Volatile.Read(ref _published).Session;

    /// <summary>Counts publishes (bind and dispose), so a watcher can tell a fresh session from the one it closed.</summary>
    internal static long Generation => Volatile.Read(ref _published).Generation;

    internal const string EnvironmentVariable = "CUISHARP_LIVE";
    internal const string DirectoryEnvironmentVariable = "CUISHARP_LIVE_DIR";
    internal const string Argument = "--live";

    private const uint WmBoundary = Win32.WmApp + 1;
    private const nint TimerId = 0x2C1;
    private const uint TimerMs = 10;
    private const string ClassName = "CuiSharpLiveMessage";
    private const int MaxQueue = 64;
    private const long MaxPixelPayloadBytes = 64L * 1024 * 1024;

    private readonly CuiAppOptions _options;
    private readonly UiFrameState _frameState;
    private readonly Boundary _boundary;
    private readonly FrameRecorder _recorder = new();
    private readonly Lock _gate = new();
    private readonly Queue<Command> _queue = [];
    private readonly List<string> _faults = [];
    private readonly CancellationTokenSource _pipeCts = new();
    private readonly Task _pipeTask;
    private NamedPipeServerStream? _pipeServer;
    internal Task PipeCompletion => _pipeTask;

    private nint _messageHwnd;
    private nint _app;
    private nint _ctx;
    private nint _cuiWindow;
    private bool _bound;
    private readonly bool _reserved;

    private Command? _active;
    private Command? _completing;
    private Command? _cancelCleanup;
    private ulong _armedFrame;
    private ulong _cancelFrame;
    private ulong _steppedFrame;
    private ulong _lastInjectedFrame;
    private bool _armed;
    private int _callbackDepth;
    private uint _heldButtons;
    private Key _injectedKey;
    private bool _timerArmed;
    private volatile bool _closeRequested;
    private volatile bool _closing;
    private bool _disposed;
    private LiveSnapshot? _lastSnapshot;

    /// <summary>The local named pipe this session listens on.</summary>
    internal string PipeName { get; }

    /// <summary>The discovery file written for <c>dotnet cui --attach</c> and <c>dotnet cui ps</c>.</summary>
    internal string DiscoveryFilePath { get; }

    /// <summary>
    /// Runs on the window thread right after a press step is injected. A test uses it to cancel at
    /// the one moment no polling can hit deterministically: after Down, before any later step.
    /// </summary>
    internal Action? AfterPressHookForTests;

    /// <summary>
    /// Runs on the window thread right after a release step is injected, for deterministic
    /// cancel-after-Up tests.
    /// </summary>
    internal Action? AfterReleaseHookForTests;

    internal LiveSession(CuiAppOptions? options = null, UiFrameState? frameState = null)
    {
        _options = options ?? new CuiAppOptions();
        _frameState = frameState ?? new UiFrameState();
        _boundary = ForcedBoundary ?? (OperatingSystem.IsWindows() ? Boundary.MessagePump : Boundary.FrameCallback);

        lock (StaticGate)
        {
            if (_published.Session is not null)
            {
                throw new InvalidOperationException("A live session is already active in this process.");
            }
        }

        if (_boundary == Boundary.MessagePump)
        {
            if (!OperatingSystem.IsWindows())
            {
                throw new PlatformNotSupportedException("The message-pump boundary is Windows-only.");
            }

            if (!CreateMessageWindow())
            {
                throw new IOException(
                    $"Live attach was requested and the message window could not be created (Win32 error {Marshal.GetLastPInvokeError()}).");
            }
        }

        string nonce = Guid.NewGuid().ToString("N")[..12];
        PipeName = $"cui-live-{Environment.ProcessId}-{nonce}";
        DiscoveryFilePath = Path.Combine(GetDiscoveryDirectory(), $"{PipeName}.json");
        _reserved = true;
        _threadSession = this;
        _pipeTask = Task.Run(() => RunPipeServerAsync(_pipeCts.Token));
    }

    /// <summary>Where live sessions publish their discovery records on this machine.</summary>
    internal static string GetDiscoveryDirectory()
    {
        string? custom = Environment.GetEnvironmentVariable(DirectoryEnvironmentVariable);
        return !string.IsNullOrWhiteSpace(custom)
            ? Path.GetFullPath(custom)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "cuisharp", "live");
    }

    /// <summary>True when this process was asked to let a tool drive its window.</summary>
    internal static bool Requested(string[]? args = null) =>
        Environment.GetEnvironmentVariable(EnvironmentVariable) is "1" or "true" or "yes" or "on"
        || (args ?? Environment.GetCommandLineArgs()).Contains(Argument, StringComparer.Ordinal);

    /// <summary>
    /// Completes the session with the window that is now drawing. Called from the first draw
    /// callback; the session is only published — only waitable and submittable — once bound.
    /// </summary>
    internal void Bind(nint app, nint ctx, nint windowHandle = 0)
    {
        if (_bound)
        {
            return;
        }

        _app = app;
        _ctx = ctx;
        _cuiWindow = windowHandle != 0 ? windowHandle : Native.AppNativeWindow(app);
        WidgetRecorder.Attach(_recorder, enabled: true);
        _bound = true;
        WriteDiscoveryFile();
        lock (StaticGate)
        {
            _published = new Published(_published.Generation + 1, this);
        }
    }

    /// <summary>
    /// Waits for the session published after <paramref name="previousGeneration"/> — read before
    /// the window started, so a session left over from the last test is never mistaken for the
    /// fresh one.
    /// </summary>
    internal static LiveSession WaitForActive(long previousGeneration, TimeSpan timeout)
    {
        Stopwatch clock = Stopwatch.StartNew();
        while (true)
        {
            Published state = Volatile.Read(ref _published);
            if (state.Generation != previousGeneration && state.Session is { } session)
            {
                return session;
            }

            if (clock.Elapsed > timeout)
            {
                throw new InvalidOperationException(
                    "No live session started: the app never drew a first frame with live attach within the timeout.");
            }

            Thread.Sleep(5);
        }
    }

    /// <summary>Looks at the current UI: the tree the next recorded frame draws, and its pixels.</summary>
    internal Task<LiveSnapshot> SnapshotAsync(bool pixels = true, CancellationToken cancellation = default) =>
        Submit([new(StepKind.Capture)], pixels, cancellation);

    /// <summary>Moves the pointer and answers with the frame that shows the hover.</summary>
    internal Task<LiveSnapshot> MoveAsync(float x, float y, bool pixels = true, CancellationToken cancellation = default) =>
        Submit([new(StepKind.Move, x, y), new(StepKind.Capture)], pixels, cancellation);

    /// <summary>
    /// Clicks a point: move, press, release, then the frame that reacted — CUI reports the click
    /// on the release frame and a handler's effect is drawn by the one after it.
    /// </summary>
    internal Task<LiveSnapshot> ClickAsync(float x, float y, bool pixels = true, CancellationToken cancellation = default) =>
        Submit(
        [
            new(StepKind.Move, x, y),
            new(StepKind.Down),
            new(StepKind.Up),
            new(StepKind.Capture),
        ], pixels, cancellation);

    /// <summary>
    /// Clicks the same point twice before one captured frame. CUI counts presses that arrive
    /// before the next begin-frame together, so the two clicks are one double click and the
    /// target cannot move or disappear between them.
    /// </summary>
    internal Task<LiveSnapshot> DoubleClickAsync(float x, float y, bool pixels = false, CancellationToken cancellation = default) =>
        Submit(
        [
            new(StepKind.Move, x, y),
            new(StepKind.Down),
            new(StepKind.Up),
            new(StepKind.Down),
            new(StepKind.Up),
            new(StepKind.Capture),
        ], pixels, cancellation);

    internal Task<LiveSnapshot> PressAsync(float x, float y, MouseButton button = MouseButton.Left, bool pixels = false, CancellationToken cancellation = default) =>
        Submit([new(StepKind.Move, x, y), new(StepKind.Down, Button: button), new(StepKind.Capture)], pixels, cancellation);

    internal Task<LiveSnapshot> ReleaseAsync(float x, float y, MouseButton button = MouseButton.Left, bool pixels = false, CancellationToken cancellation = default) =>
        Submit([new(StepKind.Move, x, y), new(StepKind.Up, Button: button), new(StepKind.Capture)], pixels, cancellation);

    internal Task<LiveSnapshot> DragAsync(float x1, float y1, float x2, float y2, int steps = 8, MouseButton button = MouseButton.Left, CancellationToken cancellation = default)
    {
        steps = Math.Max(1, steps);
        Step[] seq = new Step[steps + 4];
        seq[0] = new(StepKind.Move, x1, y1);
        seq[1] = new(StepKind.Down, Button: button);
        for (int i = 1; i <= steps; i++)
        {
            float t = i / (float)steps;
            seq[i + 1] = new(StepKind.Move, x1 + (x2 - x1) * t, y1 + (y2 - y1) * t);
        }

        seq[steps + 2] = new(StepKind.Up, Button: button);
        seq[steps + 3] = new(StepKind.Capture);
        return Submit(seq, pixels: false, cancellation);
    }

    /// <summary>Scrolls at a point and answers with the frame that reacted.</summary>
    internal Task<LiveSnapshot> WheelAsync(float x, float y, float dx, float dy, CancellationToken cancellation = default) =>
        Submit([new(StepKind.Move, x, y), new(StepKind.Wheel, dx, dy), new(StepKind.Capture)], pixels: false, cancellation);

    /// <summary>Reports window focus and answers with the resulting frame.</summary>
    internal Task<LiveSnapshot> FocusAsync(CancellationToken cancellation = default) =>
        Submit([new(StepKind.Focus), new(StepKind.Capture)], pixels: false, cancellation);

    internal async Task<string> WaitForIdleAsync(double seconds, CancellationToken cancellation = default)
    {
        System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            LiveSnapshot snap = await FrameAsync(1, capture: true, cancellation).ConfigureAwait(false);
            // Idleness is the window's own dispatcher: it counts running work, queued applies
            // and a due frame, and nothing another window in this process is doing.
            if (_frameState.Work?.IsIdle ?? true)
            {
                return snap.Print();
            }

            if (clock.Elapsed.TotalSeconds >= seconds)
            {
                throw new InvalidOperationException($"Background work did not become idle within {seconds}s. Operations:\n{OperationRegistry.Format()}");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(2), cancellation).ConfigureAwait(false);
        }
    }

    private static uint ButtonBit(MouseButton button) => 1u << (int)button;

    /// <summary>Presses and releases a key across two frames, then captures the reacted frame.</summary>
    internal Task<LiveSnapshot> KeyAsync(Key key, CancellationToken cancellation = default) =>
        KeyAsync(key, default, cancellation);

    internal Task<LiveSnapshot> KeyAsync(Key key, Mods mods, CancellationToken cancellation = default) =>
        Submit([new(StepKind.KeyDown, Key: key, Mods: mods), new(StepKind.KeyUp, Key: key, Mods: mods), new(StepKind.Capture)], pixels: false, cancellation);

    /// <summary>Focuses and types UTF-8 text into the active input, then captures the reacted frame.</summary>
    internal Task<LiveSnapshot> TypeAsync(string text, CancellationToken cancellation = default) =>
        Submit([new(StepKind.Focus), new(StepKind.Text, Text: text), new(StepKind.Capture)], pixels: false, cancellation);

    /// <summary>Advances <paramref name="count"/> frames and optionally captures the final frame.</summary>
    internal Task<LiveSnapshot> FrameAsync(int count, bool capture = true, CancellationToken cancellation = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        Step[] steps = new Step[count];
        for (int i = 0; i < count - (capture ? 1 : 0); i++)
        {
            steps[i] = new Step(StepKind.Frame);
        }

        if (capture)
        {
            steps[^1] = new Step(StepKind.Capture);
        }

        return Submit(steps, pixels: false, cancellation);
    }

    /// <summary>Closes the window, exactly as its close button does.</summary>
    internal void RequestClose()
    {
        if (_disposed || _closing)
        {
            return;
        }
        // A pipe reader must not touch CUI's current-app pointer or running flag: both belong to
        // the UI thread, and teardown can free the app before a background caller reaches it.
        _closeRequested = true;
        Kick();
    }

    /// <summary>Wakes the window thread to look at the queue.</summary>
    internal void Kick()
    {
        if (!_disposed && !_closing && _messageHwnd != 0)
        {
            Win32.PostMessage(_messageHwnd, WmBoundary, 0, 0);
        }
    }

    /// <summary>Called when the visible CUI window receives WM_DESTROY or WM_NCDESTROY, before cui_app_destroy runs.</summary>
    internal void OnWindowDestroying(nint hwnd)
    {
        if (_cuiWindow != 0 && hwnd != _cuiWindow)
        {
            return;
        }

        _closing = true;
        FailAllPending("The live window closed before it could answer.");
    }

    private Task<LiveSnapshot> Submit(Step[] steps, bool pixels, CancellationToken cancellation)
    {
        if (cancellation.IsCancellationRequested)
        {
            return Task.FromCanceled<LiveSnapshot>(cancellation);
        }

        Command command = new(steps, pixels, _messageHwnd);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_closing)
            {
                throw new IOException("The live window is closing.");
            }

            if (_queue.Count >= MaxQueue)
            {
                throw new InvalidOperationException(
                    $"The live session already has {MaxQueue} commands waiting; send the next one after those answer.");
            }

            if (cancellation.CanBeCanceled)
            {
                command.Registration = cancellation.Register(
                    static state => ((Command)state!).Cancel(), command);
            }

            _queue.Enqueue(command);
        }

        // The frame-callback boundary has nothing to post to: the command waits for the frame that
        // FrameDrew keeps asking for (or, when the queue was empty, for the idle heartbeat).
        if (_boundary == Boundary.MessagePump && Win32.PostMessage(_messageHwnd, WmBoundary, 0, 0) == 0)
        {
            RemoveOrCancel(command);
            throw new IOException("The live session's message window is gone; the app is closing.");
        }

        return command.Tcs.Task;
    }

    private void RemoveOrCancel(Command target)
    {
        bool removed = false;
        lock (_gate)
        {
            int count = _queue.Count;
            for (int i = 0; i < count; i++)
            {
                Command other = _queue.Dequeue();
                if (ReferenceEquals(other, target))
                {
                    removed = true;
                }
                else
                {
                    _queue.Enqueue(other);
                }
            }
        }

        if (removed)
        {
            target.Discard();
        }
        else
        {
            target.Cancel();
        }
    }

    /// <summary>
    /// Runs on the window thread after cui_end_frame and before the next cui_begin_frame. With the
    /// message pump this is inside CUI's wait; otherwise it is the draw callback's tail. At most
    /// one step per frame, whatever else the same drain delivered.
    /// </summary>
    private void OnBoundary()
    {
        if (_disposed || _closing)
        {
            StopWake();
            return;
        }

        if (_callbackDepth > 0 || LiveResize.IsResizing(_cuiWindow))
        {
            // Somebody pumped messages from inside a draw callback, a deferred canvas painter, a
            // state disposer, or an OS modal resize loop. Nothing here is safe mid-frame: defer
            // and make sure a later boundary comes.
            if (HasWork())
            {
                WakeAgainSoon();
            }

            return;
        }

        try
        {
            if (!_bound)
            {
                if (HasWork())
                {
                    WakeAgainSoon();
                }

                return;
            }

            if (_closeRequested)
            {
                _closeRequested = false;
                if (_cuiWindow != 0 && OperatingSystem.IsWindows())
                {
                    Win32.PostMessage(_cuiWindow, Win32.WmClose, 0, 0);
                }
                else
                {
                    Native.AppQuit(_app); // NULL names the current app, on its owning thread.
                }

                return;
            }

            ulong frame = Native.FrameCount(_ctx);

            if (_cancelCleanup is not null)
            {
                // Wait until a frame has actually drawn and consumed the cleanup / pending input.
                if (frame == _cancelFrame)
                {
                    WakeAgainSoon();
                    return;
                }

                _cancelCleanup.Tcs.TrySetCanceled();
                _cancelCleanup = null;
            }

            if (_armed)
            {
                if (frame == _armedFrame)
                {
                    WakeAgainSoon();
                    return;
                }

                FinishCapture();
            }

            if (frame != _steppedFrame)
            {
                _active ??= Dequeue();
                Command? command = _active;
                if (command is not null)
                {
                    if (command.CancelRequested)
                    {
                        _active = null;
                        StartCancellationCleanup(command);
                    }
                    else if (command.Tcs.Task.IsCompleted)
                    {
                        command.Discard();
                        _active = null;
                    }
                    else if (command.Index >= command.Steps.Length)
                    {
                        command.Discard();
                        command.Tcs.TrySetResult(new LiveSnapshot(frame, [], null, 0, 0, _frameState.FrameReady));
                        _active = null;
                    }
                    else
                    {
                        Apply(command.Steps[command.Index++], command, frame);
                        _steppedFrame = frame;
                        if (command.CancelRequested)
                        {
                            if (ReferenceEquals(_completing, command))
                            {
                                _armed = false;
                                _completing = null;
                            }

                            _active = null;
                            StartCancellationCleanup(command);
                        }
                    }
                }
            }
        }
        catch (Exception error)
        {
            _completing?.CompleteWithFault(error);
            _active?.CompleteWithFault(error);
            _cancelCleanup?.CompleteWithFault(error);
            _armed = false;
            _completing = null;
            _active = null;
            _cancelCleanup = null;
            ReleaseInjectedInput();
        }

        if (HasWork())
        {
            WakeAgainSoon();
        }
        else
        {
            StopWake();
        }
    }

    private void Apply(Step step, Command command, ulong frame)
    {
        switch (step.Kind)
        {
            case StepKind.Frame:
                break;
            case StepKind.Move:
                Native.InputMouseMove(_ctx, step.X, step.Y);
                _lastInjectedFrame = frame;
                break;
            case StepKind.Down:
                Native.InputMouseButton(_ctx, step.Button, 1);
                _heldButtons |= ButtonBit(step.Button);
                _lastInjectedFrame = frame;
                AfterPressHookForTests?.Invoke();
                break;
            case StepKind.Up:
                Native.InputMouseButton(_ctx, step.Button, 0);
                _heldButtons &= ~ButtonBit(step.Button);
                _lastInjectedFrame = frame;
                AfterReleaseHookForTests?.Invoke();
                break;
            case StepKind.Wheel:
                Native.InputScroll(_ctx, step.X, step.Y);
                _lastInjectedFrame = frame;
                break;
            case StepKind.Focus:
                Native.InputFocus(_ctx, 1);
                _lastInjectedFrame = frame;
                break;
            case StepKind.KeyDown:
                // Do not take ownership of a key the human already holds.
                if (Native.KeyDown(_ctx, step.Key) == 0)
                {
                    Native.InputKey(_ctx, step.Key, 1, (int)step.Mods);
                    _injectedKey = step.Key;
                }
                _lastInjectedFrame = frame;
                break;
            case StepKind.KeyUp:
                if (_injectedKey == step.Key && _injectedKey != Key.None)
                {
                    Native.InputKey(_ctx, step.Key, 0, (int)step.Mods);
                    _injectedKey = Key.None;
                }
                _lastInjectedFrame = frame;
                break;
            case StepKind.Text:
                if (step.Text is { Length: > 0 } text)
                {
                    ApplyText(text);
                }

                _lastInjectedFrame = frame;
                break;
            case StepKind.Capture:
                WidgetRecorder.BeginFrame(_recorder);
                _armed = true;
                _armedFrame = frame;
                _completing = command;
                break;
        }

        Native.RequestRedraw(_ctx);
    }

    /// <summary>Increments the managed callback nesting depth so boundaries inside nested pumps defer.</summary>
    internal void EnterCallback() => _callbackDepth++;

    /// <summary>Decrements the managed callback nesting depth.</summary>
    internal void ExitCallback()
    {
        if (_callbackDepth > 0)
        {
            _callbackDepth--;
        }
    }

    /// <summary>
    /// The managed draw callback is starting. Every boundary until <see cref="SealFrame"/> defers:
    /// a modal dialog pumped from the callback would otherwise dispatch one mid-frame.
    /// </summary>
    internal void EnterFrame()
    {
        _callbackDepth++;
        if (!_armed || !_bound)
        {
            return;
        }

        // If an extra frame slipped in before the boundary ran (e.g. a modal resize callback),
        // restart the recording so a snapshot never mixes widgets from two frames.
        ulong current = Native.FrameCount(_ctx);
        if (current != _armedFrame + 1)
        {
            WidgetRecorder.BeginFrame(_recorder);
            _armedFrame = current - 1;
        }
    }

    /// <summary>
    /// Copies recorded labels before their frame arena is reused. With the frame-callback boundary,
    /// ends the frame before injecting the next step; CUI's own later end is a no-op, so it cannot
    /// erase that input. The callback guard stays up through layout, paint and state disposal.
    /// </summary>
    internal void SealFrame()
    {
        try
        {
            if (_armed && _bound)
            {
                _recorder.SealPendingText();
            }

            if (_boundary == Boundary.FrameCallback && _bound && !_disposed && !_closing && _callbackDepth == 1)
            {
                Native.EndFrame(_ctx);
            }
        }
        finally
        {
            if (_callbackDepth > 0)
            {
                _callbackDepth--;
            }
        }

        if (_boundary == Boundary.FrameCallback)
        {
            OnBoundary();
            return;
        }

        if (_armed && _bound && Native.FrameCount(_ctx) == _armedFrame + 1)
        {
            Win32.PostMessage(_messageHwnd, WmBoundary, 0, 0);
        }
    }

    /// <summary>
    /// Called at the end of the draw callback: a frame that just drew asks for the next one while a
    /// command is still running, and for the idle heartbeat when nothing is left to do.
    /// </summary>
    internal void FrameDrew()
    {
        if (_boundary != Boundary.FrameCallback || !_bound || _disposed || _closing)
        {
            return;
        }

        bool pending = HasWork();
        if (pending)
        {
            Native.RequestRedraw(_ctx);
        }

        Native.RequestWakeup(_ctx, pending ? 0f : IdleHeartbeatSeconds);
    }

    private void FinishCapture()
    {
        Command command = _completing!;
        _armed = false;
        _completing = null;
        WidgetRecorder.EndFrame(_recorder, previous: null, _ctx);
        command.Discard();
        if (command.CancelRequested)
        {
            command.Tcs.TrySetCanceled();
            return;
        }

        SemanticWidget[] entries = [.. _recorder.Entries];
        ulong frame = Native.FrameCount(_ctx);
        bool ready = _frameState.FrameReady;
        byte[]? pixels = null;
        int width = 0, height = 0;
        if (command.WantPixels)
        {
            (pixels, width, height) = CapturePixels();
        }

        LiveSnapshot snapshot = new(frame, entries, pixels, width, height, ready);
        _lastSnapshot = snapshot;
        command.Tcs.TrySetResult(snapshot);
    }

    private unsafe void ApplyText(string text)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(text + "\0");
        fixed (byte* p = utf8)
        {
            Native.InputText(_ctx, (nint)p);
        }
    }

    private unsafe (byte[] Pixels, int Width, int Height) CapturePixels()
    {
        if (_app == 0)
        {
            // cui_app_screenshot is the only way to read a presented frame back, and it needs the
            // cui_app* the app loop keeps private: on Windows the window's user data hands it back,
            // and no other backend does. The tree, the rectangles and every input step still work
            // there; only the photograph of the frame does not.
            throw new IOException(
                "Pixel capture needs the native app, which only the Windows backend lets a live session recover on this " +
                "platform. Describe the frame with `dotnet cui tree` or `layout`, or run the app headless for a picture.");
        }

        nint data = Native.GetDrawData(_ctx);
        if (data == 0)
        {
            throw new IOException("No completed frame to capture.");
        }

        NativeDrawData frame = *(NativeDrawData*)data;
        int w = frame.WidthPx, h = frame.HeightPx;
        if (w <= 0 || h <= 0)
        {
            throw new IOException($"The completed frame reported a {w}x{h} pixel area.");
        }

        long bytes = checked((long)w * h * 4);
        if (bytes > MaxPixelPayloadBytes)
        {
            throw new IOException(
                $"A {w}x{h} frame is {bytes} bytes, past the live session's {MaxPixelPayloadBytes}-byte pixel cap.");
        }

        byte[] buffer = new byte[(int)bytes];
        fixed (byte* p = buffer)
        {
            if (Native.AppScreenshot(_app, (nint)p, w, h) == 0)
            {
                throw new IOException($"cui_app_screenshot rejected the {w}x{h} frame buffer.");
            }
        }

        return (buffer, w, h);
    }

    /// <summary>
    /// A dropped cancel must not land as a click or acknowledge before an already-injected step
    /// has been consumed by a frame: if a press is down, park and release; if any step was
    /// injected on the current frame count, wait for one frame to draw before acknowledging.
    /// </summary>
    private void StartCancellationCleanup(Command command)
    {
        command.Discard();
        ulong currentFrame = _bound ? Native.FrameCount(_ctx) : 0;
        if (_heldButtons != 0 || _injectedKey != Key.None)
        {
            if (_heldButtons != 0)
            {
                Native.InputMouseLeave(_ctx);
            }

            ReleaseInjectedInput();
            _cancelCleanup = command;
            _cancelFrame = currentFrame;
            return;
        }

        if (_bound && _lastInjectedFrame != 0 && currentFrame == _lastInjectedFrame)
        {
            Native.RequestRedraw(_ctx);
            _cancelCleanup = command;
            _cancelFrame = currentFrame;
            return;
        }

        command.Tcs.TrySetCanceled();
    }

    private void ReleaseInjectedInput()
    {
        if (!_bound || _closing)
        {
            return;
        }

        for (int value = (int)MouseButton.Left; value <= (int)MouseButton.Middle; value++)
        {
            MouseButton button = (MouseButton)value;
            if ((_heldButtons & ButtonBit(button)) != 0)
            {
                Native.InputMouseButton(_ctx, button, 0);
            }
        }

        _heldButtons = 0;
        if (_injectedKey != Key.None)
        {
            Native.InputKey(_ctx, _injectedKey, 0, 0);
            _injectedKey = Key.None;
        }
        Native.RequestRedraw(_ctx);
    }

    private bool HasWork()
    {
        lock (_gate)
        {
            return _closeRequested || _queue.Count > 0 || _active is not null || _completing is not null || _cancelCleanup is not null;
        }
    }

    private void WakeAgainSoon()
    {
        if (_timerArmed || _messageHwnd == 0 || _disposed || _closing)
        {
            return;
        }

        if (Win32.SetTimer(_messageHwnd, TimerId, TimerMs, 0) != 0)
        {
            _timerArmed = true;
        }
        else
        {
            FailAllPending("The live session's wake timer could not be armed.");
        }
    }

    private void StopWake()
    {
        if (!_timerArmed)
        {
            return;
        }

        _timerArmed = false;
        Win32.KillTimer(_messageHwnd, TimerId);
    }

    private Command? Dequeue()
    {
        lock (_gate)
        {
            return _queue.Count == 0 ? null : _queue.Dequeue();
        }
    }

    private void FailAllPending(string message)
    {
        List<Command> unfinished = [];
        lock (_gate)
        {
            unfinished.AddRange(_queue);
            _queue.Clear();
            if (_active is not null)
            {
                unfinished.Add(_active);
            }

            if (_completing is not null && !ReferenceEquals(_completing, _active))
            {
                unfinished.Add(_completing);
            }

            if (_cancelCleanup is not null
                && !ReferenceEquals(_cancelCleanup, _active)
                && !ReferenceEquals(_cancelCleanup, _completing))
            {
                unfinished.Add(_cancelCleanup);
            }

            _active = null;
            _completing = null;
            _cancelCleanup = null;
            _armed = false;
        }

        foreach (Command command in unfinished)
        {
            command.Discard();
            command.Tcs.TrySetException(new InvalidOperationException(message));
        }
    }

    // ---- NamedPipe server & protocol execution ------------------------------------------------

    private async Task RunPipeServerAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using NamedPipeServerStream server = new(
                        PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    lock (_gate)
                    {
                        if (_disposed)
                        {
                            return;
                        }

                        _pipeServer = server;
                    }
                    try
                    {
                        await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                        await ServePipeClientAsync(server, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        lock (_gate)
                        {
                            _pipeServer = null;
                        }
                    }
                }
                catch (Exception error) when (error is IOException or ObjectDisposedException)
                {
                    if (!ct.IsCancellationRequested)
                    {
                        await Task.Delay(25, ct).ConfigureAwait(false);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    private async Task ServePipeClientAsync(NamedPipeServerStream stream, CancellationToken ct)
    {
        using CancellationTokenSource connection = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using StreamReader reader = new(stream, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
        using StreamWriter writer = new(stream, new UTF8Encoding(false), bufferSize: 1024, leaveOpen: true);

        await writer.WriteAsync($"CUI-READY {_options.Width} {_options.Height}\n".AsMemory(), ct).ConfigureAwait(false);
        await writer.FlushAsync(ct).ConfigureAwait(false);

        // The sole reader keeps watching for EOF even while a command awaits UI frames. A bounded
        // queue permits pipelining without letting a client retain unlimited commands in the app.
        Channel<string> lines = Channel.CreateBounded<string>(new BoundedChannelOptions(MaxQueue)
        {
            SingleReader = true,
            SingleWriter = true,
        });
        Task<string?> receiving = ReceiveCommandsAsync(reader, lines.Writer, connection);
        try
        {
            await foreach (string line in lines.Reader.ReadAllAsync(connection.Token).ConfigureAwait(false))
            {
                int space = line.IndexOf(' ', StringComparison.Ordinal);
                string command = (space < 0 ? line : line[..space]).ToLowerInvariant();
                string argument = space < 0 ? "" : line[(space + 1)..];
                if (command is "quit" or "exit")
                {
                    await HeadlessLoop.AnswerAsync(writer, true, "", connection.Token).ConfigureAwait(false);
                    RequestClose();
                    return;
                }

                try
                {
                    string payload = await ExecuteCommandAsync(command, argument, connection.Token).ConfigureAwait(false);
                    await HeadlessLoop.AnswerAsync(writer, true, payload, connection.Token).ConfigureAwait(false);
                }
                catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException or FormatException or OverflowException)
                {
                    connection.Token.ThrowIfCancellationRequested();
                    await HeadlessLoop.AnswerAsync(writer, false, error.Message, connection.Token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (connection.IsCancellationRequested)
        {
            // Submit's task completes only after injected input cleanup has been consumed. Do not
            // accept another connection until that acknowledgement, even after the client left.
        }
        finally
        {
            connection.Cancel();
            string? complaint = await receiving.ConfigureAwait(false);
            if (complaint is not null && !ct.IsCancellationRequested)
            {
                await HeadlessLoop.AnswerAsync(writer, false, complaint, ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task<string?> ReceiveCommandsAsync(
        StreamReader reader, ChannelWriter<string> lines, CancellationTokenSource connection)
    {
        try
        {
            while (await HeadlessLoop.ReadCommandAsync(reader, connection.Token).ConfigureAwait(false) is { } read)
            {
                string line = read.Trim();
                if (line.Length == 0)
                {
                    continue;
                }

                if (!lines.TryWrite(line))
                {
                    return $"The live connection already has {MaxQueue} commands waiting; wait for an answer before sending more.";
                }
            }
            return null;
        }
        catch (ArgumentException error)
        {
            return error.Message;
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException)
        {
            return null;
        }
        finally
        {
            lines.TryComplete();
            connection.Cancel();
        }
    }

    /// <summary>Executes one headless-protocol command against the live window.</summary>
    internal async Task<string> ExecuteCommandAsync(string command, string argument, CancellationToken ct = default)
    {
        switch (command)
        {
            case "tree" or "print":
                {
                    LiveSnapshot snap = await SnapshotAsync(pixels: false, ct).ConfigureAwait(false);
                    return snap.Print(details: string.Equals(argument, "details", StringComparison.OrdinalIgnoreCase));
                }

            case "layout":
                {
                    LiveSnapshot snap = await SnapshotAsync(pixels: false, ct).ConfigureAwait(false);
                    return LayoutFormatter.Print(snap.Tree);
                }

            case "find":
                {
                    ArgumentException.ThrowIfNullOrEmpty(argument);
                    LiveSnapshot snap = await SnapshotAsync(pixels: false, ct).ConfigureAwait(false);
                    SemanticNode node = FindNode(snap, argument);
                    return node.Describe() + $" at {node.Rect}";
                }

            case "click":
                {
                    string[] parts = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (parts.Length == 0)
                    {
                        NativeVec2 p = Native.MousePos(_ctx);
                        LiveSnapshot pressed = await ClickAsync(p.X, p.Y, pixels: false, ct).ConfigureAwait(false);
                        return pressed.Print();
                    }

                    if (parts.Length == 2
                        && float.TryParse(parts[0], System.Globalization.NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
                        && float.TryParse(parts[1], System.Globalization.NumberStyles.Float, CultureInfo.InvariantCulture, out float y))
                    {
                        LiveSnapshot coordinate = await ClickAsync(x, y, pixels: false, ct).ConfigureAwait(false);
                        return coordinate.Print();
                    }

                    LiveSnapshot before = await SnapshotAsync(pixels: false, ct).ConfigureAwait(false);
                    SemanticNode node = FindNode(before, argument);
                    float cx = node.Rect.X + (node.Rect.W * 0.5f);
                    float cy = node.Rect.Y + (node.Rect.H * 0.5f);
                    LiveSnapshot after = await ClickAsync(cx, cy, pixels: false, ct).ConfigureAwait(false);
                    return after.Print();
                }

            case "double-click":
                {
                    string[] parts = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    float x;
                    float y;
                    if (parts.Length == 0)
                    {
                        NativeVec2 p = Native.MousePos(_ctx);
                        x = p.X;
                        y = p.Y;
                    }
                    else if (parts.Length == 2
                        && float.TryParse(parts[0], System.Globalization.NumberStyles.Float, CultureInfo.InvariantCulture, out x)
                        && float.TryParse(parts[1], System.Globalization.NumberStyles.Float, CultureInfo.InvariantCulture, out y))
                    {
                    }
                    else
                    {
                        // Resolve the target once: the first click may remove or rename it.
                        LiveSnapshot before = await SnapshotAsync(pixels: false, ct).ConfigureAwait(false);
                        SemanticNode node = FindNode(before, argument);
                        x = node.Rect.X + (node.Rect.W * 0.5f);
                        y = node.Rect.Y + (node.Rect.H * 0.5f);
                    }

                    LiveSnapshot snap = await DoubleClickAsync(x, y, cancellation: ct).ConfigureAwait(false);
                    return snap.Print();
                }

            case "right-click":
                {
                    float x;
                    float y;
                    string[] parts = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (parts.Length == 2
                        && float.TryParse(parts[0], System.Globalization.NumberStyles.Float, CultureInfo.InvariantCulture, out x)
                        && float.TryParse(parts[1], System.Globalization.NumberStyles.Float, CultureInfo.InvariantCulture, out y))
                    {
                    }
                    else if (parts.Length == 0)
                    {
                        NativeVec2 p = Native.MousePos(_ctx);
                        x = p.X;
                        y = p.Y;
                    }
                    else
                    {
                        LiveSnapshot before = await SnapshotAsync(pixels: false, ct).ConfigureAwait(false);
                        SemanticNode node = FindNode(before, argument);
                        x = node.Rect.X + (node.Rect.W * 0.5f);
                        y = node.Rect.Y + (node.Rect.H * 0.5f);
                    }

                    await PressAsync(x, y, MouseButton.Right, cancellation: ct).ConfigureAwait(false);
                    LiveSnapshot after = await ReleaseAsync(x, y, MouseButton.Right, cancellation: ct).ConfigureAwait(false);
                    return after.Print();
                }

            case "press":
            case "hold":
                {
                    float x;
                    float y;
                    MouseButton button = MouseButton.Left;
                    if (HeadlessLoop.TryCoordinates(argument, out float px, out float py, out string rest))
                    {
                        x = px;
                        y = py;
                        button = HeadlessLoop.ParseButton(rest);
                    }
                    else if (!string.IsNullOrWhiteSpace(argument))
                    {
                        LiveSnapshot before = await SnapshotAsync(pixels: false, ct).ConfigureAwait(false);
                        SemanticNode node = FindNode(before, argument);
                        x = node.Rect.X + (node.Rect.W * 0.5f);
                        y = node.Rect.Y + (node.Rect.H * 0.5f);
                    }
                    else
                    {
                        NativeVec2 p = Native.MousePos(_ctx);
                        x = p.X;
                        y = p.Y;
                    }

                    LiveSnapshot snap = await PressAsync(x, y, button, cancellation: ct).ConfigureAwait(false);
                    return snap.Print();
                }

            case "release":
                {
                    float x;
                    float y;
                    MouseButton button;
                    if (HeadlessLoop.TryCoordinates(argument, out float px, out float py, out string rest))
                    {
                        x = px;
                        y = py;
                        button = HeadlessLoop.ParseButton(rest);
                    }
                    else
                    {
                        NativeVec2 p = Native.MousePos(_ctx);
                        x = p.X;
                        y = p.Y;
                        button = HeadlessLoop.ParseButton(argument);
                    }

                    LiveSnapshot snap = await ReleaseAsync(x, y, button, cancellation: ct).ConfigureAwait(false);
                    return snap.Print();
                }

            case "drag":
                {
                    string[] parts = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (parts.Length < 4
                        || !float.TryParse(parts[0], System.Globalization.NumberStyles.Float, CultureInfo.InvariantCulture, out float x1)
                        || !float.TryParse(parts[1], System.Globalization.NumberStyles.Float, CultureInfo.InvariantCulture, out float y1)
                        || !float.TryParse(parts[2], System.Globalization.NumberStyles.Float, CultureInfo.InvariantCulture, out float x2)
                        || !float.TryParse(parts[3], System.Globalization.NumberStyles.Float, CultureInfo.InvariantCulture, out float y2))
                    {
                        throw new ArgumentException("drag needs `drag x1 y1 x2 y2 [steps] [button]`.", nameof(argument));
                    }

                    if (parts.Length > 6)
                    {
                        throw new ArgumentException("drag takes at most `x1 y1 x2 y2 [steps] [button]`.", nameof(argument));
                    }

                    int steps = 8;
                    if (parts.Length >= 5
                        && (!int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out steps) || steps < 1))
                    {
                        throw new ArgumentException($"drag steps must be a positive integer, not \"{parts[4]}\".", nameof(argument));
                    }

                    MouseButton button = parts.Length >= 6 ? HeadlessLoop.ParseButton(parts[5]) : MouseButton.Left;
                    LiveSnapshot snap = await DragAsync(x1, y1, x2, y2, steps, button, ct).ConfigureAwait(false);
                    return snap.Print();
                }

            case "move":
                {
                    string[] parts = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (parts.Length != 2)
                    {
                        throw new ArgumentException("move needs two numbers: `move 10 20`.", nameof(argument));
                    }

                    float x = float.Parse(parts[0], CultureInfo.InvariantCulture);
                    float y = float.Parse(parts[1], CultureInfo.InvariantCulture);
                    LiveSnapshot snap = await MoveAsync(x, y, pixels: false, ct).ConfigureAwait(false);
                    return snap.Print();
                }

            case "wheel":
                {
                    string[] parts = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (parts.Length is < 3 or > 4)
                    {
                        throw new ArgumentException("wheel needs three numbers and an optional fourth: `wheel 120 400 -8 [0]`.", nameof(argument));
                    }

                    float x = float.Parse(parts[0], CultureInfo.InvariantCulture);
                    float y = float.Parse(parts[1], CultureInfo.InvariantCulture);
                    float dy = float.Parse(parts[2], CultureInfo.InvariantCulture);
                    float dx = parts.Length == 4 ? float.Parse(parts[3], CultureInfo.InvariantCulture) : 0f;
                    LiveSnapshot snap = await WheelAsync(x, y, dx, dy, ct).ConfigureAwait(false);
                    return snap.Print();
                }

            case "focus":
                {
                    LiveSnapshot snap = await FocusAsync(ct).ConfigureAwait(false);
                    return snap.Print();
                }

            case "key":
                {
                    (Key key, Mods mods) = HeadlessLoop.ParseKeyMods(argument);
                    LiveSnapshot snap = await KeyAsync(key, mods, ct).ConfigureAwait(false);
                    return snap.Print();
                }

            case "value":
                {
                    if (string.IsNullOrWhiteSpace(argument))
                    {
                        throw new ArgumentException("value needs a label, kind-and-label, id or path.", nameof(argument));
                    }

                    LiveSnapshot snap = await SnapshotAsync(pixels: false, ct).ConfigureAwait(false);
                    return FindNode(snap, argument).Value ?? "";
                }

            case "clear":
                {
                    await KeyAsync(Key.A, Mods.Primary, ct).ConfigureAwait(false);
                    LiveSnapshot snap = await KeyAsync(Key.Backspace, ct).ConfigureAwait(false);
                    return snap.Print();
                }

            case "select-all":
                {
                    LiveSnapshot snap = await KeyAsync(Key.A, Mods.Primary, ct).ConfigureAwait(false);
                    return snap.Print();
                }

            case "type":
                {
                    LiveSnapshot snap = await TypeAsync(argument, ct).ConfigureAwait(false);
                    return snap.Print();
                }

            case "frame":
                {
                    int count = argument.Length == 0 ? 1 : int.Parse(argument, CultureInfo.InvariantCulture);
                    if (count < 1)
                    {
                        throw new ArgumentException($"frame needs a count of at least 1, not {count}.");
                    }

                    LiveSnapshot snap = await FrameAsync(count, capture: true, ct).ConfigureAwait(false);
                    return snap.Print();
                }

            case "pulse":
                {
                    int count = argument.Length == 0 ? 1 : int.Parse(argument, CultureInfo.InvariantCulture);
                    if (count < 1)
                    {
                        throw new ArgumentException($"pulse needs a count of at least 1, not {count}.");
                    }

                    await FrameAsync(count, capture: false, ct).ConfigureAwait(false);
                    return $"{count} heap {GC.GetTotalMemory(false)}";
                }

            case "wait":
                {
                    double seconds = argument.Length == 0
                        ? HeadlessLoop.DefaultWaitSeconds
                        : HeadlessLoop.ParseWaitSeconds(argument);
                    return await WaitReadyAsync(seconds, ct).ConfigureAwait(false);
                }

            case "wait-idle":
                {
                    double seconds = argument.Length == 0
                        ? HeadlessLoop.DefaultWaitSeconds
                        : HeadlessLoop.ParseWaitSeconds(argument);
                    return await WaitForIdleAsync(seconds, ct).ConfigureAwait(false);
                }

            case "waittext":
                {
                    int space = argument.IndexOf(' ', StringComparison.Ordinal);
                    if (space < 0)
                    {
                        throw new ArgumentException("waittext needs a timeout in seconds and a query: `waittext 5 Button \"Save\"`.", nameof(argument));
                    }

                    double seconds = HeadlessLoop.ParseWaitSeconds(argument[..space]);
                    string query = argument[(space + 1)..];
                    if (query.Trim().Length == 0)
                    {
                        throw new ArgumentException("waittext needs a query after the timeout.", nameof(argument));
                    }

                    return await WaitTextAsync(seconds, query, ct).ConfigureAwait(false);
                }

            case "faults":
                {
                    string drawing;
                    lock (_gate)
                    {
                        drawing = _faults.Count == 0 ? "" : string.Join("\n", _faults);
                    }

                    if (!argument.Contains("operations", StringComparison.OrdinalIgnoreCase)
                        && !argument.Contains("all", StringComparison.OrdinalIgnoreCase))
                    {
                        return drawing;
                    }

                    string operations = OperationRegistry.FormatFailures();
                    if (operations.Length == 0)
                    {
                        return drawing;
                    }

                    return drawing.Length == 0 ? operations : drawing + "\n" + operations;
                }

            case "ops":
                return OperationRegistry.Format();

            case "png":
                {
                    string path = argument.Length == 0
                        ? Path.Combine(Path.GetTempPath(), $"cui-{Guid.NewGuid():N}.png")
                        : Path.GetFullPath(argument);
                    LiveSnapshot snap = await SnapshotAsync(pixels: true, ct).ConfigureAwait(false);
                    SavePng(path, snap.Pixels!, snap.PixelWidth, snap.PixelHeight);
                    return path;
                }

            default:
                throw new InvalidOperationException($"Unknown command \"{command}\". Known: {string.Join(", ", HeadlessLoop.Known)}.");
        }
    }

    private static SemanticNode FindNode(LiveSnapshot snapshot, string query)
    {
        SemanticNode tree = snapshot.Tree;
        if (tree.TryFindUnique(WidgetQuery.Parse(query), out SemanticNode node))
        {
            return node;
        }

        throw new InvalidOperationException($"No widget matching \"{query}\". The frame drew:\n{tree.Print()}");
    }

    private Task<string> WaitReadyAsync(double seconds, CancellationToken ct) => WaitAsync(seconds, null, ct);

    private Task<string> WaitTextAsync(double seconds, string query, CancellationToken ct) => WaitAsync(seconds, query, ct);

    private async Task<string> WaitAsync(double seconds, string? query, CancellationToken ct)
    {
        Stopwatch watch = Stopwatch.StartNew();
        TimeSpan budget = TimeSpan.FromSeconds(seconds);
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(budget);
        int frames = 0;
        LiveSnapshot? last = null;
        try
        {
            while (watch.Elapsed < budget)
            {
                ct.ThrowIfCancellationRequested();
                Task<LiveSnapshot> pending = SnapshotAsync(pixels: false, deadline.Token);
                // A capture injects no input. The wait may end during a modal pump or a stalled
                // draw; its cancelled capture retires at the next boundary, without keeping
                // the protocol caller hostage to that frame. Observe a later teardown fault.
                _ = pending.ContinueWith(static task => { _ = task.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                last = await pending.WaitAsync(deadline.Token).ConfigureAwait(false);
                frames++;
                ct.ThrowIfCancellationRequested();
                bool satisfied = query is null ? last.Ready : last.Tree.TryFind(query, out _);
                if (watch.Elapsed >= budget || deadline.IsCancellationRequested)
                {
                    break;
                }

                if (satisfied)
                {
                    return last.Print();
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested)
        {
        }
        ct.ThrowIfCancellationRequested();
        throw new InvalidOperationException(query is null
            ? $"No frame marked itself ready within {seconds}s ({frames} frames drawn). " +
                "The app declares readiness with ui.MarkReady() once its data is complete."
            : $"No frame drew \"{query}\" within {seconds}s ({frames} frames drawn). " +
                (last is null ? "No frame completed during the wait." : $"The last frame drew:\n{last.Print()}"));
    }

    private static unsafe void SavePng(string path, byte[] pixels, int w, int h)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        byte[] pathBytes = Encoding.UTF8.GetBytes(path + "\0");
        fixed (byte* p = pixels)
        fixed (byte* name = pathBytes)
        {
            if (Native.WritePng((nint)name, (nint)p, w, h, w * 4) == 0)
            {
                throw new IOException($"Could not write {path}.");
            }
        }
    }

    private void WriteDiscoveryFile()
    {
        try
        {
            string directory = GetDiscoveryDirectory();
            Directory.CreateDirectory(directory);
            using MemoryStream stream = new();
            using (Utf8JsonWriter writer = new(stream, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                writer.WriteNumber("pid", Environment.ProcessId);
                writer.WriteString("pipe", PipeName);
                writer.WriteString("title", _options.Title ?? "");
                writer.WriteString("processPath", Environment.ProcessPath ?? "");
                writer.WriteString("workingDirectory", Directory.GetCurrentDirectory());
                writer.WriteNumber("width", _options.Width);
                writer.WriteNumber("height", _options.Height);
                writer.WriteEndObject();
            }

            File.WriteAllBytes(DiscoveryFilePath, stream.ToArray());
        }
        catch (IOException)
        {
            // Discovery is best-effort if the local appdata directory is locked.
        }
    }

    private void DeleteDiscoveryFile()
    {
        try
        {
            if (File.Exists(DiscoveryFilePath))
            {
                File.Delete(DiscoveryFilePath);
            }
        }
        catch (IOException)
        {
        }
    }

    // ---- the message window: wake, boundary, teardown ----------------------------------------

    private static bool _classRegistered;
    private static nint _instance;
    private static nint _wndProc;

    private unsafe bool CreateMessageWindow()
    {
        lock (StaticGate)
        {
            _instance = Win32.GetModuleHandle(null);
            if (!_classRegistered)
            {
                _wndProc = (nint)(delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nint>)&Proc;
                fixed (char* name = ClassName)
                {
                    Win32.WndClass windowClass = new()
                    {
                        WndProc = _wndProc,
                        Instance = _instance,
                        ClassName = (nint)name,
                    };
                    if (Win32.RegisterClass(in windowClass) == 0)
                    {
                        return false;
                    }
                }

                _classRegistered = true;
            }
        }

        nint hwnd = Win32.CreateWindowEx(
            0, ClassName, "CuiSharp Live", 0, 0, 0, 0, 0,
            Win32.HWNDMessage, 0, _instance, 0);
        _messageHwnd = hwnd;
        return hwnd != 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint Proc(nint hwnd, uint message, nint wparam, nint lparam)
    {
        if (message is WmBoundary || (message == Win32.WmTimer && wparam == TimerId))
        {
            Active?.OnBoundaryFor(hwnd);
            return 0;
        }

        return Win32.DefWindowProc(hwnd, message, wparam, lparam);
    }

    private void OnBoundaryFor(nint hwnd)
    {
        if (hwnd == _messageHwnd)
        {
            OnBoundary();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _closing = true;
        }

        DeleteDiscoveryFile();
        _pipeCts.Cancel();
        lock (_gate)
        {
            _pipeServer?.Dispose();
        }

        FailAllPending("The live app closed before it could answer.");
        if (ReferenceEquals(_threadSession, this))
        {
            _threadSession = null;
        }

        if (_bound)
        {
            WidgetRecorder.Attach(_recorder, enabled: false);
        }

        StopWake();
        if (_messageHwnd != 0)
        {
            Win32.DestroyWindow(_messageHwnd);
            _messageHwnd = 0;
        }

        lock (StaticGate)
        {
            if (_classRegistered)
            {
                Win32.UnregisterClass(ClassName, _instance);
                _classRegistered = false;
            }
        }

        if (_reserved)
        {
            lock (StaticGate)
            {
                if (ReferenceEquals(_published.Session, this) || _published.Session is null)
                {
                    _published = new Published(_published.Generation + 1, null);
                }
            }
        }

        // All reads/writes are cancellable and the active pipe is closed. Pending UI tasks were
        // failed above, so joining cannot depend on the window pumping another frame.
        try
        { _pipeTask.GetAwaiter().GetResult(); }
        finally { _pipeCts.Dispose(); }
    }

    private enum StepKind
    {
        Frame,
        Move,
        Down,
        Up,
        Wheel,
        Focus,
        KeyDown,
        KeyUp,
        Text,
        Capture,
    }

    private readonly struct Step(StepKind kind, float x = 0, float y = 0, Key Key = default, string? Text = null, Mods Mods = default, MouseButton Button = MouseButton.Left)
    {
        internal readonly StepKind Kind = kind;
        internal readonly float X = x;
        internal readonly float Y = y;
        internal readonly Key Key = Key;
        internal readonly string? Text = Text;
        internal readonly Mods Mods = Mods;
        internal readonly MouseButton Button = Button;
    }

    private sealed class Command(Step[] steps, bool pixels, nint messageHwnd)
    {
        internal readonly Step[] Steps = steps;
        internal readonly bool WantPixels = pixels;
        internal readonly nint MessageHwnd = messageHwnd;
        internal readonly TaskCompletionSource<LiveSnapshot> Tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationTokenRegistration Registration;
        internal int Index;

        internal void Discard() => Registration.Dispose();

        internal void Cancel()
        {
            CancelRequested = true;
            // Nothing to post with the frame callback: the frame the command is running in asks for
            // the next one while it is still pending, so the cancellation is seen anyway.
            if (MessageHwnd != 0)
            {
                Win32.PostMessage(MessageHwnd, WmBoundary, 0, 0);
            }
        }

        internal volatile bool CancelRequested;

        internal void CompleteWithFault(Exception error)
        {
            Discard();
            Tcs.TrySetException(error);
        }
    }
}

/// <summary>
/// One frame a driven window finished: what it drew, whether it marked itself ready, and the
/// pixels it presented. Immutable, so a reader cannot be overtaken by the next frame.
/// </summary>
internal sealed record LiveSnapshot(
    ulong Frame,
    SemanticWidget[] Entries,
    byte[]? Pixels,
    int PixelWidth,
    int PixelHeight,
    bool Ready = false)
{
    private SemanticNode? _tree;

    /// <summary>The frame's semantic tree.</summary>
    internal SemanticNode Tree => _tree ??= SemanticNode.Build(Entries);

    /// <summary>The frame's controls nested the way the app drew them.</summary>
    internal string Print(bool details = false) => Tree.Print(details: details);
}
