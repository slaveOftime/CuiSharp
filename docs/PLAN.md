# What is left

Only open work. What shipped is in [CHANGELOG.md](../CHANGELOG.md); how to build, test and release is
in [AGENTS.md](../AGENTS.md) and [RELEASING.md](RELEASING.md); the decisions that must not break are
in [ARCHITECTURE.md](ARCHITECTURE.md). Every item here passes the same gates as any other change.

## 1. Open work

- **Production readiness before `1.6.x`.** Execute [PRODUCTION-READINESS.md](PRODUCTION-READINESS.md)
  one phase at a time, reporting evidence and blockers before continuing. Runtime ownership and
  the public API review are complete. Portable tests now execute, and the terminal descriptor has
  stable storage through deferred paint. `1.6.0-rc.1` is published: five-platform CI (including
  native Wayland and macOS ARM64 execution), a five-RID release dry run and consumption of the
  published packages from nuget.org all passed, with unchanged budgets. Stable is not cleared: the
  unreproduced historical crash and the documented accessibility/IME/signing limits still need a
  stable-release decision.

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

- **Historical terminal access violation, cause not proven.** A full-suite run faulted in
  Native.EndFrame while Terminal drew. Phase 3 found that CUI retains the buffer descriptor for
  deferred paint but the wrapper lent a managed field whose pin ended at P/Invoke return. The
  descriptor now has stable unmanaged storage, and collection/scrollback/pixel regressions pass.
  Isolated old-wrapper experiments did not reproduce the fault or descriptor movement on this
  runtime. Do not describe successful reruns as proof that this was the historical cause; retain
  crash diagnostics if it recurs. Native CUI remains pristine.
- **Broader system-font coverage remains best effort.** The RC fixes creation-time Linux CJK
  loading when Droid fallback or local Noto is present but CUI's native discovery finds no face.
  The three previously failing creation routes now pass. This does not promise arbitrary installed
  fonts, every script or IME; verify the application's own text.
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
- **Remaining desktop backend verification.** The owned app handle now enables native wakes,
  live capture and frame-boundary close interception without a heartbeat. Windows x64 and an
  isolated Linux/X11 run exercise these paths; macOS, native Wayland and ARM64 execution still
  need their own evidence. The Linux/X11 fixture must map its window when testing changed restored
  bounds: CUI deliberately does not track them for a hidden window. Do not count cross-linking
  or a Windows run as execution on another backend.
- **Board tiles in the semantic tree.** A `BoardItem`'s children are recorded, but their rectangles
  come back empty on a surface, so neither a test nor `dotnet cui click` can aim at a tile by what it
  drew; the widget has to publish the rectangles it laid out.
- **macOS signing and notarization** for a distributed `.app`.
