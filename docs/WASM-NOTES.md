# WASM investigation — running notes (`investigate/wasm-github-pages`)

Goal: serve the **real C# gallery** in a browser on GitHub Pages. This is an investigation log,
not settled product documentation.

## Current verdict

**The managed-to-native bridge is not the blocker.** A stock .NET browser app calls CUI directly
through the SDK-generated `LibraryImport("cui")` P/Invoke table when `cui.a` is a
`NativeFileReference`. The filename matters: the SDK derives the P/Invoke module name from the
archive basename; `libcui.a` registers `libcui` and fails to resolve imports named `cui`. There is no
`cui_sym` or delegate bridge. The canvas host uses one synchronous JS import for presentation, not
for CUI calls.

**The actual AOT blocker is `LayoutScope`/`OpenScope`.** Their disposal stores a function pointer to
a generated `LibraryImport` method and calls it indirectly. Under the browser AOT runtime that
pointer is null; the simple `Column` scope traps on disposal, after its widgets already drew. The
same simple scope works under the interpreter. A one-end-function `[UnmanagedCallersOnly]` thunk
prototype fixed it in .NET 10 AOT, with no CUI or application changes. A generated per-end thunk
looks like the smallest route that preserves the existing per-scope linker reachability rule; it
still needs a full validation before adoption.

## What is verified

- **CUI builds from pristine C sources.** `tools/build-cui-wasm.ps1` selects the Emscripten pack
  paired with the target SDK. With .NET 10.0.403 / Emscripten 3.1.56 it compiles 54 C sources into
  a software-only `artifacts/wasm/cui.a` of 1,450,548 bytes, with function/data sections for linker
  dead stripping. The GL renderer, desktop app layer, and dialogs are omitted. No `native/CUI`
  edits or custom libc are needed.
- **Direct P/Invoke and optimized .NET 10 work.** `NativeFileReference(artifacts/wasm/cui.a)`
  registers module `cui`; the full browser sample's publish table contains 318 CUI imports under
  that name. Naming the archive `libcui.a` instead registers `libcui` and fails at the first call
  with `ManagedError: cui`.
  Compiling the archive with the Emscripten 6 pack and linking it with the .NET 10 / Emscripten 3
  pack also failed in `wasm-opt` (`Unknown option --enable-bulk-memory-opt`); the matching 3.1.56
  archive publishes with Release `-Oz` and runs in Chrome.
- **The full gallery and browser host run under the interpreter.**
  `samples/CuiSharp.Gallery` (its browser target) links the real gallery and presents it to a
  canvas. A separate all-pages loop reported `GALLERY-28-PAGES-OK faults=0` with the .NET 10.0.403 optimized
  build. Headless Chrome screenshots show the rendered Overview and Buttons pages; a click changes
  the selected page, and an input smoke types `Browser Input` into the gallery's Full name field.
  The checked-in `tools/test-browser-smoke.py` exercises this against the published output.
- **AOT direct calls work; AOT scope disposal does not.** In Chrome, no-scope `Heading`, `Text`,
  `Button`, and the `CuiSurface` lifecycle worked under AOT. The same test inside
  `using (ui.Column(...))` threw `RuntimeError: null function` exactly on scope disposal, in both
  .NET 10 and .NET 11. `Ui.Scopes.cs` stores `delegate*<nint, void>` and calls it in `Dispose()`;
  generated wrappers pass `&Native.<End>`, an address of a `LibraryImport` method.
- **A targeted fix prototype worked.** Replacing the stored import-stub address with an
  `[UnmanagedCallersOnly(CallConvCdecl)]` thunk that directly calls `Native.BoxEnd` let the same
  `.NET 10` AOT `Column` test draw and dispose. The prototype was reverted after the experiment.
  Next implement thunks in `tools/bindgen.cs`, one per native scope-ending function, and test every
  generated scope. Do not replace this with one switch that names every end function unless the
  size cost is measured and accepted: that would undermine the existing reachability design.

The earlier conclusion that direct P/Invoke resolution was broken, and the committed `cui_sym`
bridge probe, were false conclusions from an incomplete probe. They are superseded here; the bridge
artifacts have been removed from `docs/wasm-probe/` and replaced with the direct-call reproduction.

