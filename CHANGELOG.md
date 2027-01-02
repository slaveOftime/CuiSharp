# Changelog

Every user-visible change, newest first. Pre-1.0 the minor number carries new surface and the patch
carries fixes. The section for a tag is what the GitHub release publishes, so the two cannot say
different things.

## [1.6.1] — 2027-01-02

### Added

- **Right-to-left apps and text.** `CuiAppOptions.Direction`, `CuiBrowserOptions.Direction` and a
  `direction:` parameter on `CuiSurface.Create`, `CuiSurface.CreateGpu`, `HeadlessApp.Start` and
  `TestApp.Start` set the base reading direction once, inherited by the whole app. Rows, columns,
  grids, stacks, alignment and padding mirror with clicks and keyboard order; code, numbers and
  components that draw their own axes keep left to right. CUI's `CUI_TEXT_SHAPING` build flag is now
  compiled in, so `Direction.Auto` picks the first strong character, Unicode bidi orders mixed text,
  Arabic-script text shapes and joins, and single-line fields edit RTL by reading order. Load a face
  that covers the script with `ui.UseSystemFontFallbacks()` or `ui.LoadFont(...)`/`SetFont(...)`:
  the bundled faces are Latin-only. Text areas, IME composition and some custom-drawn components
  (charts, gauges, mixer controls, node editor) do not mirror yet.
- **Persian RTL sample.** `samples/rtl.cs` is a single-file right-to-left reference app with a
  mirrored dashboard, forms, localized Persian date names, a searchable orders table, Persian
  shaping and mixed bidi; it references the CuiSharp source project directly and loads a Persian
  face from `CUISHARP_RTL_FONT` or the system fallback.

### Changed

- **Every native build shapes RTL text.** Text shaping adds 46–55 KB to published app shapes and
  45 056 B to the gallery (3 559 424 B, still under the 3.40 MiB ceiling); Latin-only text keeps its
  earlier path and frames stay at 0 B allocated. `docs/SIZE.md` records the updated measurements.

## [1.6.0] — 2026-12-30

Stable release for the CUI 1.6 family, carrying every change from `1.6.0-rc.1` and `1.6.0-rc.2`
below. The native pin remains `604c93f1564e63d082c2858aca7bfcb8209adbca` (CUI 1.6.0 plus one
test-only commit); no native patches.

### Added

- `CuiWindow.Center(MonitorInfo? monitor = null)` and `CuiApp.Center(...)` center the window's
  content in the work area of a monitor, defaulting to the window's current monitor.

### Fixed

- Carries the `1.6.0-rc.2` fixes for mobile browser IME and clipboard paste, per-surface frame
  measurements, and the Data gallery page's per-frame allocation.

### Changed

- Samples pin CuiSharp `1.6.0` and `disk` again installs the machine's system font fallbacks.
- The README and bundled guides are simplified and corrected; broken relative links and stale
  coverage, gallery-page, and performance figures are fixed.

## [1.6.0-rc.2] — 2026-12-29

Second pre-stable candidate for the CUI 1.6 family. The native pin remains
`604c93f1564e63d082c2858aca7bfcb8209adbca`; no public API changes or native patches.

### Fixed

- **Mobile browser text editing.** Soft-keyboard Backspace, Delete and Enter reach CUI even when
  the IME reports them only through `beforeinput`. Composition commits are reconciled from the
  hidden textarea, flushed on focus changes and not duplicated by echo input. The CJK fallback
  is warmed on text-field focus so the first Chinese commit paints without another focus change.
- **Browser clipboard paste.** Paste remains tied to the focused CUI field after DOM focus drift,
  and an empty clipboard no longer reuses stale cached text.
- **Frame measurements stay with their surface.** Overlapping frames retain their own start time,
  allocation count and live state instead of constructing samples from shared static properties.
  Allocation tests separate runtime bookkeeping from the measured draw and assert strict zero.
- **The Data gallery page no longer allocates its sorting array each frame.** A small stack buffer
  preserves the sorted rows; allocation and rendered-row regressions cover the page.

### Changed

- The maintenance plan is limited to release work. Obsolete readiness and browser-investigation
  documents and the standalone probe were removed; shipped APIs, tools and platforms are unchanged.

## [1.6.0-rc.1] — 2026-12-26

Pre-stable candidate for the CUI 1.6 family, pinned to
`604c93f1564e63d082c2858aca7bfcb8209adbca` (native 1.6.0). Verified by a five-platform CI run,
a five-RID release dry run and exact-package template consumers, including native Wayland execution
and macOS ARM64 execution. Linux CJK creation now covers Droid and local Noto when native discovery
finds no face; the earlier failures are resolved. Terminal collection/teardown stress passes after
correcting descriptor ownership, although the original fault's exact cause was never reproduced and
is not claimed as explained. Stable still needs its own review of that, the intermittent
hosted-runner allocation, and the documented accessibility/IME/signing limits. See the
migration guide.

### Changed

- **Generated and hand-written controls are direct `Ui` members.** Remove static calls through
  `*UiExtensions` carriers; ordinary `ui.Button(...)` calls remain the authoring model. Copied
  spans/text are scoped inputs. Raw context/widget `CuiSharp.Interop` and `WidgetRecorder` are private.
  Custom renderers use the eight records in `CuiSharp.Rendering` (`DrawData`, `Vertex`, `DrawCommand`,
  `ScrollBlit`, `RenderColor`, `RenderRect`, `RendererCallbacks`, `PlatformCallbacks`).
- **Reorder is a using scope.** Replace `ReorderBegin`/`ReorderEnd` with `using var list =
  ui.Reorder(id, order)` and `list.Finish()` to observe a move. Native begin-time moves update the
  order before rows draw; copied, stale and out-of-order scopes cannot end another list.
- **Browser configuration is application API, not page transport.** `CuiBrowserHost.Configure`
  remains the entry point. `LocationChanged` replaces `PageSelected` with path/query/fragment;
  gallery-specific smoke options are removed. The gallery declares its fixture in its own index.
- **Password and OTP values are not recorded.** Their nodes carry `SemanticState.Protected` and
  null values in trees, value queries and accessibility projection. Application state is unchanged.
- **Span font loading always copies.** Remove the `copy` argument from `ui.LoadFont(bytes)`;
  native owns the bytes through context destruction. Borrowing temporary arena data was unsafe.
- **Dates and slices have model-friendly APIs.** Replace `ui.DateToday(out date)` with `Date.Today`;
  dates convert to/from `DateOnly`, and Size/RectF/Date support value equality and dictionary keys.
  DonutChart takes spans and rejects undersized labels. Redundant pre-stable record constructors
  are removed; use the generated complete constructors (explicitly set TraceResult.HoveredLink=-1
  when constructing a no-hover result).
- **Native access is owner-thread-bound.** Window state, Ui and surface operations reject worker
  access; RequestClose remains the thread-safe request. Default/destroyed Ui values fail in managed
  code. Surface dimensions/scales/buffers are validated and changed viewports require a new frame.

- **Primary shortcuts resolve on the running platform.** Replace `Mods.Primary` with
  `KeyMods.Primary`: Command on macOS, Ctrl elsewhere. The enum alias was compiled as Ctrl into
  every caller, including portable assemblies running on macOS. Native modifier bits are unchanged.
- **The desktop host retains its native app handle.** Window handles, worker/hot-reload wakes and
  live-window screenshots no longer depend on Win32 handle recovery. Live attach and hot reload
  do not arm an idle heartbeat on non-Windows desktop backends.
- **Close confirmation runs at a frame boundary on every desktop backend.** Caption/keyboard
  requests and CUI's own title-bar close button reach `CuiAppOptions.Closing`; requests coalesce
  before the next boundary. `RequestClose` queues the request and may be called from another thread.
  `Quit` and disposal still bypass the veto. An accepted close destroys directly rather than
  presenting an empty extra frame. `Closed` runs once after native teardown with placement
  captured beforehand. Draw/close callback exceptions propagate after cleanup rather than unwinding
  through a reverse P/Invoke.

### Added

- `CuiAppOptions.AppId` sets Linux X11/Wayland desktop identity (the `.desktop` name without its
  extension), ignored elsewhere.

### Fixed

- **Creation-time Linux CJK fonts use one shared bootstrap.** Native discovery remains first;
  Debian's Droid fallback and local Noto are checked only when it found no face. CuiApp, CuiSurface
  and headless creation now paint the first CJK frame on those installations without duplicate loads.
- **Terminal descriptors outlive deferred native paint.** The descriptor now joins its text and
  line ring in unmanaged storage; a managed-field P/Invoke pin ended before CUI finished reading it.
  Disposal is idempotent. This unsafe lifetime is fixed, but the historical full-suite access
  violation was not reproduced and is not retrospectively declared explained.
- Diagnostics preserve the package's prerelease label.
- Negative `Color.Series` indices wrap within the six series colors instead of selecting unrelated
  theme tokens.
- Context teardown releases retained text-input buffers. A native state disposer cannot recursively
  destroy the same manual-loop app twice. Once a manual loop ends, `Frame` stays false and
  `Screenshot` refuses capture; window state and placement remain readable until disposal.

## [0.6.0-preview.12] — 2026-12-25

This preview pins upstream CUI to `604c93f`, one test-only commit after `v1.6.0` (`29d34e4`), and
carries what was prepared as `0.6.0-preview.11` as well: that preview was never published, so the
fork's table groups, in-memory image decoding, clock-reading traces and creation-time CJK face
appear here for the first time, beside the 1.6.0 sync.
The tag already reports `1.6.0` in CMake and `cui.h`; library code and headers are identical at
the tag and this pin. The pin follows upstream `master`, including its relaxed first-frame timing
test for slow machines. All three new C functions are wrapped as `MANUAL` window members;
nothing was newly `EXCLUDED`. Coverage is 617 non-variadic functions (368 generated,
214 manual, 35 excluded, 0 pending).

### Added

- **Fullscreen windows.** `CuiAppOptions.Fullscreen` opens fullscreen at creation (applied when the
  window is shown, so pair it with a visible window, not `Hidden = true`). `CuiWindow.Fullscreen()`
  and `CuiWindow.Restore()` — mirrored on `CuiApp` — enter and leave fullscreen, and
  `CuiWindow.IsFullscreen` / `CuiApp.IsFullscreen` read the state back from the window manager, so
  F11 is two calls. `WindowState` gains `Fullscreen`, which `cui_app_window_state` now reports;
  placements keep the normal size and pre-fullscreen maximized state. Composed title bars show a
  Restore button while fullscreen and offer neither dragging nor Snap Layouts until restored.
  The Overview page has a Fullscreen button (F11 also toggles it).
- **Two small window helpers.** `CuiWindow.NativeDisplay` (`CuiApp.NativeDisplay`) hands over the
  borrowed X11 `Display *` or Wayland `wl_display *` as `nint` (0 elsewhere; never close it), and
  `CuiWindow.SetSoftwareThreads(int)` (`CuiApp.SetSoftwareThreads`) sets the software renderer's
  thread count on a window (1 to 32; 1 draws on the window thread alone; ignored on GPU renderers).
- **`TabsOpts.Badges` and `TabsOpts.Size`.** A `string[]?` of count pills after each tab label
  (`null` or empty entries omit a badge; shorter than `items` throws `ArgumentException`), and the
  `ControlSize` of the strip (`Sm`, default `Md`, `Lg`). The gallery's pill tabs show count badges
  from a reused array, keeping the Navigation page at 0 B/frame.
- **`Localization.DayFirst`.** Set it to write dates day before month ("15 Nov", "15 Nov 2025")
  instead of month first in the date and calendar components, schedules, uptime bars and clock
  rulers. It needs no translated names, and changing it after `ui.SetLocalization` reaches the next
  frame without publishing again.
- **Labelled and styled dependency-graph edges.** `GraphEdge` gains `Weight`, `Label` (text in a pill
  at the midpoint), `Style` (the new `GraphEdgeStyle`: `Solid`, `Dashed`, `Dotted`) and `Tone`.
  Updating existing labels and styles draws on the next frame without re-laying out the graph;
  the first label can widen the space between layers. The gallery's graph shows
  both an edge label and a dashed tinted edge.
- **Hover readout on trace views and flame graphs.** `TraceResult` gains `HoveredTrack`,
  `HasHoverTime` and `HoverTime`; `FlameResult` gains `HasHoverTime` and `HoverTime` — the lane and
  span time under the pointer, also over the ruler or empty space. `TraceOpts.GutterWidth` sets the
  lane-name column width.

- **`ui.TableGroupRow(ref open, TableGroupRowOpts)` folds a group of table rows.** The group header
  draws its chevron before the cells that follow it (the group's name and totals); Tab to it, then
  Left/Right, Enter or Space — or click it — toggles `open`, and the group's rows are drawn only
  while it is open. It takes focus whether or not the table's rows are selectable, takes no row
  number (`TableRevealRow` counts data rows only, and the stripes start again after it), and
  `TableGroupRowOpts.Disabled` dims the chevron and takes it out of the keyboard order. The gallery's
  Data page shows two groups.
- **`ui.LoadImage` also decodes from memory.** `LoadImage(ReadOnlySpan<byte>, out texture, out width,
  out height)` reads the same PNG/JPEG formats as the path overload, for bytes that arrived in
  memory — a download, an embedded resource — without writing them to a file first. CUI keeps
  nothing of the span after it returns; the texture is released with `DestroyImage` as before.
- **The trace viewer and flame graph can read the clock.** `TraceOpts.ClockEpoch` and
  `FlameOpts.ClockEpoch` name the Unix time span time 0 happened at, and the ruler then reads local
  clock time on whole clock steps ("14:00", "14:05:30", "Sat, Nov 15") instead of durations from
  the first span; `Utc` reads UTC instead of local time. The gallery's trace demo sets both.
- **An app can load the system's CJK font at creation.** `CuiAppOptions.LoadSystemCjk` (and the
  matching `loadSystemCjk` parameter on `CuiSurface.Create`, `HeadlessApp.Start` and `TestApp.Start`)
  makes CUI load the CJK face the system has — Microsoft YaHei, PingFang or Noto Sans CJK, in that
  probe order — as a fallback of the text roles, so Chinese, Japanese and Korean text draws from the
  first frame, in a window and in a headless run alike. It is off by default: the face takes 17 to
  20 MB and up to about 10 ms of startup. `ui.UseSystemFontFallbacks()` remains the per-script
  search for everything else.

