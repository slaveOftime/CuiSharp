# Hosting

Start with `CuiApp.Run(draw)` or `CuiApp.Run(component)`. Use `CuiApplication` if you also want
Microsoft dependency injection. All three use the same frame and background-work rules.

```csharp
var builder = CuiApplication.CreateBuilder(args);
builder.Services.AddSingleton<TodoService>();
builder.Services.AddSingleton<TodoPage>();
builder.Window.Title = "Todos";

using var app = builder.Build();
return app.Run<TodoPage>();
```

A `Component` owns ordinary C# state and rebuilds its UI in synchronous `Draw(Ui)`. Compose it
with `ui.Component(child)`. `OnInitialized()` runs once, just before its first draw. Exceptions
in initialization and drawing appear inline. There is no data binding or synchronization context.

## The frame contract

1. At the start of a frame, the host applies completed callbacks queued for **that window or
   surface**, on its drawing thread.
2. Draw reads state and builds the UI. Never block or await in Draw. `Ui` and its scopes cannot
   leave the frame.
3. A window draws for input, native animation, or app requests. Use `WantsFrames` for a rendered
   component that continuously changes, and `ui.RequestRedraw()` for one more frame. Background
   operations request frames automatically; they don't need either of those calls.

`CuiApp.Run` also draws during a native window resize. In a manual `CuiApp.Create`/`Frame()` loop,
`Frame()` ends the previous draw and starts the next one before returning. A `CuiSurface` (including
`TestApp` and `HeadlessApp`) instead draws only when driven. `FrameStats` reports the cost of app
drawing, not native layout and paint; a surface exposes its sample as `LastFrame`.

Set `CuiAppOptions.Direction = Direction.Rtl` once for a right-to-left app. A window wraps its
frames in a full-window RTL box because CUI's window description has no direction field; a headless
run sets the direction on its context instead. `CuiSurface.Create(..., direction: ...)`,
`TestApp.Start(..., direction: ...)` and `CuiBrowserOptions.Direction` take the same value, and
`Box.Direction` overrides it for a subtree. Load a font with the script's glyphs (the bundled faces
are Latin-only).

## Window placement, monitors and units

`CuiWindow.TryGetPlacement(out WindowPlacement)` reads the normal size and place while the window
still exists, and `CuiAppOptions.Placement` reopens at it. The placement is the whole record, not
just the corner: a positive saved size replaces `Width`/`Height` (still clamped to `MinWidth`/
`MinHeight`), and a window saved maximized reopens maximized. `Width`/`Height` are then only the
defaults for a first run. Headless runs use the saved normal size, not the desktop position or the
maximized state; `CUISHARP_VIEWPORT` overrides the size when set.

The fields do not share a unit, and that is the part that is easy to get wrong:

| Field | Unit |
|---|---|
| `X`, `Y` | desktop coordinates, y growing down: **physical pixels** on Windows and X11, **points** on macOS |
| `Width`, `Height` | **logical points**, the units of `CuiAppOptions.Width` |
| `HasPosition` | false: the backend tells the window nothing about where it is (Wayland), so the system picks |
| `State` | `Normal` or `Maximized`; a window closed from the taskbar reopens in the state it comes back in |

The position is a pixel and the size is a point. At 125% DPI a 1086-point window is 1358 pixels
wide while `X`/`Y` are already pixels, so never scale `X`/`Y` by `ui.DpiScale`: use `Monitors` for
pixel arithmetic and treat a placement as an opaque round trip.

On Windows the place is measured from the display's work area, which is the same pixel as the screen
except for the taskbar running along a display's top or left edge. That is the space CUI reports and
the space it applies, so a saved place is a round trip there: `WindowPlacementStore` assumes the
same space when it clamps, which keeps it consistent with what the window then does.

### Remembering it between runs

`WindowPlacementStore` is that round trip with a file behind it, so an app does not re-implement
the clamp, the monitor, the settle and the atomic write:

```csharp
using CuiSharp.Hosting;

WindowPlacementStore placement = new(Path.Combine(folder, "window.txt"));

CuiAppOptions options = new()
{
    Width = 1180,                      // a first run, before anything is saved
    Height = 760,
    Placement = placement.Placement,   // size, place, monitor and maximized state
    Closed = placement.Closed,         // saved before CUI frees the window
};

void Draw(Ui ui)
{
    placement.Observe(ui);             // keeps the file current when the session never closes
    // ...
}
```

