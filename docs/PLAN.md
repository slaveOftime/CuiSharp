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
  not make.** `InstrumentTests.CachedAxisLabelsAllocateNothingAfterWarmup` measures ~571 B per frame
  drawing a `DotChart` and an `EventTrack` with a cached label callback on windows-11-arm and ~116 B
  on windows-latest — deterministically, across four runs, inside the isolation collection and out —
  while x64 Windows locally and every Linux leg measure 0 B. Not an architecture difference: the
  windows-11-arm host may even run x64-emulated. The test asserts strict zero where it reproduces
  and bounded-and-stable where it does not; a dotnet-counters or dump run on a hosted runner would
  say which type is allocated.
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
  Cocoa â€” needs an upstream API for it; the same wake retires the 500 ms idle cap
  `Hosting/HotReloadWake` arms under `dotnet watch` off Windows. A `cui_app_screenshot` that honours
  `NULL` retires the second, and both belong upstream, not in `native/patches/`. Do not substitute a
  background render loop or silently start a headless app.
- **One intermittent allocation in a steady-state frame.**
  `GalleryPageTests.TheNewGalleryPagesDrawWithoutAllocating` measured 2 256 B in one frame of the
  Collaboration page on a `windows-11-arm` runner, and again in
  `ConvenienceApiTests.ConvenienceControlsAllocateNothingInSteadyState` on Windows x64. Both move with the
  run: the paid test differs, and neither reproduces alone â€” 20 isolated runs and 4 full-suite runs
  passed, then one full suite failed. That shape is a process-wide first use that lands in whichever
  draw reaches it first, not a page's own cost, and the candidates are still open (a formatter
  cache, the UTF-8 arena growing a chunk beside its managed capacity array, a recorded label). Both
  tests now settle before they measure, which still fails a page that allocates per frame. The same
  shape has since shown up in `InstrumentTests.CachedAxisLabelsAllocateNothingAfterWarmup` (5 712 B in
  one full-suite run of four, clean in isolation and in the runs that followed), which rules out that
  test's own draw as the source just as it rules out these pages. A focused regression test reproduced
  88 B when two keys expired in the thread-static `FrameCallbacks` table; the sweep now allocates 0 B.
  This removes one candidate for tests that measure the whole frame, but the sweep ran before the
  app-draw timing sample, and it was not confirmed as the cause of the reported spikes.
- **Board tiles in the semantic tree.** A `BoardItem`'s children are recorded, but their rectangles
  come back empty on a surface, so neither a test nor `dotnet cui click` can aim at a tile by what it
  drew; the widget has to publish the rectangles it laid out.
- **macOS signing and notarization** for a distributed `.app`.
