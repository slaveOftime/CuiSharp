# What a binary costs

A CuiSharp app publishes as one NativeAOT executable. Every number is measured by
`tools/size-report.ps1` on one Windows machine (win-x64, stripped). Treat absolute values as
indicative, and do not attribute a difference across revisions to a single build switch.

```sh
pwsh tools/size-report.ps1 -All              # every shape, both widths
pwsh tools/size-report.ps1 -All -Csv .tmp/size.csv
```

## Current snapshot (RTL shaping, CUI `604c93f`)

Enabling CUI's `CUI_TEXT_SHAPING` in every native build adds Unicode bidi data and the Arabic
shaper to every app: the five shapes grew by 46–55 KB and the gallery to 3 559 936 B (+45 568 B),
which still fits the unchanged 3.40 MiB gallery ceiling. The shape ceilings moved with the feature
(see the history row); every app now shapes and orders right-to-left text and resolves
`Direction.Auto`, while Latin-only text keeps its earlier path. Measured on Windows x64, SDK
11.0.100; an on-demand benchmark run follows for the frame row.

**The gallery's headroom is now smaller than the compiler-version spread.** The same commit built
locally with MSVC 19.44 measured 3 567 104 B, 1 946 B over the ceiling, while CI (MSVC 19.52)
measures 3 559 936 B. The five shapes pass on both (local MIN 1 281 024, TABLE 1 312 256,
CHART 1 337 856, FORM 1 324 544, RICH 1 346 560 B), so the difference is native code generation,
not managed code or a regression. The ceiling was **not** raised: the released binary is the CI
one and meets it. Treat the gallery's room as spent — the next change that adds linked code must
reclaim space, and a size pass is worth doing before the next feature every app carries.

The 1.6.0-rc.1 snapshot measured all five shapes and the gallery with every ceiling unchanged. The
first direct-Ui build grew the gallery to 3 621 888 B; link maps showed larger page bodies and GC
information. Keeping generated widget bodies shared rather than inlining reduced it to 3 514 368 B
(107 520 B less), with 0 B/frame and the frame budget intact. No check, API or feature was removed
to meet the ceiling. The previous review analysis follows.

Re-measured after the review fixes on Windows x64 with SDK 11.0.100. The history keeps the
initial sync's measurements separately: these runs are not an isolated upstream comparison.
The review measurements pass all existing ceilings without raising them. The desktop widget
shape rows now include Phase 1 pre-stable runtime hardening on the same SDK and native pin.
The first owned-wake registry used `List<NativeAppWake>.Remove`, which rooted reference-type
equality machinery in every app: MIN measured 1 249 792 B. Changing only removal to explicit
reference identity and `RemoveAt` measured 1 233 408 B (16 384 B less). Identity is also the correct
registration semantics. All five shapes then passed their original ceilings; no budget was raised.

Each shape is the same frame (a column, a heading, a button, a line of text) plus one widget
family, so the difference between two rows is what that family costs. Budgets are round numbers a
few kilobytes above the measurement: room for a compiler or linker patch, none for a new component
quietly arriving in every app. The window lifecycle every app now carries (`CuiAppOptions.Closing`
and `Closed`) moved every ceiling by 5 000 B without changing the distance between the rows. The
semantic layer (`ui.HitRegion`, the role vocabulary, the operations registry) costs +512 B on MIN and
+1 024 B on CHART: two different increments, so it is not one uniform core cost — the core carries
the recording path, and the shape that draws more of the widgets it records pays a little more. On
the gallery, which draws every control the layer names, it is +30 720 B. The TABLE row carries the
largest single correction this table has needed: once it measured 1 246 208 B here against
1 218 048 B on the machine that wrote the original entry, and the other rows agree within a few
kilobytes once the pin is held fixed — whatever the table family links differently on this SDK
install, its ceiling is 1 275 000 B. The initial `604c93f` sync measured TABLE at 1 267 200 B,
added nothing to the AOT floor and added 11 776–13 312 B to every widget shape and 19 968 B to the gallery.
The increment is near-uniform across shapes that draw none of the new CUI 1.6 features (tab badges,
edge labels, fullscreen), which points at shared core code the pin changed — the software scroll-blit
fast path and its draw-data hints, the trace/graph additions — rather than at the new widgets
themselves; which commits account for it is a hypothesis until they are isolated, as the history row
below says. Those ceilings moved with the initial sync measurement; the review run keeps them.
`tools/budget-check.ps1 -SizeCsv` reads these ceilings, so the gate and the table cannot disagree.