- `Placement` is what `CuiAppOptions.Placement` takes: the saved normal bounds rebased onto the
  monitor they were saved on, then pulled back so a strip of the window stays on that monitor's work
  area — scaled by that display's DPI, because the place is a pixel and the strip a point. A display
  that is gone keeps the size and clears `HasPosition`, which is how the system is asked to choose
  the screen. The size travels with the record, so `Width`/`Height` in the options are only what a
  first run opens with.
- `Closed` writes the placement the window had when it closed, and runs once.
- `Observe` reads the frame's own window (`ui.Window`) once a frame — a native read that allocates
  nothing — and writes the file half a second after the window stops moving, asking for one more
  frame so the save happens even while the app sleeps. That is the save a logoff or a crash would
  otherwise lose; it is one small file, on the frame thread, once per drag.
- The file is written beside its destination and renamed over it, so an interrupted save leaves the
  previous one. A missing, corrupt or newer-version file is a first run, not an error.
- Where no window can be read (a headless run), `Closed` arrives with null, so the same callback runs.

### Catching the close

| What happened | `Closing` | `Closed` |
|---|---|---|
| caption close, Alt+F4/Cmd-Q, taskbar close, `ui.TitleBar`, `CuiWindow.RequestClose` | yes — return false to keep the window open | afterwards, with the final placement |
| `CuiApp.Quit` | no: the app decided to quit | afterwards, with the final placement |
| manual loop: `CuiApp.Dispose` | no | yes, with the placement |
| `CuiApp.Run` returning on any backend | — | yes, with placement captured before destruction |
| headless `quit`, end of input | — | yes, with null |
| the window could not be created at all | — | not called |

`Closing` runs on the owning frame thread at the next frame boundary on every desktop backend.
Native interception keeps the window alive while the app decides; requests before the boundary
coalesce, and returning false consumes that request without closing. `RequestClose` may be called
from another thread; it queues a request and wakes the owner, never touching CUI's context there.
`Closed` runs once after native teardown, with placement captured beforehand: record it and leave
the UI alone. Exceptions in window/draw/close callbacks propagate after native cleanup; they never
unwind through a reverse P/Invoke during live resizing.

### Monitors

`Monitors.All()` lists the displays as `MonitorInfo` — `Id`, `Name`, `Bounds`, `WorkArea`,
`IsPrimary`, `DpiScale` — `window.Monitor` is the one it is on, and `Monitors.ForPoint(x, y)` and
`Find(id)` answer the others. `Id` is what to save; `Name` is what to show a person, and it is the
same device string on Windows.

Windows only for now: `Monitors.IsSupported` says so, and a null answer means "ask the system",
never "there is no display". CUI still opens a window at a saved position there, and
`HasPosition = false` is how the system is asked to place it. macOS (`NSScreen`) and X11 (RANDR)
identities would each need an upstream CUI API, so nothing is guessed.

`window.Center()` centers the window's content in the work area of its current `Monitor`, and
`window.Center(monitor)` does the same on a chosen `MonitorInfo` — for example
`window.Center(Monitors.ForPoint(x, y))` for the display under a point. Work area and content size
are physical pixels, like `SetPosition`; without a monitor it does nothing where `Monitors` does
not answer, while an explicit monitor works wherever windows can place themselves.

The id is the OS device name (`\\.\DISPLAY2`): stable across restarts and across the desktop
being rearranged, but assigned by Windows rather than read from the monitor, so unplugging two
cables into different ports can swap two displays' names. A saved id that is not there any more
keeps the size and lets the system pick a screen.

### The window object

Use `CuiApp.Create` for direct access to the window on supported desktop backends. The `WindowCreated`
callback also supplies a `CuiWindow` under `CuiApp.Run` or `CuiApplication.Run` on every backend, at
creation, before the first frame, and never in a headless run. The host owns the native app handle,
so `NativeWindow` and `NativeDisplay` return CUI's borrowed platform handles on every desktop
backend; never destroy or close them yourself. Set `CuiAppOptions.AppId` to the Linux `.desktop`
file name without its extension for X11/Wayland desktop identity. On the frame thread, call `window.SetFollowSystemTheme(true)` for
System. For Light or Dark, stop following first, then set the theme via `Ui.Theme` in a hosted frame
or `app.SetTheme(...)` in a manual loop.

