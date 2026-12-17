# What is left

Only open work. What shipped is in [CHANGELOG.md](../CHANGELOG.md); how to build, test and release is
in [AGENTS.md](../AGENTS.md) and [RELEASING.md](RELEASING.md); the decisions that must not break are
in [ARCHITECTURE.md](ARCHITECTURE.md). Every item here passes the same gates as any other change.

## 1. Open work

- **Remaining analyzer code fixes** for CUI001, CUI006â€“CUI008. CUI002/CUI003 rewrite scope disposal
  and guards; CUI004 keys repeated widgets in simple for/foreach loops. IDE-only fixes ship in
  a separate assembly so command-line analyzers do not depend on Workspaces. Still needed: safe rewrites for the remaining rules and sequential
  fix-all for overlapping scope bodies. Nested loops and ambiguous row keys remain manual.

- **Profile the real-time chart regression since the post-1.4.0 sync.** Alternating old-pin and
  post-1.4.0 builds measured 0.82â€“0.84 ms versus 0.94 ms at 1280x720, with 0 B/frame. The
  subsequent v1.5.0 measurement is not an isolated comparison; identify the cost before assigning
  it to upstream. Native fixes still belong upstream.
- **A managed GPU renderer bridge** â€” `cui_gpu_*` are excluded: CUI builds them behind compile-time
  flags and hands over a native interface of function pointers and device handles. Worth a design
  only if an app needs to skip OpenGL.
- **Remove the Data display page's other idle allocations.** The page allocated before v1.5.0;
  the tree table's callbacks now reuse frame slots and the gallery caches their delegates. Profile
  the non-tree demo before attributing the remaining bytes.

- **A backdrop demo.** The boards page shows `ui.Board` with app-owned tiles, rectangles, links and its
  context menu; a `Backdrop.Window` window belongs in the gallery only once a machine with
  composition reports the same pixels twice.

## 2. Where upstream has to move first

`native/CUI` is pristine (D2). These are its work, not ours:

- **A glyph-coverage query** (`cui_font_has_glyph`). `UseSystemFontFallback` currently decides by
  painting a sample and comparing pixels, because a missing glyph still reports a `.notdef` advance.
- **A window icon** on all three platforms, and `_NET_WM_ICON` on X11. The handle is now reachable
  (`CuiWindow.NativeWindow`), so an app can P/Invoke its own on Windows today.
- **Documentation on the declaration.** 91 wrapped functions still say nothing but the C name.
  Everything CUI writes now reaches the wrapper (above the declaration, beside it, above the
  definition, the component's paragraph wherever upstream attached it, and every field and constant
  comment), so what is left is what upstream has not written: `ui.Button`, `ui.Text`, `ui.Card` and
  their neighbours get a sentence only when CUI documents the function itself. A few components are
  documented in a block that no declaration follows â€” `cui_code_editor_ex`'s paragraph sits between
  the previous struct's comment and `cui_text_mark`'s own one-liner â€” and libclang attaches it to
  neither, so it is unreachable without reading sections rather than declarations.


## 3. Tracked gaps, not planned

- **A per-frame allocation on hosted Windows runners that this repository's machines and Linux do
  not make.** `InstrumentTests.CachedAxisLabelsAllocateNothingAfterWarmup` measured ~571 B per frame
  drawing a `DotChart` and an `EventTrack` with a cached label callback on windows-11-arm and ~116 B
  on windows-latest — across four runs, inside the isolation collection and out — while x64 Windows
  locally and every Linux leg measure 0 B. A later windows-latest run read 0 B in the first
  ten-frame batch and 3368 B in the next, so it is the same runtime-side intermittent allocation
  `AllocationStats.AssertSteadyStateAllocatesNothing` describes, not the widget. The test now reads
  the frame's own draw (`LastFrame.AllocatedBytes`) and requires the median of nine ten-frame
  batches to be zero; a dotnet-counters or dump run on a hosted runner would still say which type
  is allocated.
- **One access violation in `cui_end_frame`, seen once.** A full-suite run crashed the test host with
  `0xC0000005` in `Native.EndFrame` while `NewComponentTests.TerminalKeepsItsScrollbackAndCostsNothingPerFrame`
  drew on a `CuiSurface`: the test passes alone, and two later full runs passed. It arrived with the
  `8c8ff45` pin â€” the same suite was clean at `6864776` â€” so treat it as upstream or ABI work until
  proven otherwise, and reproduce it with the whole suite, not the one test. A native fault is not a
  flake to rerun away: find the order that triggers it before shipping the pin. The separately
  reproduced first-frame `CuiApp.Screenshot` failure was guarded in managed code; that does not
  explain the headless terminal failure.