| Shape | Budget | Shipped | What it adds |
|---|---|---|---|
| `hello` | budget 900 000 B | 870 912 B | the .NET AOT floor, no CuiSharp at all |
| `MIN` | budget 1 290 000 B | 1 283 584 B | the shared frame itself, with text shaping |
| `TABLE` | budget 1 325 000 B | 1 314 816 B | a table with eight rows |
| `CHART` | budget 1 345 000 B | 1 339 904 B | a line chart of 200 points (tightest row) |
| `FORM` | budget 1 335 000 B | 1 327 104 B | an inline edit, a checkbox and a slider |
| `RICH` | budget 1 355 000 B | 1 347 072 B | Markdown and a code block |
| gallery | budget 3.40 MiB | 3 559 936 B | all 33 pages ([PERFORMANCE.md](PERFORMANCE.md)) |
| `dotnet new cui-app`, published | 2 497 536 B | — | the scaffolded template, with text shaping |
| `dotnet new cui-mini`, published | 1 504 768 B | — | the file-based template, with text shaping |

Every pull request measures the floor and the gallery (`hello`, `MIN`, and the gallery's row);
every shape, with `-RequireAll` so a shape that stopped being measured fails instead of passing
quietly, is the on-demand `budget` job.

```sh
pwsh tools/size-report.ps1 -All -Widths shipped -Csv artifacts/size.csv
pwsh tools/budget-check.ps1 -SizeCsv artifacts/size.csv -RequireAll
```

## History

| Pin / release | MIN | CHART | Gallery | Ceilings moved | Cause |
|---|---|---|---|---|---|
| RTL shaping, `604c93f` | 1 283 584 | 1 339 904 | 3 559 936 | MIN 1 240 000→1 290 000, TABLE 1 275 000→1 325 000, CHART 1 295 000→1 345 000, FORM 1 280 000→1 335 000, RICH 1 305 000→1 355 000; gallery kept at 3.40 MiB | `CUI_TEXT_SHAPING` compiled in: Unicode 17 bidi data and the Arabic shaper linked into every app; +45 568 B gallery, +47 104–55 808 B shapes |
| 1.6.0-rc.1, `604c93f` | 1 234 432 | 1 291 264 | 3 514 368 | none | direct Ui, protected recording and lifetime checks; shared generated bodies recover the initial gallery-only inlining regression |
| Phase 1 pre-stable runtime hardening, `604c93f` | 1 233 408 | 1 290 752 | — | none | owned native app lifetime, wake/close handling and exception containment; +512 B MIN/CHART and +1 024 B TABLE/FORM/RICH versus the prior review snapshot |
| `604c93f` review verification | 1 232 896 | 1 290 240 | 3 535 360 | none | fullscreen composed-chrome fixes and cached tab badges, SDK 11.0.100; differences from the initial sync are not an isolated comparison |
| `604c93f` initial sync | 1 234 944 | 1 291 776 | 3 528 192 | MIN 1 230 000→1 240 000, TABLE 1 260 000→1 275 000, CHART 1 285 000→1 295 000, FORM 1 265 000→1 280 000, RICH 1 290 000→1 305 000 | a near-uniform +11 776–13 312 B on shapes that use none of the new widgets: shared core code across CUI 1.6 (scroll-blit fast path and hints, trace/graph additions, fullscreen); the exact linkage is a hypothesis until the commits are isolated |
| `bb7793b` | 1 222 656 | 1 279 488 | 3 508 224 | MIN 1 220 000→1 230 000, TABLE 1 250 000→1 260 000, CHART 1 280 000→1 285 000, FORM 1 260 000→1 265 000, RICH 1 285 000→1 290 000 | a uniform +8 192–9 216 B on shapes that use none of the new widgets: shared core code across the pin's 66 commits (renderer pool, wake/close APIs, regex, group rows, memory decode, clock rulers); the exact linkage is a hypothesis until the commits are isolated |
| `094e16c` | 1 213 952 | 1 270 784 | 3 487 744 | TABLE 1 245 000→1 250 000, MIN 1 215 000→1 220 000, CHART/FORM/RICH +5 000 | CUI table and click-on-press work; the exact linkage is a hypothesis until the commits are isolated |
| `0b8113f` | 1 210 368 | 1 267 712 | 3 491 840 | — | semantic recording, hit regions and the operations registry: a fixed cost in the core (+512 B MIN, +1 024 B CHART, +30 720 B gallery) |
| `cac9b7d` | 1 205 248 | 1 262 592 | 3 461 120 | +10 000 B every shape, CHART +15 000, gallery 3.30→3.40 MiB | CUI core, every app links it |
| `c245807` | 1 195 008 | 1 251 840 | 3 446 784 | CHART 1 250 000→1 255 000 | +4 096 B on every shape: CUI core |
| `6864776` | 1 185 792 | 1 242 624 | 3 372 544 | CHART 1 240 000→1 250 000 | +3 072 B on MIN and CHART alike: title-bar code in the core |
| `f9597a3` | 1 182 720 | 1 239 552 | 3 365 888 | — | baseline for the above |
| 0.5.0 | 1 181 184 | — | 3 211 264 | — | before system-font fallbacks |

Reading the table:

- **Every shape moves by the same bytes** when the cause is CUI's core — MIN and CHART grew
  identically three pins running. That equality is how the table attributes cost: a shape-specific
  increment would name the widget family, a uniform one names the core.
- **Template rows move by a few KB across SDK installs** on the same machine (gallery 6 656 B,
  CHART 1 536 B between two SDK 11 installs) — which is why ceilings leave room and the snapshot
  is re-measured per release rather than copied forward.
- **`UseSystemFontFallbacks()` is +154 624 B** on the gallery (see [PERFORMANCE.md](PERFORMANCE.md)).

## What the package ships

`build/CuiSharp.Size.targets` decides what a published binary contains. The switches apply to a
**self-contained AOT publish** and nothing else — that is the only build whose size is a product;
`dotnet run` keeps the headless channel and the framework's exception messages. The profile wants
`PublishAot` **and** a `RuntimeIdentifier`: the file-based app shape sets `PublishAot` for
`dotnet run` too, and compiling the channels out there would take the protocol away from the
shortest way of trying an app. The set also turns `DebuggerSupport` off.

| Property | Default | What it does |
|---|---|---|
| `CuiSharpSizeProfile` | `true` for an AOT publish | the diagnostic switches below, as a set |
| `CuiSharpHeadless` | `false` for an AOT publish, `true` otherwise | the protocol `dotnet cui` drives an app with |
| `CuiSharpLive` | `false` for an AOT publish, `true` otherwise | the live named-pipe channel; runtime opt-in still required |
| `CuiSharpVerboseErrors` | `false` | keeps framework exception messages and stack traces |

What the profile is worth, same app, same native library ("before" = the app as 0.3.1 published
it; `tools/size-report.ps1 -Widths before` measures only the switches):

| App | Before the profile | Shipped | Δ |
|---|---|---|---|
| minimal app | 1 498 112 B | 1 165 312 B | −22.2% |
| gallery, 29 pages | 3 167 232 B | 2 954 752 B | −6.7% |

What the ~300 KB saved mostly is: the headless channel (`System.IO`, `Console`, `Encoding`, and
the reflection an enum lexer reads — a switch only removes them when the trimmer knows the answer
at build time), plus `StackTraceSupport`/`UseSystemResourceKeys`, telemetry and hot-reload
metadata a shipped app never reads.

## What a feature costs

Difference from `MIN` on the shipped width:

| Added | Cost |
|---|---|
| a table with eight rows | +32 768 B (2.7%) |
| a line chart, 200 points | +57 344 B (4.7%) |
| an inline edit, a checkbox, a slider | +36 864 B (3.0%) |
| Markdown and a code block | +65 536 B (5.3%) |

A feature costs tens of kilobytes, not hundreds: an app that uses a table and a chart pays about
7% over one that does not.

## The native library

CUI compiles with `/Gy /Gw` and the ILC link runs `/OPT:REF /OPT:ICF`, so `cui.lib` is a catalogue
and the linker keeps only what the app reaches. Historical CUI 1.3.1 study:

| | Archive | Linked into MIN |
|---|---|---|
| Total | 1 372 KB, 58 translation units | 280 KB, 14 translation units (20%) |
| Largest | font blob 94, `cui_viz` 83, `cui_pickers` 56, `cui_emoji` 56, `cui_image` 49 | `cui_font_data` 94, `cui_text` 39, `cui_render_sw` 32, `cui_layout` 21, `cui_core` 14 |

So a second package linking only basic widgets would not have made a binary smaller: CUI 1.3 added
twenty components and ~5 000 lines of C, and the minimal app did not grow a byte, because nothing
calls them. The one place where a widget used to cost its neighbours: `LayoutScope.Dispose` once
called one `switch` naming all 39 `*_end` functions, rooting every container's translation unit.
The generator now takes the end function at the call site — worth **−24 064 B** on MIN and the
rule the rest of the binding already follows.

| Still open | Bytes | The deal |
|---|---|---|
| embedded fonts | 94 KB (8% of MIN) | `CUI_DEFAULT_FONTS=OFF` removes them and the Inter/Geist/Lucide glyphs; CUI then has no system-font fallback, so the app ships or loads its own faces. An app's decision (branding, licensing), not a tier. |

## Template rows

| Fact | Number |
|---|---|
| `cui-mini` grew in preview.3 drawing its own title bar (`Backdrop`, `TitleBarDragRegion`, `TitleBarButton`) | +16 384 B |
| embedded demo `.ico` in both templates | 34 494 B + a few KB of resource directory |
| `-n` moves the template rows (name and version live in the binary) | a few hundred bytes |
| `cui-mini`'s example is a `Mutation` (3 s delay + spinner), which brings the async machinery in | +178 176 B at 0.4.6 |
| the scaffolded app lost, same release, to simpler pages | −43 008 B |
| system-font fallbacks read through a memory mapping: idle disk app at 200% scaling, copied vs mapped | 76.8 vs 26.3 MiB private WS |

`dotnet cui` passes `-p:CuiSharpHeadless=true` to the builds it runs itself, and says so when a
**published** app has no channel — publishing one for a tool to inspect needs the same property.
For live-window attach, publish with `-p:CuiSharpLive=true`, then enable the listener at runtime
with `--live`, `CUISHARP_LIVE=1`, or `CuiAppOptions.LiveAttach`. Both IPC channels are excluded
from an ordinary AOT publish; merely not opening a listener does not let the trimmer remove them.

## The browser site

`dotnet publish samples/CuiSharp.Gallery -c Release -p:CuiTarget=netwasm -o artifacts/pages`
writes a directory that *is* the site, and `dotnet run tools/site-size.cs -- artifacts/pages` splits
it by what the bytes are for. This is the tree `0.6.0-preview.12` publishes: a wasm32 `cui.a` built
at `604c93f` with `tools/build-cui-wasm.ps1`, linked by NetWasm 0.18.0:

| Group | Files | Bytes | gzip -9 | What it is |
|---|---|---|---|---|
| module | 1 | 2 830 439 | 997 022 | the gallery, the .NET runtime and CUI, as one `.wasm` |
| fonts | 2 | 2 597 212 | 2 123 107 | the GB2312 Han face and a static emoji face |
| runtime | 15 | 308 406 | 82 962 | the JS the module is driven by |
| data | 5 | 104 304 | 8 263 | interop and deployment metadata |
| markup | 2 | 1 451 | 786 | the page shell |
| other | 2 | 8 685 | 3 882 | OFL licences |
| **total** | **27** | **5 850 497** | **3 216 022** | |

The module grew 554 595 B in this preview, and the SDK accounts for 504 201 B of it: 0.17.0 on the
same CUI builds a 2 326 238 B module and 0.18.0 builds 2 830 439 B, with `NetWasmTypeNames=None`
saving none of the difference — the runtime itself is bigger.

Two things are worth knowing before optimising. The fonts are **44 % of the tree and 66 % of the
compressed transfer**, which looks like waste and is not: `tools/subset-browser-font.py` already
reduced Noto Sans CJK SC to the GB2312 set and instantiated the emoji face at one weight, so the
bytes left are the characters themselves. Halving them means dropping Chinese text or loading the
face on demand — a product decision, not a build setting. CFF outlines also compress badly, which
is why the fonts' gzip barely moves. The module compresses to 35 % of its size, so a host that
serves it gzipped delivers about 1 MB of it.

For comparison, the gallery as a desktop executable at this same pin is **one file of 3 535 360 B**
— the browser build trades a single static binary for a 27-file tree that is bigger on disk and
smaller on the wire than the executable, and needs no runtime on the machine.

## Reproducing

`tools/size-report.ps1` publishes `tools/size-matrix.cs` and prints the desktop tables above; the
file-based app imports `build/CuiSharp.Size.targets` through the repository's
`Directory.Build.targets` rather than restating the switches, and needs `native/cui.lib` already
built (`pwsh native/build-native.ps1`) — it does not rebuild it. The archive breakdowns come from a
link map: publish with `-p:IlcGenerateMapFile=true` and read
`obj/Release/net10.0/<rid>/native/<assembly>.map.xml` for the managed side (for a file-based app,
the intermediate `obj` is under `%TEMP%/dotnet/runfile/`), or add
`<LinkerArg Include="/MAP:$(MSBuildProjectDirectory)\aot.map" />` and read the `cui:*` objects
for the native side.

The browser tables come from two tools of their own: `dotnet run tools/site-size.cs --
artifacts/pages` splits that tree by group with a gzip column, and `python tools/browser-perf.py
artifacts/pages --page N` measures its frames in headless Chrome ([PERFORMANCE.md](PERFORMANCE.md)
explains what those numbers do and do not mean). Both take the directory a `-p:CuiTarget=netwasm`
publish wrote.