## Size and dependency evidence

An earlier standalone **non-AOT** .NET 11 browser app using the current 29-page gallery,
`CuiSharp`, invariant culture/timezone, the size profile, the software-only CUI archive, and Release
`-Oz` produced:

| Measure | Bytes |
|---|---:|
| `_framework` raw `.wasm` assets, combined | 3,535,676 |
| `_framework` `.gz` assets, combined | 1,659,118 |
| `_framework` `.br` sidecars, combined | 1,379,758 |
| largest compressed item, `dotnet.native.wasm.gz` | 956,821 |

These include the .NET runtime, CUI, CuiSharp, and the managed gallery, not a component host framework. A no-CUI
browser baseline built with the same SDK had a 1,220,836-byte `dotnet.native.wasm`; the gallery
build's native module was 2,070,463 bytes. This gives an initial, measurable native-link delta of
about 850 KB raw. An Emscripten link with `--print-gc-sections` reported 167 unused CUI code/data
sections removed for this gallery. That confirms dead stripping works, but the counts are sections,
not functions.

The current `samples/CuiSharp.Gallery` WebAssembly (`wasm`) target, published for `net11.0` with the matching
.NET 11 SDK / Emscripten 6.0.2 workload, `PublishTrimmed`, and `-Oz`, produced:

| Measure | Bytes |
|---|---:|
| `_framework` raw `.wasm` assets, combined | 3,761,667 |
| `_framework` `.gz` sidecars, combined | 1,756,486 |
| `_framework` `.br` sidecars, combined | 1,454,392 |
| largest framework gzip asset, `dotnet.native.<fingerprint>.wasm.gz` | 1,015,248 |
| on-demand Simplified Chinese fallback `.otf` | 1,820,048 |
| on-demand emoji text fallback `.ttf` | 777,164 |
| Pages tree after dropping sidecars (with `.nojekyll`) | 6,862,768 |

The fonts add to the deploy tree, not to the default startup payload. The Chinese font is
warmed when a CUI text field takes focus or on Chinese text entry; the outline emoji font is fetched
on emoji entry or when a picker renders. The earlier .NET 10 Pages tree without either fallback was
3,973,466 bytes.

The checked-in Pages workflow builds this tree, strips the redundant compression sidecars, and runs
`tools/test-browser-smoke.py` against the exact deploy tree before upload. The smoke verifies
non-background canvas pixels and exercises pointer focus, Ctrl+A, and text insertion into the real
Full name field. It checks that the browser's textarea follows CUI's caret, that soft-keyboard
Backspace and Enter reach CUI, that composition commits once and paints Chinese glyphs, that typed
emoji paint in a regular input, and that the picker shows color emoji.
The site is live at <https://slaveoftime.github.io/CuiSharp/>, republished by
`release.yml` once a release is published, and never by a merge to `main`; the served `index.html`,
`cui-app.mjs`, `cui-browser.mjs`, `cui-page.mjs`, `site.css` and fingerprinted
`_framework/*.wasm` all answer 200.

For comparison only, the full-gallery **AOT** publish emitted 3,142,651 bytes of `.gz` assets and
2,300,270 bytes of `.br` assets. It is not a valid candidate bundle yet: scope disposal crashes at
runtime. AOT also increases transfer size substantially here, so the first Pages candidate should
use the interpreter. Revisit AOT only if end-to-end browser measurements show a real frame-time or
startup problem that is worth roughly doubling the compressed payload.

GitHub Pages was checked against an existing CUI `.wasm` asset with
`curl -I -H 'Accept-Encoding: br, gzip'`: GitHub returned `Content-Type: application/wasm` and
`Content-Encoding: gzip`. The .NET resource manifest requests the plain `.wasm` names, not `.wasm.gz`
or `.wasm.br`; Pages therefore supplies its own compression. For the deployed artifact, remove the
SDK's redundant `.gz`/`.br` sidecars after publish (saves stored/uploaded artifact bytes, not the
edge-compressed transfer) and smoke-test the deployed headers and app.