### Changed

- **CI and releases share one native-artifact build.** Each RID is built once with a checked pin,
  architecture, ABI and file hashes, then consumed by the tests, packaged-consumer gate and AOT
  publish. The unavailable hosted macOS ARM64 pool is replaced by Intel runners: native x64 tests
  execute there and the shipped ARM64 binaries are cross-built and architecture-checked, not
  presented as ARM64 execution. Release metadata and both browser targets are verified before
  NuGet publication, the exact packages pass the template gate, and Pages deploys the already-tested
  tree after the GitHub release. Manual release runs default to a publication-free `dry_run`.
- **Flame graph, trace viewer and timeline editor wheel behaviour.** The wheel over the rows now
  scrolls vertically when the rows do not all fit, where it used to zoom; zoom lives on the time
  ruler or Ctrl/Cmd + wheel (Shift and sideways wheel still pan time).
- **Faster software scrolling and quicker first frames.** A vertical scroll area on a plain
  background that moved by whole pixels reuses its already-drawn rows and paints only what moved or
  entered view. Software-rendered and `NoVsync` windows build their first frame without waiting a
  refresh period (~17 ms at 60 Hz). `cui_sw_render` and `cui_gl_render` clear to the premultiplied
  alpha of the background colour; a window without a backdrop stays opaque.
- **`cui_input_text` drops ASCII control characters.** A custom input hook no longer receives Enter,
  Tab, Backspace, Escape or Delete as text after their key events — handle those through the key
  events.
- **Upstream fixes worth having.** Moved or resized dialogs and carousel slides after the first now
  hit-test and pop over where they are drawn; node-editor links, grids and minimaps follow a scrolled
  editor; the tab pill follows a moved bar; multi-select Space types in its search field instead of
  toggling the item (and Enter/Space ignore a closing or disabled list); model picker Enter respects
  the same; charts with very large, near-equal values draw a flat line instead of none or hanging.
- **Record constructors widen.** `TraceResult`, `FlameResult` and `GraphEdge` positional constructors
  gain the new fields at the end with default values — source-compatible, though the positional
  signature in metadata changes.

- **The CUI pin follows upstream's overlay focus return, software-renderer work, regex fixes and
  crash fixes.** Closing a dialog or sheet returns keyboard focus to the control that had it when
  it opened; the software renderer keeps its worker threads between frames and, on Windows,
  presents only the damaged rectangle from a persistent DIB section; the regex engine handles
  repeated classes byte-wise, caps pattern depth and repeat counts, and its step budget grows with
  the text; the pattern meter and donut chart no longer read past a list that got shorter under
  them; overflowing click-on-press, disabled and id scopes no longer unbalance their stacks; and
  on X11 the keypad follows Num Lock. Upstream also gained an SDL3 window backend and worker-thread
  and close-confirmation APIs; CuiSharp's native build does not build SDL3 (the shipped backends
  are unchanged), and the wake and close APIs are tracked in [docs/PLAN.md](docs/PLAN.md) as
  candidates to retire the managed fallbacks they replace. [PERFORMANCE.md](docs/PERFORMANCE.md)
  and [SIZE.md](docs/SIZE.md) carry the new measurements.
- **`CuiSurface.Create` (and `HeadlessApp.Start`/`TestApp.Start`) takes an optional `loadSystemCjk`
  parameter**, after `accent`, defaulting to off — the windowless counterpart of
  `CuiAppOptions.LoadSystemCjk` above, which a headless run now honours instead of dropping.

- **The browser target moves to NetWasm 0.18.0, and it costs a module and about a millisecond.**
  `CuiNetWasmSdkVersion` names 0.18.0 (from 0.17.0, the newest at the time of the last preview), and
  `NetWasmTypeNames` takes the SDK's new three-way value — `ExceptionTypeNamesOnly`, which is what
  its obsolete `false` already read as — instead of the removed boolean. Measured on the same CUI
  with only the SDK changed, the wasm module goes from 2 326 238 B to 2 830 439 B (+504 KB, and
  `None` type names save none of it: the runtime itself grew), and a settled headless frame on the
  same page from 0.44 ms to 1.00 ms — still a sixteenth of the 16.7 ms frame budget. Both tables in
  [PERFORMANCE.md](docs/PERFORMANCE.md) and [SIZE.md](docs/SIZE.md) carry the re-measured numbers.

## [0.6.0-preview.10] — 2026-12-16

### Added

- **The browser build is measured, in the same two pages as the desktop one.** `tools/site-size.cs`
  splits a published NetWasm site by what the bytes are for — the module, its runtime, the fonts,
  metadata — on disk and gzipped; the tree the release ships is 27 files, 5 285 894 B raw and
  3 141 759 B gzipped, of which the wasm module is 43 % and the two fonts 49 %. `tools/browser-perf.py`
  reads the page's own `BROWSER-FRAME-PERF` line through headless Chrome and discards a warm-up
  report: settled frames cost 0.44–0.60 ms across four gallery pages and both renderers, against
  the display's 16.7 ms cadence. [PERFORMANCE.md](docs/PERFORMANCE.md) says what those numbers are
  and are not (headless WebGL is SwiftShader, not a GPU) and [SIZE.md](docs/SIZE.md) records the
  tree, including that the fonts are already the GB2312 subset rather than waste.

### Changed

- **The App template is refactored and its local shim project is gone.** The template's own sources
  are compiled by its test project when `UseLocalCuiSharp` is set, instead of a duplicate project
  carried in the solution; the generated app shares one title/theme/accent constant, passes method
  groups to the browser host, and uses switch expressions and a collection-expression list.
- **The Mini template keeps its host entry point in the app class**, shares one `Title` constant
  between the desktop and browser hosts, and generates standard `#if` directives instead of the
  template engine's old `# if` workaround.
- **The README names the published package version in its SDK line**, and a test keeps it current:
  a `Sdk="CuiSharp/<stale>"` is a restore that 404s, and nothing in this repository would notice
  because every project here references the source. Its size claims are re-measured with it — the
  gallery at 3 493 888 B and a scaffolded single-file app at 1 434 112 B.

### Fixed

- **Touch taps and scrolling work in the browser.** Touch pointers have no hover, so the
  `pointerleave` that follows `pointerup` cleared CUI's hover before the release frame and a tap
  never clicked; the pointer now survives that frame. Vertical touch drags scroll, horizontal ones
  stay with the control, and mobile overscroll is suppressed.
- **A browser build no longer reaches Windows-only interop.** The Win32 wake `PostMessage` calls are
  behind `OperatingSystem.IsWindows()`, which NetWasm folds away, so browser publishes stop emitting
  NW1017 for `user32.dll`.
- **`dotnet new cui-mini` produces an app that builds.** The template's `CuiSharpVersion` default is
  the package version rather than a floating `*` that NuGet's SDK resolver cannot resolve, and the
  Sdk mirrors the file-based host's disabled default globs, so a Mini app in a folder with
  unrelated nested C# files no longer compiles them.

## [0.6.0-preview.9] — 2026-12-15

The browser host moves into the library, and the library becomes the MSBuild SDK that targets it.

### Added

- **`CuiSharp` is its own MSBuild SDK, and one project publishes desktop, NetWasm or WebAssembly.**
  `<Project Sdk="CuiSharp/0.6.0-preview.9">` with `-p:CuiTarget=netwasm` (or `wasm`, or nothing for
  the desktop) replaces the per-target project files and copies of the browser plumbing a template
  used to carry. Templates and file-based apps take the same switch: `dotnet run demo1.cs
  -p:CuiTarget=netwasm` serves the app on localhost, and the full template gained `PageGraph.cs`,
  a `Program.Browser.cs` and a local build project so the same sources publish all three ways.
- **`CuiSharp.Browser` is part of the library.** `CuiBrowserOptions` and `CuiBrowserHost` — one
  implementation for .NET WebAssembly, one for NativeAOT on NetWasm, shared page code in
  `cui-page.mjs` — ship in the package with their JS assets and `browser_platform.c`, and the
  semantic surface covers them. What was a sample (`samples/CuiSharp.Gallery.Browser`) is now the
  gallery's own `Program.Browser.cs`. A desktop app pays none of it: all six shape measurements and
  the gallery's are byte-identical to the previous preview, so the trimmer compiles the browser host
  out of an app that never asks for a browser target.

### Changed

- **The Pages site is served by the NetWasm build**: one wasm module holding the gallery, the
  runtime and the linked CUI archive, published straight to the deploy tree. The Blazor build of the
  same gallery still publishes and runs the same smoke gate, but on pull requests only — it is no
  longer the deployed site.
- **The template gate smoke-tests browser publishes** alongside the desktop round trip.
- **Five samples grew, and a new one is in F#.** `download.cs`, `file.cs`, `kanban.cs` and
  `music.cs` take the newer surfaces; `samples/Weather/Weather.fs` is an F# sample of the same
  bindings.

### Fixed

- **The gallery allocation flakes had a named cause, and it was neither the runner nor the page.**
  Over 20 000 frames of the Collaboration page, one frame in about five thousand allocated exactly
  32 bytes with every mark inside the page reading zero: the bytes land inside a `[LibraryImport]`
  stub (`cui_pop_disabled`, `cui_pop_id`) after the page has finished drawing, where no app code
  runs — 200 000 isolated calls allocate the 32 bytes once and never again, and a
  `GC.Collect` does not re-arm them; a macOS runner once charged 2 040 bytes the same way. The
  assertion now measures what a frame can honestly own: settle to two quiet frames, then take nine
  ten-frame batches and require their median to be zero — a page that allocates even 8 bytes a
  frame fails every batch, verified by injecting one. `docs/PLAN.md` records where the bytes live.

## [0.6.0-preview.8] — 2026-12-06