### A second window

`CuiApp.Run` owns one native `cui_app` and one window; CuiSharp does not manage a window group.
When an app needs a second top-level window — a launcher, a preview, a tool window — run a second
`CuiApp.Run` on a thread of its own and keep every native operation on its owning thread:

- **Own the thread.** Create, draw, move, center, hide and dispose the window on the thread that
  created it. A `CuiWindow` rejects native access from another thread; `RequestClose()` is the one
  call meant to cross threads.
- **Post requests through a small bridge.** Share only the state the other side needs behind a
  lock, cache the native handle while on its owning thread, and signal it by posting a message to
  that handle (`PostMessage`) or with `RequestClose()`. Read and apply the request inside the
  owning thread's window procedure or frame; never touch the `CuiWindow` from the sender.
- **Restore native hooks on their thread.** A subclassed window procedure or other native hook is
  installed on the owning thread; dispose it there as its loop exits.
- **Tear down explicitly.** At shutdown ask the second window to close, join its thread, then
  release the bridge. If the main window can hide to a tray icon, let its `Closing` callback hide
  it instead of closing, while the tray's Quit action removes the icon and lets its close proceed.

CUI has no owner, parent or show/hide/activate API for a second window, so those stay platform
calls in the app while `Center`, `TryGetPlacement`, `Closing` and `RequestClose` cover geometry and
lifetime. Dialogs, popovers and overlays cover most secondary UI inside one window; reach for a
second top-level window only when it has to float above the main window or outlive it on the
desktop, and keep the thread, bridge and teardown explicit rather than sharing UI objects across
threads.

## Async work

**Start on the frame thread. Work on the pool. Draw the result on the frame thread.**

| Need | Use |
|---|---|
| One save, load or computation | `Mutation` for `Task`; `Mutation<T>` for `Task<T>` |
| A scan, download, or other operation that reports as it runs | `Progressive<T>` — the newest snapshot wins |
| Every event matters or an external event source must wake an otherwise idle app | Neither is an event queue or a general-purpose UI dispatcher |

### One result

```csharp
using System.IO;
using CuiSharp;
using CuiSharp.Hosting;

var path = "notes.txt";
using var load = new Mutation<string>(ct => File.ReadAllTextAsync(path, ct));

return CuiApp.Run(ui =>
{
    if (ui.Button("Load", new() { Loading = load.IsRunning })) load.Run();
    if (load.Latest is { } text) ui.Label(text);
    if (load.Error is { } error) ui.Alert(error.Message, new() { Tone = Tone.Danger });
});
```

`Latest` is the last successful worker result (default until the first success or after `Cancel`).
A new run keeps the previous successful result until it succeeds. To distinguish a successful
null/default from no result, or to update UI state once, pass `apply` to `Mutation<T>` or
`onSuccess` to `Mutation`. The callback runs
before the next draw of the owner that takes the completion; `Latest` and `IsRunning` describe the
worker and may change before that callback runs. A throwing callback is contained and reported in
`Error` and, for a surface, in `Faults`. It does not roll back anything it already changed.
`ui.ActionButton` is optional; it calls the configured `Run()` and supplies loading and retry UI.

### Progress snapshots

```csharp
using System;
using System.Threading;
using System.Threading.Tasks;
using CuiSharp;
using CuiSharp.Hosting;

using var page = new ImportPage();
return CuiApp.Run(page);

sealed class ImportPage : Component
{
    private readonly Progressive<Progress> _import = new(ImportAsync) { FrameRate = 5 };

    protected override void Draw(Ui ui)
    {
        if (ui.Button("Import", new() { Loading = _import.IsRunning })) _import.Run();
        if (_import.IsRunning && ui.Button("Cancel")) _import.Cancel();
        if (_import.Latest is { } progress) ui.Label($"Imported {progress.Done} / 10");
        if (_import.Error is { } error) ui.Alert(error.Message, new() { Tone = Tone.Danger });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _import.Dispose();
        base.Dispose(disposing);
    }

    private static async Task ImportAsync(CancellationToken ct, Action<Progress> publish)
    {
        for (int done = 1; done <= 10; done++)
        {
            await Task.Delay(200, ct); // stand-in for importing one item
            publish(new Progress(done));
        }
    }

    private sealed record Progress(int Done);
}
```