`src/CuiSharp` uses `System.Linq` only in `InputResult.ToString()` and `TextFieldPool.Clear()` for
this path. Those uses were removed; the later bundle no longer contains `System.Linq.wasm` (about
5 KB compressed in the earlier output). The C# browser app is `Microsoft.NET.Sdk.WebAssembly`
(`wasmbrowser`), not a component host framework, and needs no third-party JS or managed package for the frame host.
This is the right starting point for a small bundle.

### Browser frame cost

An earlier .NET 11 RC3 interpreter probe measured only C# and software rasterization at 1240x820,
with one reused buffer, 8 warm-up frames and 80 measured frames per sample. Each sample included
`BeginFrame` → draw the real gallery page → `EndFrame` → software `Render`:

| Gallery page | `Incremental=false` mean / p95 | `Incremental=true` mean / p95 |
|---|---:|---:|
| Overview | 9.35 / 12.50 ms | 1.71 / 2.50 ms |
| More charts (index 23, page 24 of 28) | 12.11 / 16.80 ms | 3.95 / 6.00 ms |

Those isolated numbers showed damage tracking is the first performance lever, not AOT or a GPU
rewrite. The actual .NET 10 browser host now measures `CuiBrowserHost.Frame` synchronously, including
managed/CUI work, software render, the JS import, and canvas `putImageData`; rAF intervals are
reported separately. In headless Chrome at a 1240x820 window, 180-frame windows after warm-up
measured:

| Page | steady frame mean | frame p95 | rAF interval p50 / p95 |
|---|---:|---:|---:|
| Overview | 0.76–1.04 ms | 2.0–2.7 ms | 16.7 / 16.7–16.8 ms |
| More charts (index 23) | 1.24–2.92 ms | 2.2–5.7 ms | 16.7 / 16.7–16.8 ms |

### WebGL2 rendering

The browser host now defaults to a WebGL2 renderer: `CuiSurface.CreateGpu` hands the surface's
`cui_draw_data` to a JS port of CUI's own WebGL2 renderer (`web/site/js/gl.js`), with CUI's font
atlas and image textures uploaded through `[UnmanagedCallersOnly]` thunks into
`textures.create/update/destroy` in the shared `cui-page.mjs` — the same arrangement as CUI's
`web_host.c`. Under
headless Chrome's SwiftShader (`--disable-gpu`) at 1240x820, 180-frame windows measured:

| Page | GPU mean | GPU p95 | software mean | software p95 |
|---|---:|---:|---:|---:|
| Overview | 1.49 ms | 2.70 ms | 1.43 ms | 2.50 ms |
| More charts (index 23) | 1.26 ms | 1.80 ms | 1.81 ms | 4.70 ms |

Already at parity or better on an emulated GPU; the chart-heavy page gains the most because the
shader does the shadow blur the software renderer spends CPU on. WebGPU was evaluated and rejected
for now: headless Chrome reports no adapter even without `--disable-gpu`, so the CI smoke test
could not exercise it, and CUI upstream ships no WebGPU renderer to lean on. The JS interface
(`presentGpu(dd, w, h)`) is renderer-agnostic if that changes. Two wasm32 struct facts the JS side
must keep respecting: pointers are 4 bytes (`cui_draw_data` is 40 bytes, `cui_draw_cmd` 28), and
`cui_texture_format` is `R8=1, RGBA8=4`.

The first window was slower while the interpreter and page warmed up (up to 3.9 ms p95 on Overview
and 5.5 ms p95 on More charts). The measured rAF intervals remained at 60 Hz. Add `?perf=1` to
report timings; the normal page emits no per-frame logs.

## A second host: NetWasm