This preview pins CUI to `094e16c`, the current `master` of
[the fork](https://github.com/yappologistic/CUI), 19 commits past the `0.6.0-preview.7` pin. The
submodule is unmodified. Four new native click-on-press functions are `EXCLUDED`: they choose
whether an activation fires on press or on release, and CuiSharp keeps CUI's release default. No
wrapper was removed.

### Added

- **`Plain` on the table, JSON viewer, week calendar, Gantt, node editor, graph and coverage
  options.** It drops the surface, border and rounded corners so the component sits on whatever the
  app drew behind it; zero keeps the native surface.
- **`Colors` on `FlameOpts` and `TraceOpts`** gives each span a theme token or RGBA color, with the
  count derived from the array length. `null` or an empty array keeps CUI's six series colors.

### Fixed

- **The Windows folder picker no longer deadlocks the window that opened it.** `IFileDialog::Show`
  ran on a joined STA worker with the frame window as owner, and the modal shell dialog sent
  messages to that owner while its pump was blocked in `Join` — the call hung until something
  else pumped. The dialog now opens ownerless, the app window is disabled and restored on the
  window thread so it still behaves as modal, and a watchdog applies the app's own icon to the
  parentless dialog with `WM_SETICON`, so the picker still looks like it belongs to the app. The
  pickers are safe from STA and MTA callers alike.
- **A missing Linux picker helper is its own answer, not a cancellation.** Zenity or kdialog absent
  from the machine reports the missing helper, so an app can say what to install instead of
  treating it as the user backing out.

### Changed

- **The CUI pin follows upstream's click-on-press activation, nested popovers, tooltip truncation and
  chart palette work.** The generated reference picks up the accompanying header documentation for
  popovers and tooltips.
- **The CUI sync diff reads CUI's exported API instead of scanning headers.** `tools/api-diff.cs`
  compares two `cui-api.json` exports — added, removed and changed calls, struct fields, docs,
  enums, colors and icons — and `-From`/`-To` take a JSON path or a CUI revision, staged with
  `git archive` and exported with CUI's own `export_api.py`. The header-scanning script and its
  fixture covered functions, structs and sections only, so fields, docs and enums diffed silently
  or not at all; the runbook keeps `regen -Plan` for ABI layout and pointer ownership, which the
  JSON does not carry.

## [0.6.0-preview.7] — 2026-12-05

### Added

- **Linux apps can run on a native Wayland window, without XWayland.** CUI picks its window backend
  when it is compiled, so the package now carries both Linux builds: the X11 pair it always shipped,
  and `libcui-wayland.so` / `libcui-wayland.a` built from the same CUI revision in the same
  glibc-2.31 baseline image. An app names the one it wants with `CuiSharpBackend` in its project
  file — `auto` (the default, X11), `x11`, or `wayland` — and the chosen pair reaches the output and
  the AOT link under the plain `libcui` names, so the switch is a build property and nothing in the
  app's code changes. The Wayland path brings the compositor's own scale (fractional included) and
  its own decorations where it offers them; a window on it cannot read or set its position, which
  `CuiAppOptions.Placement` already treats as "the system picks". `CuiDiagnostics` now reports
  `Backend = wayland` when that library is running, and `CUI_BACKENDS=x11 ./native/build-native.sh`
  builds only the X11 pair on a machine without the Wayland headers. The Wayland pair packs to
  `native/<rid>/wayland/` rather than under `runtimes/`, so an app that never asked does not carry a
  second 2 MB library; the glibc 2.31 promise holds — the container builds the pair in the same
  baseline image, with `wayland-protocols` pinned to 1.31 because fractional-scale-v1 arrived there.
  The property names a Linux backend, so a cross-platform project sets it once and still builds and
  publishes on Windows and macOS, where it means nothing; an unknown value is an error rather than a
  silent X11 build (`D18` in `ARCHITECTURE.md` records why runtime selection was rejected).

### Fixed

- **A `ProjectReference` hands down exactly one Linux library, the one `CuiSharpBackend` names.**
  One owner writes the pair (the library project, which reads the same switch), so the repository's
  targets and the library can no longer copy two different files to one path, and the windows-arm64
  host that briefly lost `cui.dll` when the copy was folded into the wrong project is covered by ten
  packaging tests — archive and linker arguments per RID, name normalisation and rejection, package
  layout and provenance, and an end-to-end publish of a package built inside the test.

## [0.6.0-preview.6] — 2026-12-02

This preview pins CUI to `0b8113f` (`v1.5.0-86`), the `master` branch of
[the fork](https://github.com/yappologistic/CUI). `.gitmodules` names that branch and uses HTTPS so
CI can clone the public fork without a key. The pin carries the rebased backdrop work and upstream's
optional text-shaping and right-to-left editing; the binding follows five further upstream commits
that landed after this section was first written, and one of them renames a declaration — see the
breaking change below.

### Added

- **`CuiSharp.Hosting.WindowPlacementStore` remembers a window: its size, its place, the monitor and
  whether it was maximized.** Every sample had its own version of this, and it was three times
  slightly different code: read a file at startup, clamp a saved place to a work area, write it
  again. The store is the four jobs that were the same — read, rebase onto the monitor it was saved
  on, write atomically, save once the window has settled — in one place, with `Placement` for
  `CuiAppOptions.Placement`, `Observe(ui)` for a session that never closes and `Closed` for the one
  that does. `Monitors.All()` and `ForWindow`/`ForPoint` supply the display identity, Windows today,
  with the Windows-only parts documented rather than emulated (issues 47 and 51).
- **`CuiAppOptions.Closing` sees a close request while the window still exists, and `Closed` hands
  over its last placement.** `CuiApp.Run` destroys the window and frees the `cui_app*` before it
  returns, so `TryGetPlacement` in the caller's `finally` always failed and apps sampled the window
  every frame instead (issue 48). Both hooks ride the window-procedure hook `LiveResize` already
  installs: `Closing` can refuse the close — the caption's button, Alt+F4, the taskbar,
  `CuiWindow.RequestClose` — and `Closed` runs exactly once, with the placement, before CUI frees
  the app. Where there is no window procedure to hook the last frame's placement is the one it gets,
  and a headless run announces the close with null.
- **`Monitors` reports the displays a window can be placed on:** `Id` (the OS device name, the
  value to save), `Name` (what to show a person), bounds, work area, primary flag and DPI scale,
  plus `ForWindow(window)`, `ForPoint(x, y)` and `Find(id)`. This is what tells a saved placement which screen it belonged to, so a rearranged
  desktop reopens the window on the same monitor instead of on whichever one happens to be first.
  Windows today; `IsSupported` is false elsewhere and `Hosting.WindowPlacementStore` passes the
  placement through unchanged there (issue 51).
- **`FileDialogKind.OpenOrCreate` picks a path that may not exist yet and never asks to replace one that does**, which is the picker for a file the app goes on to read: `Open` offers existing files only, and `Save` prompts "replace?" for a board it would then read instead of overwriting. On Windows the provider asks comdlg32 for the Save dialog with `OFN_OVERWRITEPROMPT` and `OFN_FILEMUSTEXIST` left off, because CUI's Save sets the first; macOS's `choose file name` already behaves that way, and on Linux, where CUI passes zenity `--confirm-overwrite`, it falls back to `Save` and the prompt remains — native behaviour belongs upstream. `samples/kanban.cs` folds its two Settings → Data buttons into one **Choose or create JSON…**.
- **`samples/theme-generator.cs` replaces `backdrop.cs` as the window-material sample.** Every token
  CUI draws with — radii, control heights, the type scale, motion, the 34 palette colours, the four
  tones and the six shadow layers — is edited live beside a preview of the controls that carry them,
  with the window's own backdrop, opacity and caption. Ten presets start a design system, `ui.Scrub`
  inputs accept a drag, a Shift-drag or a typed number, the printed theme survives `dotnet watch`,
  and the state copies out as `CuiAppOptions` and a `Design.Apply(ui)` class. `music.cs`, `stock.cs`
  and `file.cs` use the same `AppTheme` pattern, and the sample publishes as one self-contained
  executable.
- **`CuiAppOptions.RuntimeBackdropSwitching` keeps a window on the composition path when it opens
  opaque but may switch to a material later.** Without it, an opaque window no longer pays
  DirectComposition's memory cost, because the plain entry point creates it outside that path.
- **Custom-drawn controls report themselves to the semantic tree and the input tools.**
  `ui.HitRegion` records a role, automation id, tooltip and the rectangle the app supplied, and
  answers the gesture: `Clicked` when a press is released on the region, `Dragging` while the button
  that went down there is held. `ui.Semantic` records the same node, under a kind of the app's own,
  without making it an input target. `SemanticRole` and `SemanticState` name what a node is and what
  is true of it, `SemanticNode.Describe` prints the role/id/value/state form, and
  `dotnet cui tree --details`, `layout`, `find`, `click`, `value` and role/id/path queries read it.
  Disclosures, menus and popovers report `Expanded`; a hit region is clicked through the same
  protocol as a built-in control, and its tooltip reaches `SemanticNode.ToAccessibility()` as the
  description.
- **Background operations are visible from the tool that drives the app.** `Mutation`,
  `Mutation<T>` and `Progressive<T>` accept a `Name`, `OperationRegistry` snapshots what is
  registered, and `dotnet cui ops`, `wait-idle` and `faults --operations` report the lifecycle
  (start, restart, cancel, completion, error and latest result) without a debugger — scoped to the
  window or surface that started the work, so two apps in one process do not answer for each other.

### Changed

- **Breaking inside the preview series: the opacity surface follows upstream's rename.**
  `cui_app_set_opacity` became `cui_app_set_backdrop_opacity`, and the managed side moves with it:
  `CuiWindow.SetOpacity` is `SetBackdropOpacity`, the `Opacity` property is `BackdropOpacity`, and
  `CuiApp` forwards the new names. 0.5.0 documented `SetOpacity` and 0.5-preview.5 documented
  `CuiWindow.Opacity`; code written against those previews renames with them. `CuiAppOptions`
  gains `RuntimeBackdropSwitching`, the opt-in preview.5's section describes.
- **`CuiAppOptions.Placement` restores the size as well as the place, and the docs say so.** CUI reads
  a saved placement's `width`/`height` in place of `CuiAppOptions.Width`/`Height` (still clamped to
  the minimum size), so the round trip `TryGetPlacement` → `Placement` is the whole record and an app
  no longer has to set the two sizes from the saved one. `samples/kanban.cs`, `stock.cs` and `music.cs` drop
  their separate size, monitor and settle plumbing, and `skills/cui-dotnet/hosting.md` now gives the
  units of each field — desktop pixels for `X`/`Y` on Windows and X11, points for `Width`/`Height` —
  because a placement is the one record where a single scale is wrong (issues 49 and 50). The store's
  clamp is the place the two meet, so it scales the strip it keeps visible by the display's DPI, and
  a window the user left hanging over an edge stays where it was as long as that strip is on the
  work area.
- **`CuiWindow` exists under `CuiApp.Run` on every backend, not only Windows.** Off Windows the
  handle is 0 — there is no window procedure to borrow it from — but CUI's own accessors answer for
  the running app when handed nothing, so the placement, the title, the state and the monitors round
  trip there too, and `WindowCreated` is called at the first frame as it is on Windows.
- **The size-profile ceilings move, because the window lifecycle and the semantic layer are code
  every app carries.** The lifecycle moved every ceiling 5 000 B with the distance between rows
  unchanged; the semantic layer then added 512 B to `MIN`, 1 024 B to `CHART`, 30 720 B to the
  gallery — and on the machine that produced this release, 24 064 B to `TABLE` alone, whose
  ceiling moves to 1 245 000 B (the writing machine measured it 1 218 048 B; the gate holds on
  either). `docs/SIZE.md` records the measurements and ceilings.
- **The performance and size pages lead with tables**: one history row per measured pin, the gallery
  size and its delta beside the frame mean, and the size snapshot in one place. The frame and
  gallery rows `budget-check.ps1` reads keep their exact syntax.
- **The maintainer scripts are file-based C# apps** (`format.cs`, `page-costs.cs`,
  `release-notes.cs`, `snapshots.cs`, `startup-report.cs`), and `startup-report.cs` measures how
  long the smallest AOT app takes to show its first frame. The format gate now runs beside the build
  across the solution and every sample and tool, with `var` and braceless bodies rejected at the
  severity `dotnet format` enforces.
- **`ui.Checklist` takes `Span<CheckStep>` and `ui.TraceView` takes `Span<TraceTrack>`**, because both
  widgets edit those arrays: a click on a step's circle flips its `Done`, and a click on a lane's
  name folds it. A call site passing an array or a collection expression compiles unchanged; one
  passing a `ReadOnlySpan` does not.

### Fixed

- **A disclosure's open state belongs to its own header, and a closed one is a control.** `Accordion`
  and `ExpandableCard` record the state on the node they opened, never on the nearest container before
  them, so a closed child no longer clears an open parent. They are also laid out under a
  title-derived id native never publishes as `last_id`, which the recorder now derives from the pinned
  sources: a closed header has a real rectangle, appears at `role=disclosure` without the `expanded`
  bit, and opens when `dotnet cui click` or a test clicks it — before, the node borrowed the rectangle
  of whatever drew before it. A begin that returns while the frame context is disabled is the closing
  animation, so the header is reported as neither `expanded` nor disabled.
- **A custom hit region is a fact and a gesture, and costs the frame nothing.** `layout` prints the
  rectangle the app supplied instead of `[rect:none]`, the label, id and tooltip are decoded after the
  frame's own allocation measurement, and `role` is a `SemanticRole` rather than a string that queries
  and the accessibility projection could not read. A region inside a `ui.Disabled` scope takes no
  clicks, a drag belongs to the region the press began in instead of pressing every region it crosses,
  and `Clicked` is a completed click — a press released on the region — rather than any press.
- **Readiness and idleness are separate questions again.** `WaitReady` waits only for a frame that
  called `ui.MarkReady`, `WaitFor` waits only for the control it was asked about, and `IsIdle` is
  the work owned by that window — another app in the process being busy does not stall this one.
  Live `wait-idle` reads the same dispatcher, including an apply callback queued for the next frame,
  and gives up on its own deadline instead of waiting on a stalled draw forever.
- **`ops` and `faults --operations` answer about the app that was asked, not the process.**
  `dotnet cui`, `HeadlessApp.Operations` and the live window's `ops` report the operations their own
  window or surface started, so a parallel test's failed mutation is not this app's failure;
  `OperationRegistry.Snapshot()` remains the process-wide list for diagnostics.
- **The input commands accept what their help text promises.** A pointer command's target is either a
  point — two finite numbers and at most one button name — or a control, so a label that begins with
  two numbers stays a label and `NaN` is never a place on a screen; live and headless `press`, `hold`,
  `release`, `drag`, `double-click` and `right-click` share that one grammar, an unknown button name
  and a non-positive drag step count are rejected instead of silently becoming left/8, and every held
  button is released when a command is dropped or the window closes. Keyboard commands focus the
  window themselves, so `click` then `type` needs no separate `focus`, and a shortcut lets go of its
  modifier: `select-all` then `type` replaces the selection instead of typing into it with Ctrl still
  held. `double-click` answers with the frame after the clicks, like `click`.
- **An operation snapshot is safe to print and says only what happened.** Names, latest values and
  error text are escaped, every timestamp including `lastStarted` is named, ids sort numerically,
  `LastRestart` moves only for a restart that superseded a run (not for starting an idle one again),
  `LastCancel` only for a run that really was abandoned (not for disposing a finished one), user
  `ToString` runs outside the operation's lock, `Name = null` goes back to the generated id, and the
  diagnostics registry holds operations weakly so a forgotten one is not kept alive by the tooling.
- **A widget that edits the array it is given now brings the edit back.** The wrapper copied an
  edited record array back only when the call returned a value that named the change, which a week
  calendar's drag does not: `cui_week_calendar_ex` returns the event it *activated*, and a drag
  returns -1, so the move lived in the frame's copy and the caller's event snapped back (issue 44).
  The same gate dropped Gantt drags and arrow-key nudges in both charts. Checklist circles and
  trace lane folds were never copied back at all. The wrappers now compare the live records with a
  snapshot and convert only edited or newly live entries, leaving unrelated caller data untouched.
  Idle frames still allocate nothing.
- **A software window that changes backdrop keeps the app's opacity.** The opaque path restores the
  configured opacity, so a later switch to a translucent role keeps the app's alpha; tests cover the
  new default, the opt-in, and opacity through both `Create` and `Run`.
- **The gallery's navigation nudge scales with the page number**, so all 33 pages are reachable
  without overshooting the last one.

## [0.6.0-preview.5] — 2026-12-01

This preview pins CUI to `cac9b7d`, four commits past the `0.6.0-preview.4` pin on the fork's
`feature/window-backdrop` branch. The submodule is unmodified.

### Added

- **`ui.Window` reaches the window from any frame callback**, without wiring
  `CuiAppOptions.WindowCreated` into a field first; it is `null` on a headless `CuiSurface`.