Publish immutable snapshots, or transfer ownership so the producer no longer mutates the data.
Finish reporting before the worker task ends. `Latest` is one reference read, not a queue; read it
once into a local if multiple controls need to agree. A new run starts with `null` unless you pass
`initial`. `FrameRate` is the cadence this operation requests while active, not an FPS cap. `0`
asks for every frame, `5` asks for a wake after about 200 ms; input, animation or other work can
draw sooner. A worker completion interrupts the native wait on every desktop backend, even when
the next scheduled frame is far away. The host stops and joins in-flight wakes before destroying
the native pointer; abandoned runs never wake a closed window.

### Ownership and cancellation

- **Construct** anywhere. The first `Run` or `Restart` binds the operation to the frame host
  drawing right now. Start from a click or `OnInitialized()` there, not a constructor, a worker,
  or an unconditional call on every draw. Capture any changing input before handing work to the
  pool. Even the synchronous prefix of the work runs off the frame thread.
- **`Run()`** starts only when idle. You can configure the delegate at construction or pass it
  to `Run(work)`; an accepted delegate is remembered for retry. **`Restart()`** or
  **`Restart(work)`** can replace work still in flight. Either way, starting a new run drops
  any callback from the previous run that has not been applied yet.
- **`Cancel()`** clears the result and error and drops pending apply; the same instance is reusable.
  **`Dispose()`** does the same and prevents later starts. Call them on the owning thread, including
  between frames and at shutdown. Cancellation is cooperative: these calls don't wait, and an
  abandoned worker may still run but cannot affect the operation's state. Cancellation is not a
  failure. Keep one operation per UI owner and dispose it when that owner goes away; disposing a
  `Component` does not automatically dispose its fields.
- **`Task` continuations are not UI events.** They have no frame-thread affinity. Do not touch
  `Ui` or mutate UI-owned state from a worker, with or without `ConfigureAwait`. If the frame
  completes a `TaskCompletionSource` that a worker awaits, use
  `TaskCreationOptions.RunContinuationsAsynchronously` so the worker cannot resume inline in Draw.
  Read `Latest` in Draw or use a mutation's `apply`.

### Watching it from a tool

An operation can name itself, and then a tool can say which one is stuck instead of showing a
spinner nobody can explain:

```csharp
private readonly Mutation<IcsResult> _sync = new(SyncAsync) { Name = "calendar-sync" };
```

`dotnet cui ops` prints one line per operation: id, kind, name, running/idle, the last error, the
last published value and every timestamp (`lastStarted`, `lastRestart`, `lastCancel`,
`lastCompleted`). `dotnet cui faults --operations` prints only the ones that failed, because a
background save that throws is the failure a smoke test would otherwise call a clean run.
`dotnet cui wait-idle [seconds]` draws until no worker is running and no apply callback is queued
for the next frame, which is what a script needs between a click that starts work and an assertion
about what it produced.

- **Idleness belongs to one app.** `HeadlessApp.IsIdle`, `HeadlessApp.Operations`,
  `dotnet cui ops` and `wait-idle` answer for the window or surface that started the work; another
  app in the same process being busy does not make this one wait, and another app's failure is not
  reported as this one's. `OperationRegistry.Snapshot()` is the process-wide list, for diagnostics.
- **A timestamp only means what it says.** `LastRestart` is set when a restart really superseded a
  run, not when an idle operation was started again; `LastCancel` is set when a run was actually
  abandoned, not when an operation that had already finished was disposed. A cancelled or
  superseded run is not an error.
- **An unnamed operation keeps its generated id** (`Mutation-3`), and setting `Name = null` goes back
  to it.

## Testing a hosted app

`TestApp` drives a component directly, without DI or a window. Use a controllable worker (for
example, one that awaits a test-owned `TaskCompletionSource`) and assert what the frame actually
shows. Complete the worker, then use `WaitFor` to wait for a label/query, or `WaitReady` for a frame
that calls `ui.MarkReady()`; `WaitForIdle` (`IsIdle`) is the third question — no worker and no queued
apply left — and it is not the same as ready: a page is ready while a background operation keeps
running. `Frame()` forces a draw. `Settle()` is for animation, **not** for waiting
for worker results. These tests don't prove a sleeping OS window wakes; check that separately in a
real window. `dotnet cui` can drive the real startup and services when needed.

## Related

- [SKILL.md](SKILL.md) — how to write pages.
- [api/Options.md](api/Options.md) — every option struct.