[NetWasm](https://github.com/zion-sati/netwasm) compiles C# to wasm with its own compiler, CoreLib
and GC, and links Emscripten static archives through `<NativeLibrary NetWasmLibraryName=…>`. The
gallery needs no source change for it, and both pages of it are verified (0.17.0, net10.0-netwasm):

- **The library compiles as it is.** `src/CuiSharp` needs no `netwasm` target; a
  `net10.0-netwasm` project referencing it links the net10.0 build's IL into the module.
- **`cui.a` links unchanged**, including `src/CuiSharp/Browser/Native/browser_platform.c`'s caret
  adapter, and the software and WebGL2 paths both draw. `samples/CuiSharp.Gallery` publishes this
  target with `-p:CuiTarget=netwasm`; its README has the commands and the numbers.
- **The boundary is views, not pointers.** NetWasm lends JavaScript a `Span<byte>` as a typed array
  for the call, so the framebuffer and the GL frame's vertices, indices and commands cross as views
  where the .NET WebAssembly host passes addresses into a heap JS indexes.
- **Sizes.** One module (`2,269,925 B` raw, `757,543 B` brotli-11) instead of six `.wasm` files plus
  three JS; publish tree 5.3 MB against 13.2 MB, both including the same 2.6 MB of fallback fonts.
- **Frames.** On page 23 at 1254x800, `host.Frame` p50 0.60 ms / p95 2.8 ms on WebGL2 and
  0.70 / 4.6 ms on software, against 1.4–1.7 / 4.4–5.0 ms and 1.2–1.4 / 6.1–10.7 ms for the Mono
  build.
- **Dev loop.** `dotnet watch --no-hot-reload run`: plain `dotnet watch` waits forever for a
  hot-reload pipe the in-MSBuild dev server never connects to, and `dotnet run` plus a separate
  `dotnet watch build` fails on Windows because the running server holds the `.wasm` open
  (`NWSDK026`), which then surfaces in the page as `raw artifact integrity check failed`.

## Implementation state and remaining work

### Done and verified locally

- Direct `LibraryImport("cui")` with a correctly named `cui.a`; no symbol bridge.
- `nuint` native-width bindings for `size_t`, `uintptr_t`, and `cui_texture`; public `ulong`
  texture/offset APIs convert at the boundary.
- A clean .NET 10.0.403 / Emscripten 3.1.56 software-only archive build. Cross-linking an archive
  from the .NET 11 Emscripten 6 pack into the .NET 10 pack caused the `wasm-opt` feature-option
  error; using the matching workload pack resolves it. `-O0` is not required.
- `samples/CuiSharp.Gallery` (`wasm` target): real gallery sources, interpreter, `CuiSurface.Incremental`,
  one pinned RGBA framebuffer, one no-copy `ImageData` view, dirty-rectangle `putImageData`, rAF,
  and pointer/wheel/keyboard/text/paste/focus/resize input.
- The browser IME adapter in `src/CuiSharp/Browser/Native/browser_platform.c` keeps CUI's by-value
  `cui_rect` out of Mono reverse P/Invoke (which trapped in both Debug and trimmed Release). It
  forwards just three scalar coordinates. Emoji use browser fonts; CUI's layout and atlas still own
  ordinary text.
- `tools/test-browser-smoke.py` runs on the dev server or the actual deploy tree. Both renderers
  passed in headless Chrome on .NET 11. This verifies proxy geometry and browser composition
  events, not the OS-native candidate panel itself.
- End-to-end headless Chrome measurements include `CuiBrowserHost.Frame` and the canvas update. The
  Overview and More charts pages stayed under 5.7 ms p95 after warm-up, with rAF p95 around 16.8 ms.
- `.github/workflows/pages.yml` builds on Windows with the matching .NET 11 workload, strips
  sidecars, smoke-tests the deploy tree, uploads the Pages artifact, and deploys on a tag ref. The
  `pages` job in `release.yml` calls it after the packages reach nuget.org, so the site a visitor
  sees is the version that shipped.

### Remaining

1. Inspect the deployed app's real `_framework/*.wasm` response headers and browser console; only an
   existing CUI Pages asset has been checked for edge compression so far.
2. Keep the interpreter as the shipped configuration. AOT is optional: its scope-end function
   pointer still traps. If later profiling justifies AOT's larger payload, generate and test one
   Cdecl `[UnmanagedCallersOnly]` thunk per generated scope end and cover the hand-written callers
   in `Ui.DataGrid.cs` and `Ui.Overlays.cs` too.
3. Review gallery features that imply local files, native file pickers, or external windows. The
   browser host deliberately does not claim those desktop capabilities.

The Pages build script currently targets a Windows x64 runner so it uses the workload's own
Emscripten, Binaryen, Node, and Python pack versions. `native/CUI` remains untouched.