- **`CuiWindow.SetCustomTitleBar(bool)` switches the caption while the window lives**, where the
  platform can: the frame keeps its outer size and state, the window thread applies the change, and
  the managed frame state follows so a drag region drawn that frame still drags. The getter
  `CuiWindow.CustomTitleBar` reports which caption the window uses, `CuiWindow.Opacity` reads and
  sets the translucent opacity, and `CuiApp` forwards all three. See the new `backdrop.cs` sample,
  the twin of CUI's `examples/backdrop.c`; `disk.cs`, `file.cs`, `music.cs` and `stock.cs` pick up
  the same surfaces.

- **A file-based sample that references the project can publish one self-contained executable.**
  `#:property CuiSharpStaticLink=true` supplies `DirectPInvoke`, `native/cui.lib` and the Win32
  system libraries, so `backdrop.cs` publishes as one 2.5 MB executable that runs with no
  repository and no .NET on the machine — the contract `stock.cs` already had through the package.

### Fixed

- **BlurAlways works on .NET's default multithreaded COM apartment, and starts blurred.** The
  Windows host backdrop brush now initializes WinRT in the thread's existing MTA when the runtime
  has already chosen one, and attaches after the first visible frame with
  `DWMWA_USE_HOSTBACKDROPBRUSH` enabled.
- **The library's native copy to a referencing project actually happens.** The old
  `PublishAot` condition was evaluated in the library's own context, where the property is always
  empty, so it never fired; the copy is now unconditional, and a consumer that links CUI statically
  drops the now-unused shared library from its publish folder — the gallery's is one file again.
- **A backdrop switch never tears down a frame the app is still building.** A native frame change
  (backdrop or caption) replays the last complete picture instead of ending the open UI frame, a
  screenshot refuses a viewport that a frame change invalidated, and a failing presentation retries
  once instead of spinning.

### Changed

- **The api reference pages are rendered from the built assembly, not the headers.**
  `tools/export-api.cs` writes the per-section widget pages and a new `api/Ui.md` from
  `CuiSharp.dll` and its XML documentation — the same source `dotnet cui api` answers from — so the
  browsable reference and the tool cannot disagree, and the hand-written half of `Ui` (input, canvas,
  drawing, state) joins the pages. `ApiPagesTests` pin the three artifacts together.
- **The README is remodelled on CUI's own**: centered hero, a three-path quick start, and compact
  tables that link to `ARCHITECTURE.md` and `coverage.txt` instead of carrying lists that drift.
- **Every app-shape size ceiling moves about 10 KB, and the gallery's from 3.30 to 3.40 MiB.** The
  `cac9b7d` pin carries the backdrop, caption and DirectComposition work in CUI's core, and every
  shape grew by roughly the same bytes (`MIN` 1 195 520 → 1 205 248 B, `CHART` 1 251 840 →
  1 262 592 B); the gallery publishes at 3 461 120 B, again as one file. These are preview-branch
  costs — stable 0.6.0 verifies against official v1.6.0 and either buys the bytes back or records
  them again.
- **A software-rendered window keeps its native frame, shadow and caption across every backdrop
  role, including when switched at runtime from `Backdrop.None`.** On Windows 11 22H2+ the software
  frame is presented through DirectComposition, so Translucent and BlurAlways no longer turn the
  window into a layered one without a system title bar or border, and always-on blur is backed by a
  host backdrop brush.

## [0.6.0-preview.4] — 2026-12-01

This preview pins CUI to `1bc284b`, two commits past the `0.6.0-preview.3` pin on the fork's
`feature/window-backdrop` branch. The submodule is unmodified.

### Fixed

- **A software-rendered window over a backdrop no longer flashes as the pointer moves.** Each frame
  cleared the window and then blended the new one in, so Windows could show the cleared surface in
  between. The frame is now copied in one operation.
- **A custom title bar over a system backdrop no longer shows a white strip along the top when the
  window gains focus.** Windows repainted the frame during activation, and the app's next frame only
  arrived afterwards, so the strip stayed until the app happened to draw again. The last complete
  frame is restored during activation, and a focus change presents again even when the app's pixels
  did not change.

## [0.6.0-preview.3] — 2026-11-30

This preview pins CUI to `9c1e9ab`, one commit past the `0.6.0-preview.2` pin on the fork's
`feature/window-backdrop` branch. The submodule is unmodified.

### Fixed

- **A backdrop switch starts from the frame the app last drew.** Changing `Backdrop` moves the
  window's content rectangle, and DWM recomposed that change from the client pixels it already
  had, which flashed or showed stale frame bands for a frame. The last frame is presented before
  the change, so the recomposition starts from it.

### Changed

- **`dotnet new cui-mini` shows the window chrome this preview ships.** The generated app asks for
  `CustomTitleBar` and `Backdrop.Blur`: the heading sits in a drag region with a close button at its
  right edge, and the background is transparent while the window has focus — it paints the theme
  background when it does not, because Windows replaces the material with a neutral colour there.
- **The file preview sample reads more than text.** `samples/file.cs` adds a paged hex view, a
  strings view, git blame and history, a side-by-side compare, and an inspect page for folders,
  binaries and links, all reached from the file it opened; it also pins the `0.6.0-preview.*` line
  so a file-based app can follow the preview.
- **The other samples use the framework's window calls.** `hotkey.cs` centers and shows its launcher
  through `CuiWindow`, with `CustomTitleBar` and a fixed size so the resize edges stay off the
  search field; `stock.cs` shows a spinner only while a feed is syncing, so one that gave up does
  not look busy forever; `music.cs` draws in blue on every page.
- **Package metadata names the repository's own account.** The NuGet author, project URL, license
  holder and template author read `slaveoftime` rather than the fork's account.

## [0.6.0-preview.2] — 2026-11-30

This preview pins CUI to `c245807` from the fork's `feature/window-backdrop` branch. The submodule is
unmodified. Before releasing stable `0.6.0`, we will switch the submodule back to the original CUI
repository and verify against its official `v1.6.0` release.

### Fixed

- **A custom title bar over a backdrop draws once.** With `CustomTitleBar` and a `Window`, `Sidebar`,
  `Popover` or `Blur` backdrop, Windows painted the system caption a second time over the app's own
  bar. The frame keeps the sizing metrics it had and drops that caption.
- **A `Translucent` or `BlurAlways` window fills its bounds.** The layered window no longer clears wide
  frame bands: its content reaches the edges, with rounded corners and a one-pixel outline while the
  window is not maximized, and every edge still resizes. Changing backdrop or maximizing keeps the
  content rectangle.
- **A window without a system caption maximizes to the work area**, instead of covering the taskbar.
- **A backdrop change Windows refuses leaves the role it had.** `SetBackdrop` returns `false` and
  `Backdrop` still reports the previous one, rather than a frame caught half-way between the two:
  styles, the restore rectangle and the corner region are put back when native placement fails.
- **A failed `BlurAlways` falls back to `Translucent`.** When the always-on blur cannot be installed
  and Windows cannot restore the opaque frame either, the window keeps its layered presentation and
  reports `Backdrop.Translucent`, which still draws, instead of a mode that cannot.

### Changed

- **The gallery opens with a `Window` backdrop.** It paints its own background while the window is
  inactive, because Windows replaces the material with a neutral colour of its own there.
- **The CHART size ceiling moves from 1 250 000 to 1 255 000 B.** The `c245807` pin added 4 096 B to
  every app shape — `MIN` and `CHART` grew by the same bytes, so the cost is CUI's core, not the
  chart surface — and 1 840 B of it carried `CHART` over the old ceiling. The gallery publishes at
  3 450 880 B under its unchanged 3.30 MiB ceiling.

## [0.6.0-preview.1] — 2026-11-30

This preview pins CUI to `8c8ff45` from the fork's `feature/window-backdrop` branch. The submodule
is unmodified. Before releasing stable `0.6.0`, we will switch the submodule back to the original
CUI repository and verify against its official `v1.6.0` release.

### Added

- **`ui.OverrideStyle()` borrows design tokens for a block.** Use `using (var style = ui.OverrideStyle())`
  to override a radius, control height or palette colour and restore it on exit, even if the body
  throws. Scopes nest, only the innermost can write, and storage is reused after warm-up. Tokens
  read during paint, such as focus-ring colours and shadows, keep their original values. Use
  `ui.Style` outside the scope for an app-wide change. CUI002 reports a dropped scope.
- **Window backdrops.** `CuiAppOptions.Backdrop` asks for the material behind the window at creation —
  `Translucent`, `Blur`, `BlurAlways`, `Window` (Mica), `Sidebar` (Mica Alt) or `Popover` (Acrylic) —
  and `CuiAppOptions.Opacity` sets how much desktop shows through a translucent one (255 is opaque,
  the default). `CuiApp.SetBackdrop` switches at runtime, `CuiApp.Backdrop` reports what was applied
  after any platform fallback, and `CuiApp.SetOpacity` adjusts the current one. The same methods are
  available on `CuiWindow` for hosted apps. Windows maps the roles
  and every other backend leaves the window opaque. A translucent or always-blurred window has no
  system caption: pair it with `CustomTitleBar` and `ui.TitleBar`.
- **Boards.** `ui.Board(id, ref NodeView view, BoardOpts)` draws boxes placed freely on a canvas that
  pans, zooms and minimises, joined by curved, straight or elbow lines with optional labels, dashes and
  caps: `ui.BoardItem(itemId, ref RectF rect, BoardItemOpts)` builds an item's content, `ui.BoardLink`
  a line (pass `ref string` for an editable label), and `ui.BoardMenu(id, ref BoardTarget)` the context menu. Dragging, resizing, deleting,
  selecting, handles that pull a new line, and double-click activation are reported by the widget
  (`BoardItemDeleted`, `BoardLinkRemoved`, `BoardLabelChanged`, `BoardLinkCreated`,
  `BoardLinkDropped`, `BoardActivated`, `BoardSelected`). You own the item ids, rectangles and links,
  as with the node editor, and the board writes the rectangles back in place.
- **`ui.Focus(id)`** gives the keyboard focus to any focusable control when it is next built (0 clears
  it), for a shortcut such as Ctrl+F that reaches a search field. `ui.RequestComponentFocus` stays the
  call for a canvas built with `CanvasOpts.ComponentInput`: CUI grants component input from that path
  only, and the two are pinned by `CanvasRuntimeTests`.
- **Table and data-grid columns sort high to low first** when `DescendingFirst` is set, as counts,
  sizes and dates are read. The existing constructors keep working and mean `DescendingFirst = false`.
- **`ui.TableRevealRow(row)`** keeps a row of a scrolling table in view with the least movement, as
  `ui.ScrollReveal` does for a list.
- **JSON viewer selection:** a click selects a value, and `ui.JsonViewSelectedPath` /
  `ui.JsonViewSelectedValue` answer its path and text; `JsonOpts.MaxNodes` raises the size at which a
  document is reported as too large.
- **`ui.CommandPaletteQuery()`** returns the text typed in the palette's search field, and the field
  holds 1023 bytes instead of 127.
- **`ui.Metric` takes a `Color`** for its value, so a count that needs attention can show it.
- **A Boards page in the gallery.** Tiles, rectangles and links the app owns: the board moves and
  resizes them, joins them from handles, keeps the labels a user edits, and reports deletions,
  double clicks and created lines back; a read-only board shows the same canvas with the editing
  switched off.

### Changed

- **Custom title bars compose inline (breaking).** `ui.TitleBar(title)` still draws the standard
  bar. Replace the `leading:` and `trailing:` callbacks with a `using (ui.TitleBar(id, title, opts))`
  scope and draw controls and spacers in order. CUI owns the standard bar's window buttons, caption
  hit testing, resize borders and Windows Snap Layout target. For layouts that need arbitrary drag
  areas or individually styled controls, use `ui.TitleBarDragRegion` and `ui.TitleBarButton` instead.
  The two can share a frame in separate areas; when they do, use `TitleBarOpts.NoWindowButtons`
  for native segments if you supply your own buttons. `ui.HasCustomTitleBar` is available for
  platform-specific layouts. The gallery and file preview use the native scope. `ui.Disabled`
  disables composed hit targets but does not disable native caption dragging.
- **CUI pin:** 600 non-variadic functions (was 574), 320 generated wrappers, 207 hand-written, 26
  excluded, 0 pending; 199 option structs and 114 records.

### Fixed

- `cui-mini --CuiSharpVersion` now writes the requested package version instead of always restoring
  the latest stable version. Disabled and loading buttons now report as unavailable in the semantic tree.
- The file-based template no longer sets `DebugType=none`, which had stopped `dotnet watch` from
  hot reloading it. Pass `-p:DebugType=none` on the publish command for a binary with no symbols.
- `CuiApp.Screenshot` checks the current frame's physical size and the array length before letting
  CUI render into it, including on the first frame and after a resize.
- The frame-callback sweep frees expired keys without building a temporary list, so a frame that
  retires them no longer allocates; a regression test pins 0 B for that path.

## [0.5.1] — 2026-11-26

### Added

- **Interactive custom canvases, wheel capture and cursor control.** `ui.Canvas(id, width, height,
  paint, opts)` takes `CanvasOpts` (`Focusable` for a Tab stop, `ComponentInput` when the canvas
  routes keys itself); `ui.RequestComponentFocus`, `ui.ComponentHasInput`, `ui.IsFocusVisible`,
  `ui.FocusedId` and `ui.IsWindowFocused` drive and query focus. Inside a painter,
  `paint.WheelRegion(id, rect)` claims the wheel over a rectangle and `ui.TryTakeWheel(id, out
  delta)` consumes it on the next frame without scrolling the page. Resolve IDs with `ui.MakeId`
  while building the canvas, before deferred paint. `ui.Cursor` now has a setter (`ui.Cursor = Cursor.Hand`).
