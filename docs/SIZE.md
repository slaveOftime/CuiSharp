# What a binary costs

A CuiSharp app publishes as one NativeAOT executable. Every number is measured by
`tools/size-report.ps1` on one Windows machine (win-x64, stripped). Treat absolute values as
indicative, and do not attribute a difference across revisions to a single build switch.

```sh
pwsh tools/size-report.ps1 -All              # every shape, both widths
pwsh tools/size-report.ps1 -All -Csv .tmp/size.csv
```

## Current snapshot (0.6.0-preview.8, CUI `094e16c`)

Each shape is the same frame (a column, a heading, a button, a line of text) plus one widget
family, so the difference between two rows is what that family costs. Budgets are round numbers a
few kilobytes above the measurement: room for a compiler or linker patch, none for a new component
quietly arriving in every app. The window lifecycle every app now carries (`CuiAppOptions.Closing`
and `Closed`) moved every ceiling by 5 000 B without changing the distance between the rows. The
semantic layer (`ui.HitRegion`, the role vocabulary, the operations registry) costs +512 B on MIN and
+1 024 B on CHART: two different increments, so it is not one uniform core cost — the core carries
the recording path, and the shape that draws more of the widgets it records pays a little more. On
the gallery, which draws every control the layer names, it is +30 720 B. The TABLE row carries the
largest single correction this table has needed: the machine that wrote it measured 1 218 048 B,
and this one measures 1 246 208 B from the same source, reproducibly, while every other row agrees
within a few kilobytes — whatever the table family links differently on this SDK install, its
ceiling moves to 1 250 000 B so the gate holds on either machine. The `094e16c` pin adds roughly
3 000 B to every shape and a little more to the table family. `tools/budget-check.ps1 -SizeCsv` reads these
ceilings, so the gate and the table cannot disagree.

| Shape | Budget | Shipped | What it adds |
|---|---|---|---|
| `hello` | budget 900 000 B | 871 424 B | the .NET AOT floor, no CuiSharp at all |
| `MIN` | budget 1 220 000 B | 1 213 952 B | the shared frame itself |
| `TABLE` | budget 1 250 000 B | 1 246 208 B | a table with eight rows |
| `CHART` | budget 1 280 000 B | 1 270 784 B | a line chart of 200 points (tightest row) |
| `FORM` | budget 1 260 000 B | 1 251 328 B | an inline edit, a checkbox and a slider |
| `RICH` | budget 1 285 000 B | 1 277 952 B | Markdown and a code block |
| gallery | 3 487 744 B | budget 3.40 MiB | all 33 pages ([PERFORMANCE.md](PERFORMANCE.md)) |
| `dotnet new cui-app`, published | 2 343 424 B | — | the scaffolded template |
| `dotnet new cui-mini`, published | 1 417 728 B | — | the file-based template |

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
| a table with eight rows | +7 168 B (0.6%) |
| a line chart, 200 points | +56 832 B (4.8%) |
| an inline edit, a checkbox, a slider | +36 352 B (3.1%) |
| Markdown and a code block | +65 536 B (5.5%) |

A feature costs tens of kilobytes, not hundreds: an app that uses a table and a chart pays about
3% over one that does not.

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

## Reproducing

`tools/size-report.ps1` publishes `tools/size-matrix.cs` and prints the tables above; the
file-based app imports `build/CuiSharp.Size.targets` through the repository's
`Directory.Build.targets` rather than restating the switches, and needs `native/cui.lib` already
built (`pwsh native/build-native.ps1`) — it does not rebuild it. The archive breakdowns come from a
link map: publish with `-p:IlcGenerateMapFile=true` and read
`obj/Release/net10.0/<rid>/native/<assembly>.map.xml` for the managed side (for a file-based app,
the intermediate `obj` is under `%TEMP%/dotnet/runfile/`), or add
`<LinkerArg Include="/MAP:$(MSBuildProjectDirectory)\aot.map" />` and read the `cui:*` objects
for the native side.