- **Accessibility.** CUI publishes no accessibility tree, so there is no UIA, AT-SPI or
  NSAccessibility. The semantic tree is the foundation to build on, not a substitute.
- **Installing a skill into a particular agent harness.** `dotnet cui docs` is the portable form of
  the guide: it works in any shell, for any tool. Per-harness registration (a `skills/` folder, a
  plugin manifest, a system prompt) stays a local convention, and none of it is generated.
- **One window per app.** CUI creates one window; multi-window is an upstream question.
- **IME coverage** beyond what upstream implements.
- **Chart time axes and gaps.** The managed `NormalizeMode` is a y-value transform; CUI still spaces
  line/bar points uniformly by index and has no explicit gap segments. True timestamps, irregular
  calendars, aligned hover/labels and NaN-gap semantics need native API and renderer work upstream.
- **Complete layout introspection.** `cui layout` can report verified named rectangles and
  lower-bound unions, but CUI exposes neither id-0 container rectangles nor authoritative
  scroll/content extents. A read-only layout walk and scroll-info API belong upstream.
- **A wake for an idle window off Windows, and pixels for a live one.** Live attach works on every
  backend, but two things still need the Win32 backend. Only it can be woken from another thread â€”
  CUI pumps messages inside `cui__plat_wait` there, so a post is a frame â€” while the other backends
  are reached by a half-second heartbeat the frame loop arms itself (`LiveSession.FrameDrew`), which
  is why a command that arrives at a sleeping X11 or Cocoa window can take that long to answer. And
  only it hands back the `cui_app*`: `cui_app_screenshot` takes no `NULL` for "the running app" the
  way the other `cui_app_*` calls do, so `dotnet cui png -a` answers with that reason off Windows
  while the tree, the rectangles and every input step work. A backend that can be woken from another
  thread â€” an X11 client message, `glfwPostEmptyEvent`, `SDL_PushEvent`, a main-queue dispatch on
  Cocoa â€” has arrived (`cui_app_wake`, pinned but not yet wrapped — `CuiApp` owns the app handle): calling it from the dispatcher's wake off Windows replaces the half-second heartbeat, backend by backend, and retires the 500 ms idle cap
  `Hosting/HotReloadWake` arms under `dotnet watch` off Windows. A `cui_app_screenshot` that honours
  `NULL` retires the second, and both belong upstream, not in `native/patches/`. Do not substitute a
  background render loop or silently start a headless app.
- **Cross-platform close confirmation.** `Closing` is Windows-only today, because the veto rides the
  window-procedure hook (D16). Upstream now has `cui_app_set_intercept_close` and
  `cui_app_close_requested` on every backend (pinned, but `EXCLUDED` — window ownership stays with
  `CuiApp`). Driving the managed veto through them means asking on the next frame rather than inside
  the close message, then quitting through `cui_app_quit` — a behaviour change that wants its own
  design and per-backend checks, not a sync drive-by.
- **One intermittent allocation in a steady-state frame.** Located, and answered by the assertion
  rather than by a fix, because it is not the app's cost. Attributed by instrumenting the draw: over
  20 000 frames of the Collaboration page, one frame in about five thousand allocated exactly 32 B
  with every mark inside the page reading zero. The bytes land inside a `[LibraryImport]` call —
  `cui_pop_disabled` on the shell's disabled gate, `cui_pop_id` inside the `ui.Id(Page)` scope — i.e.
  after the page finished drawing, where no app code runs; 200 000 calls of those same two stubs in
  isolation allocate 32 B once and never again, and a forced `GC.Collect()` does not re-arm them. A
  macOS runner charged 2 040 B the same way. `AllocationStats.AssertSteadyStateAllocatesNothing` now
  measures nine ten-frame batches after settling and requires their median to be zero: a page that
  allocates even 8 B a frame fails every batch, while the runtime's rare few bytes cannot fail a run.
  The earlier 2 256 B on `windows-11-arm`, the 5 712 B in
  `InstrumentTests.CachedAxisLabelsAllocateNothingAfterWarmup` and the 88 B the `FrameCallbacks`
  sweep used to cost belong to the same family — the frame's own draw reading zero is what the harness
  can honestly measure.
- **Board tiles in the semantic tree.** A `BoardItem`'s children are recorded, but their rectangles
  come back empty on a surface, so neither a test nor `dotnet cui click` can aim at a tile by what it
  drew; the widget has to publish the rectangles it laid out.
- **macOS signing and notarization** for a distributed `.app`.