- **Window placement, positioning, resizing and runtime system-theme switching.** `CuiWindow` and
  `CuiApp` add `TryGetPlacement(out WindowPlacement)`, `SetPosition(x, y)`, `SetSize(width, height)`
  and `SetFollowSystemTheme(follow)`, and `CuiAppOptions.Placement` reopens a window at its saved
  normal bounds and maximized state. Headless runs use the normal size unless `CUISHARP_VIEWPORT`
  overrides it. Switching to System no longer discards a pending accent change.
- **Custom window caption on Windows.** Set `CuiAppOptions.CustomTitleBar` and draw `ui.TitleBar`
  once per frame. The widget owns the drag region and window buttons; optional leading and trailing
  controls stay clickable. CUI keeps the native resize borders and shadow. The gallery uses the
  same API for its branded bar.
- **Signature stroke export.** `ui.SignaturePoints(id, out strokeCount, points, strokeEnds)` copies
  the points and stroke-end indices drawn on a `SignaturePad` into caller spans (or reports the
  counts when passed empty spans). The gallery's Capture page shows both counts once signed.

### Fixed

- **The window controls go through CUI instead of Win32.** `CuiWindow` and `CuiApp` expose
  `Minimize`, `ToggleMaximize` and `IsMaximized`, but both only ever called Win32 directly and did
  nothing elsewhere, while CUI has carried out the same requests on X11 and macOS all along. Both
  now ask CUI (`cui_app_minimize`/`cui_app_maximize`/`cui_app_restore`) and read the state back from
  `cui_app_window_state`, so an app that holds a `CuiApp` or `CuiWindow` (from `CuiApp.Create`, or
  from `WindowCreated` on Windows where `CuiApp.Run` recovers the handle) drives the same CUI path
  everywhere. A fixed-size window no longer maximizes: CUI refuses one, and the old Win32 path did
  not. Disposing a `CuiApp` now also releases its `CuiWindow` and uninstalls its live-resize hook,
  matching `CuiApp.Run`.

### Changed

- **Seventeen fewer exclusions.** Every function in `cui_app.h`, the custom-canvas input and wheel
  surface, `cui_set_cursor`, and `cui_signature_points` are bound now: 195 option structs, 113
  records, 305 generated wrappers, 201 manual, 24 excluded, 0 pending.
- **CUI is now pinned at `6864776`, nine commits past the `v1.5.0` tag** (upstream has tagged nothing
  newer). `cui_title_bar_hit_test`, `cui_app_desc.custom_title_bar`, and the `window_frame` and
  `window_button` hooks are available as raw interop. The hit test has no higher-level wrapper until
  upstream ships the `cui_title_bar` widget; see [PLAN.md](docs/PLAN.md). The build keeps platform
  hooks when `cui_app_create` merges its own.

## [0.5.0] — 2026-11-26

### Added

- **CUI is now at v1.5.0 (`f9597a3`), 99 commits past `6e6b353`**: 41 new functions, five new
  struct definitions plus an opaque GPU handle, and the Direct3D 12/Vulkan/Metal section.
  [bindings/coverage.txt](bindings/coverage.txt) accounts for 573 non-variadic functions with 0 pending.
- **Tree tables drag and drop** (`TreeTableOpts.Draggable`): rows drag to move nodes, with a drop
  line or outline, edge scrolling and Esc to cancel; the table reports
  `TreeTableEvents.Dropped`/`DropTarget`/`DropWhere` and `CuiTree.Move(nodes, root, move, target,
  where)` relinks the model. `canDrop` refuses a place through the frame-callback bridge. A right
  click opens `ui.TreeTableMenu(id, ref node)` for the row under the pointer.
- **Chart annotations take a `Color` of their own**, and line and bar charts take `XMin`/`XMax`,
  so an annotation's x is in the chart's own units instead of a sample index.
- **Trace viewer links**: `TraceOpts.Links` draws dependencies between spans as curves with an
  arrowhead; `TraceResult.HoveredLink` says which one is under the pointer, and `ui.TraceSpanRect`
  says where a span was drawn, for overlays.
- **Axis-label callbacks** in `DotChartOpts.XLabel` / `ValueLabel` and `EventTrackOpts.Label`:
  a `Func<double, string?>` for month names, dates, or a decimal comma, held through paint and
  written as bounded UTF-8. Without a callback the format strings still decide.
- **`ui.ScrollReveal(scroll, row)`** keeps a row of a scroll area in view with the least movement.
- **`ui.UpdateImage(tex, x, y, w, h, rgba, stride)`** updates a rectangle of an existing RGBA8
  texture in place, for live video and dynamic bitmaps; the wrapper validates the stride and the
  span before native sees either.
- The public surface gains `TreeDrop` (before/inside/after), `InputEventKind` and `WindowState`.

### Changed

- **Existing chart, event-track and tree-table signatures remain available.** `ChartAnnotation`
  and `TraceResult` have new fields; their previous constructor overloads still work.
- **The excluded count grew from 6 to 41.** New touch, input-hook, cursor, focus-scope, window-state
  and custom-canvas calls fall under existing section exclusions. The optional GPU renderer is
  newly excluded; these exclusions do not mean CuiSharp ships managed support for those features.
- **Release measurements:** the gallery publishes at 3 365 888 B, its own face lists installed,
  under the 3.30 MiB ceiling that installing them moved to (3 211 264 B without the call); the
  chart harness runs 0.92 ms and 0 B/frame under its 1.00 ms ceiling. The CHART app shape measured
  1 238 016 B and its ceiling moves from 1 235 000 to 1 240 000 B. The measurements do not isolate
  the cost of individual upstream features.
- **One frame owner per background operation.** Start `Mutation` or `Progressive<T>` during
  its window or surface's draw (a click or `OnInitialized`), not from a constructor. Other
  surfaces no longer consume its result or redraw demand. Cancellation and replacement detach
  immediately without running user cancellation callbacks in the frame. A throwing mutation
  apply is reported in `Error` and headless `Faults` instead of interrupting the frame.
- **Use `Latest` or `apply` instead of `Mutation<T>.TryPublish`.** The one-shot polling method
  is removed. Analyzer CUI005 and its code fix are removed: `ConfigureAwait` does not move a
  continuation onto CuiSharp's frame thread.

## [0.4.7] — 2026-11-22

### Changed

- **System-font fallbacks are mapped, not copied.** `ui.UseSystemFontFallbacks()` read each chosen
  font file whole into private memory and kept it for the window's lifetime, so a machine whose CJK
  face is an 18.8 MB `.ttc` collection paid the collection: an idle disk app measured 76.8 MiB of
  private working set with the fallback set installed against 25 MiB with it off, and the difference
  was the font bytes. The file is now mapped read-only and CUI is handed a pointer into the map,
  which is what `cui_font_load_memory`'s `copy=false` contract already asks for: the caller keeps
  the bytes alive, so the view is released only after the native context that borrows it is gone —
  a window's views with `UiFrameState.Release`, which `CuiApp.Run` now calls when `cui_app_run`
  returns. A file that cannot be mapped falls back to `cui_font_load_file`, so the app still gets
  the face. The same scripts install, and a test pins that a mapped face draws the pixels the
  copied one drew. Measured runtime goes the other way: the same app holds 26.3 MiB private with
  fallbacks still enabled. In the executable it costs the trimmer's reach for
  `System.IO.MemoryMappedFiles`: 512 B on a minimal app and 3 072 B on a published `cui-mini`;
  the gallery is byte-identical.
- **Two samples join the set**: `file.cs`, a file preview that edits git-tracked text with a diff
  gutter, and `hotkey.cs`, a Windows hotkey manager that can capture the foreground application's
  selection before launching the bound app. Both call `ui.UseSystemFontFallbacks()` like the other
  four, and `samples/README.md` now describes six.

## [0.4.6] — 2026-11-21

### Changed

- **The shell's own folder picker on Windows.** `window.PickFile` with `FileDialogKind.Folder` used
  to open CUI's legacy `SHBrowseForFolderW` tree; it now opens the dialog Explorer itself uses
  (`IFileOpenDialog` with `FOS_PICKFOLDERS`), in managed code. The native library is unchanged, and
  files and save paths stay with CUI's dialogs, which already ask the shell.

## [0.4.5] — 2026-11-17

### Changed

- **`ui.UseSystemFontFallbacks()` no longer stalls the first frame.** Asking which face draws each
  script is a font load and a render per candidate — around half a second — and it used to run
  inside the frame that asked, so a window opened onto a blank surface and painted nothing until the
  search was over. The search now runs on the pool (opening each candidate font file once across all
  scripts instead of once per script) and the first frame that finds its answer loads the faces it
  chose, so the window paints immediately in the bundled faces and the other scripts appear as soon
  as it lands. The return value is still the number of installed faces, and 0 on the frames before
  the search lands; `ui.UseSystemFontFallback("中文")` is unchanged and still answers inside the
  frame. While the search is out — and on the frame that installs a face, in case text was drawn
  earlier in that frame — the call asks CUI for the next frame so an otherwise idle window keeps
  drawing until the faces are applied, and `HeadlessApp.Settle` waits for an in-flight search
  before spending its frame budget. A minimal AOT app that asks for system faces is about 45 KB
  larger, because background work brings the thread pool in.

## [0.4.4] — 2026-11-17

### Added

- **`Progressive<T>` and unified `Mutation` lifecycle.** `Progressive<T>` is the many-report sibling
  of `Mutation` for work with no single result: a scan's counts, a download's bytes, a spectrum
  table, a live feed. The producer runs on the pool and calls `publish` as it goes; `Draw` reads
  `Latest` with a volatile load, so there is no `CancellationTokenSource`, `Volatile` field or
  `RequestWakeup` cadence to hand-roll. Both `Mutation` and `Progressive<T>` now share the same
  verbs (`Run`, `Restart`, `Cancel`, `Dispose`, `Latest`, `IsRunning`, `Error`), and
  `ui.ActionButton(label, op)` binds a button's loading, error badge and retry states in one call.
- **Zero-allocation `ui.Keyed` over `IReadOnlyList<T>` and `ReadOnlySpan<T>`.** `ui.Keyed(items, static x => x.Id)`
  now accepts `IReadOnlyList<T>`, `List<T>` and `ReadOnlySpan<T>` (with an optional `Func<T, int>`
  selector or index fallback), indexing lists directly so `foreach` never boxes an interface
  enumerator. CUI007 now flags bare `foreach` over an interface enumerator in a frame.
- **Component hosting without DI (`CuiApp.Run([options,] component)`) and `builder.AddPage<TPage>()`.**
  A single-file or mini app can run a `Component` directly through `CuiApp.Run` without pulling in
  the DI container, and a hosted multi-page app registers screens once with `builder.AddPage<TPage>()`.
- **Multi-targeted for `net10.0` and `net11.0`.** `CuiSharp`, `CuiSharp.Testing` and `CuiSharp.Tools`
  now ship native `net10.0` and `net11.0` targets.
- **`ui.UseSystemFontFallbacks()`** installs this machine's faces for CJK, Cyrillic, Greek, Arabic,
  Hebrew, Thai, Devanagari and emoji in one call, so a folder name, a download name or a music tag
  written in another script draws instead of disappearing. A script the bundled Latin faces already
  cover is left alone, and `ui.UseSystemFontFallback("中文")` remains the single-sample form.
  Both helpers cache results per UI context: call directly in Draw, without a startup flag or
  per-frame IO, font loading or managed allocation. Candidate lists and script samples are best
  effort, not a guarantee of language coverage.
- **A menu's trigger is a recorded control of its own**: `ui.Menu` now records `MenuButton "Options"`
  — named by the menu's title, or by the tooltip of an `IconOnly` trigger — so `dotnet cui tree`
  shows the button that opens the menu while the menu is closed, and `dotnet cui click` can open it.
  An action reachable only through a menu used to be undrivable from a scripted session.

### Fixed

- **A completion and the running count are observed in a fixed order.** `PendingWork.Settle` now
  records the one frame a completion is owed before it drops the running count, so a host that sees
  `PendingOperations == 0` also sees `PendingWork.Any`; the two counters could be read the other way
  on a fast scheduler, which is what made the hosting test flaky on `ubuntu-latest`.
- **The frame boundary is the host's, not a component's.** `Mutation`'s `apply` callback now runs
  in a plain `CuiApp.Run` app and in the manual `CuiApp.Create`/`Frame` loop, not only in
  `CuiApplication` and tests: every host enters a frame through the same drain/wake/reset pair, so a
  result is applied and a pool thread can wake a sleeping window. The boundary is installed by the
  first component or background operation, so a plain app that uses neither still trims the hosting
  layer out. The frame contract in `hosting.md` names both hosts.
- **CUI001 no longer advises a `Query` type that does not exist.** The message names `Mutation` (one
  result) or `Progressive` (reports as it runs) and points at `hosting.md`, and CUI001/CUI007 no
  longer treat background `Task`-returning work delegates inside `Draw` or a `Component` as in-frame
  code.
- A recorded `MenuItem` no longer borrows the id and rectangle of whatever drew before the menu.
  `cui_menu_item_ex` creates the item's node under `cui_make_id(label)` and never publishes
  `last_id`, so the recorder derives that same id; before, every item claimed the trigger's rect
  and a click on an item landed on the trigger.
- Loading a font that fails no longer reports a fallback: `UseSystemFontFallback` and the pixel
  probe now treat a failed load as nothing to install instead of treating the error id as a face.
- Font probes preserve the active frame's arena, callbacks and statistics, reject partial sample
  coverage, and never borrow glyphs from bundled faces when checking a candidate file.

## [0.4.3] — 2026-11-16

### Added

- **CUI is now at `6e6b353`, 148 commits past 1.4.0**: 36 new functions, 32 new structs, and the new
  Creative controls header section; the existing Voice section gains its widgets. Every function has a decided status in
  `bindings/coverage.txt`: 532 functions, 0 pending.
- **The creative controls** (gallery page *Creative controls*): `ui.StatusTag` with the eight states,
  `ui.RatioSlider`, `ui.GradientSlider` (hue, white balance, opacity, and a `ref Color` under the
  thumb), `ui.StepSlider`, `ui.PaletteStrip`, `ui.AspectPicker`, `ui.OptionAction`, `ui.SeedField`
  and `ui.PatternMeter`. `ui.SkeletonGroup` takes a body, `ui.Veil` opens and closes around one.
- **Live collaboration** (gallery page *Collaboration*): `ui.PresencePill`, `ui.LiveCursors`,
  `ui.SelectionRing`, `ui.SelectionBar`, `ui.ResultCard`, `ui.CanvasControls` and `ui.FormatBar`,
  built on `LiveUser`, `SelectionAction`, `NodeView` and `TextFormat`.
- **Voice** (gallery page *Voice*): `ui.VoiceWave` (with `ref float progress` for a clip you can
  seek), `ui.VoiceNote` over a `VoiceNoteState`, `ui.VoiceSession`, `ui.TypingIndicator`,
  `ui.StatusSpinner`, and `CuiVoice.Resample(levels, columns)` for keeping a short waveform without
  a frame. `CuiVoice.Silent` is CUI's "no audio at all" level.
- **`ui.SetClipboard(text)` and `ui.GetClipboard()`** wrap the platform clipboard CUI added: the
  text is copied out of frame memory, so it stays valid after the frame.
- **Seven new data records**: `Aspect`, `MeterPart`, `SelectionAction`, `LiveUser`, `TextStyle`,
  `TextFormat` and `VoiceNoteState`. A widget that writes its state back takes that record `ref`.

- **`dotnet cui session --script <file>`** names the command file instead of relying on `<` input
  redirection, which Windows PowerShell does not have. Stdin still works in a POSIX shell.
- **`dotnet cui doctor`** checks this tool's version and API catalog against the CuiSharp version
  the app resolved, reports a floating `#:package CuiSharp@*`, a missing `ApplicationIcon`, and
  whether NativeAOT is configured. `--json` is machine-readable, `--strict` fails on warnings, and
  `--aot` performs the Release publish of an app that enables `PublishAot` and reports its
  IL2xxx/IL3xxx warnings.
- **`png --size` / `--sizes`, `--env` / `--state` and strict `find` / `click`** from the earlier
  headless workflow pass: one viewport or a png matrix, an isolated app state root, extra
  environment, and a refusal to guess between equally good matches. `CUISHARP_VIEWPORT` makes a
  headless frame the requested size; `ui.MarkReady()` and `--wait ready` replace frame counting for
  async data.
- **Semantic roles, values, state and automation ids.** Every recorded node now exposes `Role`,
  `Name`, `Value`, `SemanticState` and `AutomationId`; `ui.Id` and `ui.Automation` name a control
  independently of its label, and `SemanticNode.ToAccessibility()` is the projection a platform
  accessibility adapter will consume. `dotnet cui tree --details` prints the metadata, and
  `find`/`click` accept `--role`, `--value` and `--id` as well as the existing query text.

### Changed

- **`ui.Treemap` gains `ref int selected`**, with a null-pointer overload preserving display-only
  calls. `ui.Sankey` gains one optional node color per node.
- **`ui.CanvasControls`, `ui.PaletteStrip` and `ui.SelectionBar` are hand-written** to own and copy
  back the per-item flags. Palette colors and lock flags must have equal lengths; without a seed,
  Shuffle reports the press but leaves colors unchanged. Selection clear returns -2, no action -1.
- **CUI adds `cui_spinner_ex` but retains `cui_spinner`**: `ui.Spinner(size)` still compiles, with
  styles available in `SpinnerOpts`. `GanttTask` gained `State`, `GaugeBand` gained `Name`.
- **Short option arrays throw before native can read past them.** This covers toolbar labels,
  step labels, voice owners and sankey node colors. The step range is normalized as in CUI before
  checking labels, and an overflowing native stop count is rejected even without labels.
- **Native flag results are typed**: `WellEvents`, `FormatEvents`, `CanvasEvents`,
  `VoiceSessionEvents`, and the voice note's shared `PlayerEvents`.
- **Record write-back preserves caller-owned const arrays**, including a voice note's waveform.
  `CuiVoice.Resample` rejects overlapping input/output rather than corrupting unread samples.
- **The API-diff helper compares complete header snapshots**, so a moved declaration is not a new
  function and a reformatted typedef is not a removed/new struct. Parenthesized compatibility
  declarations such as `(cui_spinner)` remain visible.
- **Measured budgets move explicitly**: gallery AOT 3 177 984 B (ceiling 3.20 MB), real-time chart
  0.94 ms mean with 0 B/frame (ceiling 1.00 ms). Alternating runs against an isolated old-pin build
  confirm a roughly 14% frame regression; its cause is not yet profiled, not dismissed as noise.
  The three new gallery pages are independently tested at 0 B/frame.
- **`HttpMethod` is now `HttpVerb`.** The old name collided with `System.Net.Http.HttpMethod` in
  every app that also made an HTTP request. `RequestBar` and `CuiHttp.MethodName` take `HttpVerb`;
  the generated C binding is unchanged.
- **`Color.WithAlpha` on a theme token returns the token unchanged.** A token has no channels to fade
  until a frame resolves it, so the old call silently did nothing useful; the guide now shows
  `ui.TokenColor(Token.Accent).WithAlpha(0.14f)` for a translucent tint. `Color.IsToken` now checks
  the whole token marker, including alpha, so a raw color that happens to share G/B is not a token.
- **The samples and headless workflow are platform-neutral.** `stock.cs` uses `SocketsHttpHandler`,
  `download.cs` reveals with `explorer`, `open -R` or `xdg-open`, and the generated binaries are
  named for the host. `music.cs` remains Windows-only because its player is WinRT `MediaPlayer`.
- **`Size` can be inspected**: `IsFit`, `IsFill`, `IsFixed`, `IsPercent`, `TryGetPoints` and
  `TryGetPercent`, with a readable `ToString`. The guide also spells out when to use `Card` instead
  of `Box`, and warns that the OS file dialog (`CuiWindow.PickFile`) is modal and must not run from a
  component's `Draw`; `ui.FilePicker` is the in-frame picker.

## [0.4.2] — 2026-11-13

### Added

- **`dotnet cui -a` drives a window on every backend.** Live attach threw anywhere but Windows, so
  `-a` has meant "on this one OS" and both templates asked for it under a platform condition. What
  Windows uniquely offers is a safe point between frames and a way to reach a sleeping message loop,
  not the ability to drive the window itself: every backend now runs the boundary at the tail of its
  draw callback — the step that ends the frame, which is what lays it out and gives the recorded
  widgets their rectangles — before the next `cui_begin_frame` consumes the input it injects. Nothing
  outside the window thread can wake the other backends, so the frame that just drew asks for the
  next one while a command is pending and for a 500 ms heartbeat when the queue is empty. That
  heartbeat is the only idle cost of an attached window, and the reason a command reaching a
  sleeping one can take half a second. Injecting mid-frame was the other option, and it loses Tab
  navigation: `cui_begin_frame` reads the key state before the callback runs, so the key arrives
  after the frame that should have acted on it. Both templates now set `LiveAttach` unconditionally;
  the file-based one cannot gate it on `DEBUG`, because `dotnet run` builds a file-based app in
  Release.

### Changed

- **Pixel capture says so when it cannot.** `png -a` still needs `cui_app_screenshot` and the
  `cui_app*` the app loop keeps private, which only win32's window user data hands back; elsewhere
  it now answers with that reason instead of faulting inside native code, and the refusal does not
  poison the next capture. The tree, the rectangles and every input step work on all platforms.
- **A close request is handled at the frame boundary**, not on the pipe thread touching CUI's
  current-app pointer and running flag, which the UI thread's teardown could free underneath it.
- **The starter app names its shell regions `header`, `page` and `footer`.** Unnamed containers bump
  the recorded depth without recording a node, so on a freshly generated app the page content nested
  under the header's theme `Segmented` in `dotnet cui tree`, and a path query could not reach a
  region by name.
- **The two documents a generated app ships now have one job each.** The README owns the commands and
  the structure — one command is one process, a session keeps its lines in one app, `-a` needs the
  window `LiveAttach` opens, and a published exe keeps a channel only if it was published for it.
  `AGENTS.md` owns how to work: the four edits a new screen really takes, the six immediate-mode
  rules, and how the allocation gate and the input helpers are used. The repetition is where they had
  started to disagree — the README named a `TestApp` harness that `dotnet cui api` cannot resolve, and
  `AGENTS.md` said a new screen was one entry in `App.cs`.

### Fixed

- **The path grammar in the docs is the grammar `WidgetQuery.Parse` accepts.** Every doc comment and
  generated sample that showed a path wrote `Card "editor" > Button "Save"`, and since only the final
  step of a path keeps a kind, the example as printed never resolved: a reader copying it was told
  "No widget". Paths now print `editor > Button "Save"`, containers bare, and `SemanticNode.Path`
  keeps the readable `Card "editor" > …` while saying that a query drops the container kinds.
- **`dotnet new` no longer copies `bin/` and `obj/` into the generated app.** Those excludes belong in
  `sources.modifiers`; a source-side glob is not read for them.
- **The template's 0 B-per-frame gate can fail.** It measured a raw `CuiSurface.Draw`, so a page that
  allocated only in the hosted path passed, and an error boundary that draws an alert allocates, so a
  throwing page could pass by spending 0 B. It now measures `CuiSurface.LastFrame.AllocatedBytes`
  around `HeadlessApp.Frame()`, takes `prepare:` to drive a page into the state worth measuring and
  `verify:` to assert it survived the measured frames, and asserts no fault after every frame. The
  starter tests mirror `Pages/` and `Services/` and share one `TestHarness.cs` instead of five flat
  files each re-declaring the same fixtures.

## [0.4.1] — 2026-11-12

### Fixed

- **A hot reload reaches the screen without touching the window.** An idle CuiSharp window sleeps
  inside the OS message loop, so an edit applied by `dotnet watch` was live in the process and
  invisible: the window kept presenting the frame it drew before the edit until the user moved the
  mouse. The library now registers itself with the runtime's `MetadataUpdateHandler` — `ClearCache`
  before the delta, `UpdateApplication` once it is live — and wakes the window with a posted message
  that the win32 backend's wait already listens for. No polling and no idle cost: a window that is
  neither animating nor reloaded still draws nothing. A backend that cannot be woken from another
  thread keeps a 500 ms idle cap while `dotnet watch` runs the app.

## [0.4.0] — 2026-11-12

CUI 1.3.1 → 1.4.0. Four functions, four components, and one option array the generator had never
had to express.

### Added

- **CUI's own documentation, wherever it wrote it.** A wrapper used to carry only the sentence above
  the declaration, so an options field, an enum constant or a function documented *beside* its
  declaration reached C# with nothing at all. The generator now reads all four places upstream
  writes in — above the declaration, beside it, above the definition in the C source, and the
  component's description above its options struct — and the result is in the package's IntelliSense
  file, not just in the source: 1 200 option and struct fields that said `const char * unit` now say
  what the field means, 112 wrapped functions gained a sentence (206 down to 94 that have none),
  every constant that CUI comments on says what it is for (`AxisUnits.Hours`: *hours shown as a time
  of day*), and options structs open with the component's description instead of `cui_split_opts`
  (`BlameOpts` now says what Blame is). A section title bar is recognised and dropped rather than
  shown as if it were prose, and CUI's notes to its own next reader — `left to right in any
  interface: see cui__keep_ltr`, written above fifteen thin wrappers — are recognised as such and
  never used as a summary; those wrappers take the description from the header instead.
- **The instruments**: a group of components that read like a panel rather than a page.
  `DotChart(id, series, count, opts)` draws values as a grid of dots with the pointer or the arrow
  keys reading the value under them, and takes `ChartAnnotation`s drawn over it as lines,
  thresholds and labelled points; `EventTrack(id, times, ref count, min, max, ref selected, opts)`
  puts moments on a time axis that a click adds to, a double-click removes and a drag moves, and it
  lines up under a dot chart of the same width; `Readout(label, value, opts)` is one figure with
  its unit and a line of context; `DotDisplay(text, opts)` draws text in a 5 by 7 dot font that
  shrinks to fit or scrolls. The gallery's *Instruments* page shows all four on one screen.
- **`CuiAppDesc.AppId`** names the app to a Linux desktop: the window's `WM_CLASS`, and the Wayland
  app ID, so the dock, the taskbar and `Alt+Tab` show the app's own name and icon instead of `CUI`.
- **`Ui.DotChart` takes `ReadOnlySpan<DotSeries>`**, the way every other chart takes its series, so a
  call site can stack the series inline (`[new(values, "Caffeine", accent: true)]`) and allocate
  nothing per frame. The signature change is the one public-surface edit in this release.
- **Generated documentation.** CUI 1.4 documents every field of every options and data struct in
  the header, so 208 generated wrappers that could only say the C function's name now say what the
  call does, and the option fields carry the header's own words.

### Changed

- **A capacity is the array's length, so it leaves the signature.** `CurveEditor`, `GradientEditor`,
  `KvEditor`, `QueryBuilder` and `EventTrack` no longer take a `capacity`: the wrapper passes the
  span's length. Supplying both let them disagree, and a capacity larger than the span was a
  buffer overrun the type system did not catch.
- **A count beside a record array is now the array's length.** `DotChartOpts.Annotations` and every
  other option struct with a record array derive their count, as string and float arrays already
  did; the field is no longer public, so the two cannot drift apart.
- **An in-place primitive array is copied back every frame**, not only on the frames the widget
  reports a change: native sorts and clamps the array it is given before it draws, and a wrapper
  that kept the caller's unsorted copy would disagree with the index it reports. Converting a
  record still only happens on a change, because that is the conversion that allocates.

## [0.3.3] — 2026-11-12

### Added

- **`dotnet cui docs`** prints the guide, the reference and the behaviour pages that ship *inside*
  the tool: no repository, no network, nothing built and nothing started. `docs read <topic|doc|doc#section>`
  reads one of fourteen task topics or any page whole, `docs search <words>` ranks the sections that
  answer a question and names the read that opens each one, and `--json` makes any of them
  machine-readable. The topics are pointers into the shipped pages, so the tool cannot say anything
  the documentation does not.
- **`dotnet cui session`** relays one protocol command per line from stdin against a single build,
  replacing the `--stdin` flag.
- **A demo icon in both templates.** `dotnet new cui-app` ships `<Project>.ico` wired in with
  `ApplicationIcon`, and `dotnet new cui-mini` generates `<name>.cs` plus a matching `<name>.ico`;
  replacing the file and rebuilding changes the exe icon and the icon on the title bar, taskbar
  button and `Alt+Tab` card. The shipped icon is a black square reading CUI.

### Changed

- **The command line is declared with System.CommandLine**, so `dotnet cui <command> --help` and the
  parser cannot disagree. What the old hand-written help promised and the parser ignored now works:
  `-a <pid|title>` takes its value, `-t/--target` is gone in its favour, `--version` answers with a
  version, and a mistyped verb is answered with the verb that was meant (`clik` → ``Did you mean
  `dotnet cui click`?``). Usage errors exit 2 with the reason on stderr; a failed launch exits 1 with
  one sentence instead of a stack trace.
- **Options belong to the commands that honour them.** `docs`, `api`, `icons` and `ps` answer
  offline and declare no `--project`, `--app`, `--attach`, `--no-build`, `--frames` or `--wait`, so
  they cannot be given one that would be ignored. Options follow the command they belong to:
  `dotnet cui tree --frames 2`, not `dotnet cui --frames 2 tree`.
- **A query is one quoted argument.** `dotnet cui click "Button Save"` is a click on the button
  labelled *Save*; the unquoted `dotnet cui click Button Save` was two words and is now a usage
  error rather than a different query. `dotnet cui click "editor > Save"` quotes the path separator
  that the shell would otherwise read as redirection.
- **`dwell` and `waittext` require their duration**, which the protocol always needed: bare `dwell`
  used to start an app and then fail with an unknown command.

### Fixed

- **The embedded icon reaches the window.** An apphost embeds `ApplicationIcon` as `IDI_APPLICATION`,
  which Explorer reads off the exe but the CUI window class does not find, so a published app wore
  the system's generic logo in the title bar and taskbar. `CuiApp` now loads that resource and sends
  `WM_SETICON` itself when the window opens, small and large, at the system's icon metrics.
- **`dotnet new cui-mini` no longer opens a console window.** The generated file-based app now
  sets `#:property OutputType=WinExe`, so `dotnet publish` produces a GUI-subsystem executable
  like the one `dotnet new cui-app` builds; `tools/verify-template.ps1` reads that subsystem out
  of the published binary.

## [0.3.2] — 2026-11-11

The gallery now draws everything CUI ships, and a published binary carries only what it uses.

### Added

- **Fifteen gallery pages** port the rest of `examples/gallery_more.c`: actions, smart inputs,
  pickers, capture, disclosure, reader, data grid, code, social and media, planning, more charts,
  motion, AI, audio and files. The gallery is twenty-eight pages, one file per page, and
  `tools/snapshots.ps1` clicks and verifies all of them.
- **`wheel <x> <y> <dy> [dx]`** in the headless protocol and `dotnet cui`: scroll at a point, in
  wheel notches. It is how a control below a scroll area's fold is reached before it can be
  clicked — `HeadlessApp.ScrollAt` under it.
- **`pulse [count]`** draws frames without printing the tree — a sampler should not pay for
  serialising the interface it is measuring — and answers with the frame count and the app's
  managed heap size.
- **`dwell <seconds>`** in a `dotnet cui --stdin` session: the tool keeps the app drawing for
  that long and answers with one `STATS` line of wall and cpu milliseconds, frames, fps, heap,
  working set and private bytes.
- **`tools/page-costs.ps1`** walks all twenty-eight gallery pages with a three-second dwell each
  and samples the app's process; the page-by-page table in `docs/PERFORMANCE.md` is its output.
- **`ui.CreateImage` / `ui.LoadImage` / `ui.DestroyImage`** carry `cui_image_*` as typed handles
  instead of raw ints; the cropper, viewer and compare widgets take and return them.
- **`ui.ToggleGroup`, `ui.MultiSelect` and `ui.FilterBar`** wrap the controls that write N
  booleans through one pointer — the generator cannot express them, so they are `MANUAL`.
  `ui.ImageCompare` and `ui.Waveform` keep the caller's values across a frame (`ref`, not the
  zero-on-every-frame `out` the generator would have produced).
- **`ui.DroppedFileCount` / `ui.DroppedFile(i)` / `ui.FileDragActive`** read the files an OS drag
  dropped on the frame and say whether one is over the window right now.
- **The `int` a widget returns for its own events is now an enum.** `ui.NowPlaying`,
  `ui.ChatComposer`, `ui.ResponseActions` and `ui.Comment` return `PlayerEvents`,
  `ComposerEvents`, `ResponseEvents` and `CommentEvents`; `ui.Tour` returns `TourAction`. They are
  generated from the header's own `CUI_*` blocks, so `(events & PlayerEvents.Next) != 0` replaces
  a cast into `Interop` for a constant.
- **`ui.ChatMessage(text, opts)`** is the usual call: the markdown result is an optional `ref`, so
  a plain bubble no longer needs a throwaway local. `ui.InlineEdit(id, ref text)` gets the same
  treatment from a default buffer size.
- **`ui.Style` exposes CUI's design tokens.** `ThemeStyle` is a live view over the theme the frame
  draws with — `RadiusControl`/`RadiusPanel`/`RadiusSurface`, `ControlSm`/`ControlMd`/`ControlLg`,
  `TextXs`/`TextSm`/`TextBody`/`TextLg`, `GetHeading(1..4)`/`SetHeading`, `FontScale`, `Motion`, the
  palette through `style[Token.Accent]`, the four tone colours a widget reads live
  (`ToneInfo`, `ToneTeal`, `ToneViolet`, `ToneRose`) and the two shadow layers of each elevation.
  It holds CUI's own pointer, so nothing is copied, an assignment allocates nothing and applies on
  the next frame. A theme or accent switch keeps the radii, the motion multiplier and the font
  scale, which upstream does on purpose. Padding and gap are not tokens — a container carries its
  own in its `Box` — and the guide shows the preset struct that gives an app one rhythm.
- **`Color` is comparable and printable.** `IEquatable<Color>`, `==`, `!=` and a `ToString` that
  reads `#rrggbb`, `#rrggbbaa` or `Token.Accent`. A token compares as the token, not as the channels
  it resolves to, which is what a widget draws with.

### Changed

- **A size profile in the package.** `build/CuiSharp.Size.targets` compiles the headless channel and
  the framework diagnostics a shipped app never reads out of a **self-contained AOT publish**: the
  smallest app goes from 1 498 112 B to 1 165 312 B (−22.2%) and the gallery from 3 167 232 B to
  2 862 592 B (−9.6%), counting the fix in the third bullet. Migration: nothing to do, unless a
  published exe is driven by a tool — publish it with `-p:CuiSharpHeadless=true`, which is what
  `dotnet cui` now passes to the builds it runs itself. `dotnet run` is untouched: a build that is
  not a self-contained publish keeps the channel and the framework's exception messages.
- **`CuiSharpSizeProfile=false`** turns the whole set off; **`CuiSharpVerboseErrors=true`** keeps
  exception messages and stack traces while leaving the rest on. `DebuggerSupport` is off in a
  published binary too, and is not part of `CuiSharpVerboseErrors`: that property is about what an
  exception says, not about whether one can be stepped through on a machine that is not the user's.
  All three are properties, not API, and the measured values are in [docs/SIZE.md](docs/SIZE.md).
- **A container no longer links every other container.** `LayoutScope.Dispose` used to call one
  `switch` naming all 39 `*_end` functions, so an app that opened a box also linked the end
  functions (and translation units) of pickers, docking and the rest: −24 064 B for the smallest
  app. The end function is now taken in the wrapper that opened the container,
  so a widget is reachable exactly when it is used. No API change; `LayoutScope` and `OpenScope`
  are still what a `using` closes.
- **`dotnet new cui-mini`** ships a single binary by default. The generated file sets
  `PublishAot`, `OptimizationPreference=Size`, `InvariantGlobalization=true`, `StripSymbols` and
  `DebugType=none` with `#:property` — the switches a file-based app has no project file to inherit
  them from — so `dotnet publish demo1.cs -c Release -o .` leaves **one** file of about 1.1 MB
  beside the source instead of an exe and a 6 MB `.pdb`. Its header says how to run it in a second
  (a JIT build of one file) and how to publish it.
- **`dotnet cui` says what to do** when a published app never prints its banner, instead of only
  reporting that it waited.
- **A size budget per app shape.** `tools/size-report.ps1` measures five shapes (a table, a chart,
  form controls, Markdown and code) and `tools/budget-check.ps1 -SizeCsv` compares them with the
  ceilings in [docs/SIZE.md](docs/SIZE.md), so the next CUI release that grows the floor fails a
  check instead of arriving in a release note. Every pull request measures the floor and the
  gallery; the on-demand `budget` job measures every shape with `-RequireAll`.

### Fixed

- **A frame does not collect completions from work started on another thread.** `Mutation` handed
  its completion to one process-wide queue that every surface drained, so the next frame to draw
  could run another thread's `apply` callback against state it did not own, and pay for the allocation
  itself. Completions now queue into the `FrameDispatcher` of the thread that called `Run`; only
  frames on that thread drain them. No API change.
- **`ui.Tour` no longer needs its result assigned to the step.** `cui_tour_ex` returns the action
  the user took and moves the step through its `ref`, so `step = ui.Tour(…)` overwrote the step
  with `CUI_TOUR_NONE` every frame: the tours on the gallery's Tools and Audio pages could not
  advance, and Done left them on screen. `TourAction` makes the mistake a compile error.
- **`pulse`/`frame` refuse a frame count that cannot mean anything** — `pulse 0` answered with
  `-3 heap …` for a negative count, and a count too large for an `int` took the whole session down
  with an unhandled `OverflowException` instead of answering `CUI-ERR`.
- **`dwell` refuses zero, a negative number, `Infinity` and `NaN`** instead of spinning forever or
  reporting a row of zeros, and it works as a one-shot `dotnet cui dwell 3` as well as in a
  `--stdin` session.
- **`ui.ImageCompare` and `ui.Waveform` are generated wrappers again**, not hand-written ones:
  the generator treated a non-const `float *pos` as an array because its name ends in an `s`.

## [0.3.1] — 2026-11-10

The date components speak another language, and the data grid owns its state.

### Added

- **Manual benchmark controls** keep BenchmarkDotNet suites and the frame-time measurement off
  push/PR checks; select `benchmarks` or `budget` when dispatching CI. Linux dependency setup skips
  already-installed packages and bounds apt/network waits without removing consumer verification.
- **IDE quick fixes for CUI002–CUI005** add `using`, guard conditional container bodies, key
  repeated widgets, and remove an awaited BCL `ConfigureAwait(bool)`. The CUI004 fix scopes the
  widget's actual receiver, preserves a using declaration's children, and only offers a foreach
  item or an unambiguous changing integer counter; nested loops and while/do loops need explicit
  keys. Rewrites that introduce compiler errors are refused. Overlapping scope fix-all and fixes
  for the other rules remain open. `CUI002` also catches a discarded scope in a value-less
  expression body. `CUI004` recognizes C# 14 extension members and ordinary Ui members, without
  treating plain display text or calls targeting existing ids as row-state collisions.
- **Windows/Linux ARM64 builds** select each RID's own native toolchain, archive, linker inputs and
  provenance, and reject an archive whose build stamp names another CPU. Verified on hosted
  `windows-11-arm` and `ubuntu-24.04-arm` runners: native build, full suite, NativeAOT render and
  packaged consumer all pass for `win-arm64` and `linux-arm64`.
- **`dotnet new cui-mini`** generates a file-based C# app with `#:package CuiSharp@*`:
  `dotnet new cui-mini -n demo1` creates only `demo1.cs` in the current directory, without a new
  folder. `dotnet run demo1.cs` opens a native window with a counter and theme switch, no project
  or solution. An optional `-o <folder>` selects a separate output directory.
  `--CuiSharpVersion` pins the package when needed. The template gate checks the generated file's
  headless button interaction and, on Windows, observes its visible window opening and closing.
- **`Localization` and `ui.SetLocalization(table)`** translate the month, weekday and "Today" text
  the date picker, the calendars, the gantt and the file browser show — the table `cui_set_strings`
  takes, which stayed `EXCLUDED` in 0.3.0 because CUI keeps the pointer and reads it every frame.
  A `Localization` object holds the managed names (twelve months, their short forms, three weekday
  forms and `Today`, each entry nullable so a partial table falls back to English) and owns one
  unmanaged block, rebuilt only when a name changes; the surface keeps the object alive the way it
  keeps the theme, and `ui.Localization` reads back what is published. `null` restores English, and
  a table with nothing in it costs no block at all. One call is enough — a name changed afterwards
  reaches the next frame by itself — publishing the same table every frame allocates 0 B, and a
  table disposed while it is still published is freed at the frame boundary that follows, never
  under the frame reading it. A table belongs to one surface: publishing it to a second one throws.
- `GridState` and `ui.DataGrid(id, columns, rowCount, state[, body], options)`: persistent selection,
  visible range, sorting and keyboard state, with a `GridScope` that writes interactions back when
  it closes, including on exceptions. CUI002/CUI003 enforce disposing and checking this scope.
- `ui.Segmented(id, items, value)` returns the new index on a change, otherwise `null`. The `ref`
  form remains available.

### Changed

- **Breaking:** DataGrid's six-`ref` form is replaced by `GridState`. The old wrapper supplied one
  selection byte for all rows and retained stack pointers beyond the begin call. The new wrapper
  owns one byte per row and keeps all native state in the frame arena until the scope closes.
- **Breaking:** `QueryField.ChoiceCount`, `ApiEndpoint.ParamCount`, `UptimeService.DayCount`,
  `StackFrame.SourceCount` and `FilterField.OptionCount` (including constructor arguments) are
  removed. Their native counts derive from their companion arrays; explicit `recordFieldCounts`
  overrides identify these input-only records, leaving result counts intact.

## [0.3.0] — 2026-11-10

CUI 1.3: the developer tools it added are wrapped, and nothing is left `PENDING`.

### Added

- **The twenty developer tools CUI 1.3 ships**, generated from the header: `TraceView`,
  `Waterfall`, `GraphView`, `CommitGraph`, `Pipeline`, `Problems`, `KvEditor`, `QueryBuilder`,
  `SchedulePicker`, `Keymap`, `TestExplorer`, `StackTrace`, `Blame`, `Coverage`, `RegexTester`,
  `RequestBar` with `ResponseStatus`, `ApiExplorer`, `FeatureFlags`, `Uptime` and
  `TimeHistogram`. Each returns a typed record (`ProblemsResult`, `PipelineResult`, …) instead of a
  flags integer, and each is a gallery page: *Developer tools* and *More developer tools*.
- **The pure helpers behind them**, usable with no `Ui` and no frame: `CuiRegex.TrySearch` returns
  the match with its named groups; `CuiCron.TryNext` the next run as a `DateTimeOffset`;
  `CuiHttp.ParseQuery`/`SetQuery`/`Reason`/`MethodName` keep a URL's query in step with a table;
  `CuiQuery.Text`/`Match`/`OperatorName` read and test a filter; `CuiFiles.SortTraceSpans` orders
  spans for the trace viewer.
- `ui.CronDescribe(cron)` and the `KeyValue`, `QueryField`, `QueryNode`, `FeatureFlag`, `Commit`,
  `ProblemItem`, `ApiEndpoint` and the rest of the new records: a field CUI keeps in a fixed buffer
  (`char value[64]`, `bool on[8]`) is text or an array to the caller, copied in and out.
- The month, weekday and "Today" names CUI 1.2 put in one place are reachable only through the raw
  layer for now: `cui_set_strings` keeps the pointer it is given and reads it every frame, so the
  wrapper needs storage that outlives the call. `cui_set_strings`/`cui_get_strings` are `EXCLUDED`
  with that reason, and the planned `Localization` owner is in [PLAN](docs/PLAN.md).

### Changed

- **`CurveEditor`, `GradientEditor`, `KvEditor` and `QueryBuilder` take their count by `ref`.** They
  copy the array back after the widget runs (the widget adds, removes and toggles entries), and the
  count is part of that: passing it by value silently dropped the new length.
- **`FeatureFlags` no longer takes a count.** `cui_feature_flags_ex` reads one, and it can only be
  the length of the array the wrapper just filled, so `ui.FeatureFlags(id, flags, envs)` derives it.
  The same applies to every array a widget edits: a by-value count is the array's length.
- **`Keymap`, `RegexTester` and `RequestBar` take your enums, not an `int`.** `ref Mods mods`,
  `ref RegexFlags flags` and `ref HttpMethod method` replace the `ref int` parameters CUI's header
  describes, so a page stops casting at the call site.
- `SchedulePicker` and `RequestBar` default their buffer size (`cap = 128` and `2048`), as
  `FileBrowser` and `FilePicker` already did.
- **Extension classes follow the header's own sections.** CUI marks its sections twice — a rule
  above and below a title, and a title inside a single rule — and the generator read the second
  form as a bare rule, so a whole run of sections landed in `""` and, earlier, several were merged
  into one class (`AppChromeMenuBarToolbarStatusBarDocumentTabs`). Every member is still reachable
  through `using CuiSharp;`; only the class a member hangs off changed, and the new classes are
  named for the section they came from (`DockingUiExtensions`, `TerminalUiExtensions`, …).
- The wrapper count is now **278 generated + 167 hand-written, 0 pending** across 492 C functions,
  with 166 option structs and 100 records ([coverage](bindings/coverage.txt)).
- **The native library is bigger**: the twenty components are ~5 000 lines of new C, so the gallery's
  NativeAOT executable goes from 2 141 184 B to 2 577 920 B and the written ceiling with it
  ([PERFORMANCE](docs/PERFORMANCE.md)). Frame time is unchanged at 0.82 ms and 0 B per frame.

### Fixed

- **The regex tester searched its text in itself.** A wrapper keyed its editable text by the
  widget's id, and the tester edits two strings at once (the pattern and the text), so both were
  handed the same pooled buffer: the second overwrote the first and CUI matched the pattern against
  the pattern. The key is the widget id mixed with the parameter, and the pooled buffer grows when a
  caller asks for more room than it has.
- **The gallery's time histogram allocated on every frame** (three `float[24]` and the series array)
  and kept its selection in a local, so a drag was undone on the next frame. Both are page state now.
- **A helper that borrows the frame arena gives the bytes back.** `CuiRegex`, `CuiCron`, `CuiHttp`,
  `CuiQuery` and `CuiFiles` are documented as usable without a frame, and nothing resets the arena
  outside one: a page that parsed a URL on every click grew it by the click. Each now restores the
  arena it found, and `DeveloperToolTests` holds them to 0 B over a hundred calls.
- **`CuiRegex.Slice` no longer re-encodes the whole text per call**, and takes a `RegexGroup`
  directly, so marking every group of a match costs one substring each. Text that is not ASCII is
  mapped through the runes instead of a throwaway `byte[]`.
- **An edited array is copied back only on the frame the widget reports an edit.** Converting a
  record costs an allocation per string and per fixed array it holds, and the wrappers were
  converting every record on every frame: `FeatureFlags` cost 160 B and `KvEditor` 128 B for a
  steady frame that changed nothing. Both are 0 B now, and `DeveloperToolTests` holds all twenty
  tools to it.
- A record field CUI keeps in a fixed C array is copied both ways: a `FeatureFlag`'s switches, a
  `Commit`'s parents and a `KeyValue`'s key and value need no hand-written wrapper, and the nested
  form (`char group_name[10][24]`, in the regex matcher) no longer stops the generator.

## [0.2.0] — 2026-11-10

### Fixed

- **Window resize keeps up with the mouse.** A drag asked for two full frames and two display waits
  per mouse step, inside the OS modal loop, so the window fell behind the cursor. Now one frame per
  coalesced paint, with the display wait dropped for the length of the drag.
- `OnInitialized` runs on the first frame that draws the component, as documented — it used to run
  before the window existed under `CuiApplication`, so branding set there did nothing.
- A missing or mismatched native library says which RIDs were packaged, the glibc floor and the fix,
  instead of a bare loader message.
- A click no longer leaves its tooltip in `SavePng`; the pointer is parked first.
- `CUI001` also reports `File.*`, `Directory.*` and `Task.Run` inside a frame.

### Added

- `CuiWindow` — the native handle, backend, renderer, size, title, minimize, maximize and close —
  on `CuiApp.Window`, `CuiApplication.Window` and `CuiAppOptions.WindowCreated`.
- `HeadlessApp.Advance(TimeSpan, frames)`, `Settle()`, `Animating` and `ParkPointer()`: animations
  settle without a sleep loop, and a snapshot no longer needs the pointer moved by hand.
- `FindById(id)` and `FindItem(id, index)` on the test harness, `id:` in a query, and `Id` on
  `SemanticWidget`/`SemanticNode` — narrow enough to survive translation.
- `ui.UseSystemFontFallback("中文")`: finds the face this machine has for a script the bundled Latin
  faces do not cover, and registers it. Call it once at startup.
- The package ships `skills/cui-dotnet/` — the guide, the reference, the API pages, CUI's component
  documentation, the hosting guide and the ABI promise — at the path it has in the repository.
- `CuiWindow.PickFile` and `CuiWindow.OpenUrl`: the OS file/folder/save dialog, which had no managed
  API at all, returning `FilePickResult` (`Picked`, `Cancelled`, `Error`) instead of a bool and an
  empty string. `IFileDialogProvider` replaces it in a test, so a picker flow runs with no display.
- `CuiDiagnostics.Report()`: platform, backend, renderer, display, dialog helper, ABI floor. The
  template prints it on `--check`.
- `GoldenPng.Compare(app, path, tolerance)`: a checked-in image with a tolerance instead of an
  exact match; `CUI_UPDATE_GOLDENS=1` accepts a deliberate change.
- `CUI008`: warns on reflection-based `JsonSerializer` calls, which Native AOT trims away.
- `tools/budget-check.ps1` reads the frame-time and binary-size ceilings out of
  `docs/PERFORMANCE.md`; CI runs the size check on every pull request and the frame check on demand.

## [0.1.0] — 2026-11-09

First release: the binding, the runtime, hosting, analyzers, a template, and a way to drive a real
app from a shell.

### The library

- `net10.0` only, NativeAOT and trim-clean, one package: `CuiSharp`.
- Every CUI function has a decided status: 356 generated wrappers, 157 deliberate hand-written
  ones, 4 excluded with a written reason, 0 pending ([coverage](bindings/coverage.txt)).
- Idiomatic generated API: `UiText` everywhere, `ReadOnlySpan` for arrays, `ref` for values,
  `LayoutScope`/`OpenScope` for containers, typed results (`InputResult`, `TreeTableEvents`) instead
  of flag integers.
- Hand-written controls the generator cannot infer: text input with `ref string`, charts with
  automatic decimation, `Canvas` and the drawing primitives, `Terminal`, `LogBuffer`/`LogView`,
  `HexView`, `TreeTable`, per-id `State<T>`, `Api`/AI-interfaces, app chrome, planning boards.
- Steady-state frames allocate **0 B**; the gallery draws in 0.85 ms at 1240×820 (`--fps 900`).

### Hosting

- `CuiApplication.CreateBuilder(args)` — generic host, DI, one `Run<TRoot>()` on the calling thread.
- `Component` with an inline error boundary, `Mutation`/`Mutation<T>` for async work that publishes
  its result at a frame boundary, `WantsFrames` for pages that change on their own.
- `FrameStats` reports what the frame that just drew cost — `DrawMs`, `FrameMs`, `AllocatedBytes`,
  and `Fps`/`IsLive`, which stay honest across the sleeps an idle window takes. `CuiSurface.LastFrame`
  is the same sample for one surface, for tests.
- `ui.Theme`, `ui.Accent` and `ui.ToggleTheme()` — the theme is CUI's, so switching it is an
  assignment inside a frame rather than a dirty flag plus a wire-up. (`CurrentTheme`, `CurrentAccent`,
  `SetTheme` and `SetAccent` are gone.)

### Testing

- New package `CuiSharp.Testing`: `TestApp.Start(component)` drives the real component with no
  window — `FindButton("Save").Click()`, `Type("Milk")`, `Faults`, `PaintedAnything()`, `SavePng()`.
- `app.Tree` / `app.Print()` show the frame as the app drew it, nesting included.
- A tab strip and a segmented control record each item, so `Find("Segment", "Dark")` and
  `dotnet cui click Markets` address the item instead of the middle of the strip. Recording is still
  free: the text of a frame is read when it ends, so a recorded frame reports 0 B as well.
- `CuiSharp.Tools` writes a redirected stdout as UTF-8, so a label with a non-ASCII character
  arrives intact in a pipe, a file, or an agent.

### Tools

- New package `CuiSharp.Tools`: `dotnet cui tree|find|click|type|key|focus|move|frame|faults|png`,
  with `--stdin` for a whole session, `--app` for a published build and `--no-build`.
- Any app is drivable: `CUISHARP_HEADLESS=1` makes `CuiApp.Run` serve the protocol instead of
  opening a window, so there is no debug mode and no second code path. Apps that want the bytes
  back set `CuiSharp.Headless=false`.

### Analyzers

- Seven rules ship inside `CuiSharp`: blocking call in a frame, dropped container scope, unread
  `Open`, constant id in a loop, `ConfigureAwait(false)`, `async void`, allocation in a frame.

### Templates

- `dotnet new cui-app` scaffolds a solution: a two-page app (todos and a simulated market feed) with
  a light/dark switch, a frame-rate and allocation footer, a test project that clicks through real
  frames, and an `AGENTS.md`.

### Breaking changes since 0.1

Nothing was published before this version.

## How to read this file

- Added / Changed / Fixed / Removed, user-facing only. If a change needs a code edit in a user's
  app, it says which.
- A number in this file must come from a gate in [docs/RELEASING.md](docs/RELEASING.md), not from a
  one-off run.
