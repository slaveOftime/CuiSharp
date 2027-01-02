# Performance

Historical measurements use a Windows 11 x64 reference machine with .NET SDK 11.0.100-rc.3.
The preview.12 review verification below uses SDK 11.0.100 on the review host and is recorded
separately, not treated as an isolated comparison with that reference machine.
Re-measure before quoting; treat absolute values as indicative and trust the shape of the curves.

```sh
dotnet run -c Release --project src/CuiSharp.Benchmarks     # BenchmarkDotNet suites
dotnet run -c Release --project src/CuiSharp.Benchmarks -- --scale    # 1k..1M points, one shot
dotnet run -c Release --project src/CuiSharp.Benchmarks -- --fps 900  # live-chart frame times
dotnet run tools/page-costs.cs                              # every gallery page, 3 s each
dotnet run tools/startup-report.cs                           # first frame, per version
python tools/browser-perf.py artifacts/pages --page 8         # the browser build, in headless Chrome
```

Benchmark runs are manual — Actions → CI → Run workflow → **benchmarks** (all suites) or
**budget** (frame-time only). Pushes and pull requests run neither:

```sh
gh workflow run ci.yml -f benchmarks=true
gh workflow run ci.yml -f budget=true
```

## Today

The rows with a budget are what `tools/budget-check.ps1` enforces: the size checks run on every
pull request, the frame check on demand (a shared runner measured 1.69 ms where the reference
machine measures 0.82–0.95 ms, so the gate is the script run on the machine the budget came from).
On demand the script reports and warns instead of failing. The same script checks the app shapes
in [SIZE.md](SIZE.md): the floor on every pull request, every shape in the on-demand job.

| Metric | Measured | Enforced by |
|---|---|---|
| Gallery frame, real-time chart, 1280x720, software raster | **0.95 ms** mean (p50 0.78, p95 1.23, p99 1.70) | budget 1.00 ms, `--fps 900` |
| Build only (a GPU would rasterize) | 0.07 ms | same run |
| Managed allocation per frame | **0 B** | `FrameLifecycleTests`, `NewComponentTests` |
| Gallery AOT executable, win-x64 | **3 559 424 B** | budget 3.40 MiB |
| A million virtual list rows | ~12 µs | `--scale` |
| A million chart points, undecimated | 45.9 ms | why decimation exists |
| A million chart points, decimated to 800 | 0.018 ms | same |
| Idle window CPU | 0 % | CUI sleeps between frames |

## History

One row per measurement, newest first. Δ is the gallery executable against the next older row.

The review verification (`--fps 900`, SDK 11.0.100) measured 0.97 ms mean, p50 0.83,
p95 1.26, p99 1.32, 0.07 ms build-only and **0 B/frame**. The local 1.00 ms frame gate passes;
the historical reference-machine frame row above is unchanged.

| When | CUI | Gallery exe | Δ | Frame mean | Note |
|---|---|---|---|---|---|
| RTL text shaping | `604c93f` | 3 559 424 B | +45 056 B | — | `CUI_TEXT_SHAPING` compiled in; the gallery stays under the unchanged 3.40 MiB ceiling, 0 B/frame in a local run; the frame was not re-measured on the reference machine |
| 1.6.0-rc.1 final verification | `604c93f` | 3 514 368 B | −20 992 B | 0.96 ms | SDK 11.0.100; shared generated widget bodies, unchanged size/frame ceilings, 0 B/frame; an intermediate direct-Ui build was over budget and was fixed rather than raising it |
| 0.6.0-preview.12 review verification | `604c93f` | 3 535 360 B | +7 168 B | 0.97 ms | fullscreen composed-chrome fixes and cached gallery tab badges; SDK 11.0.100, not an isolated comparison with the initial sync measurement; existing ceilings unchanged |
| 0.6.0-preview.12 initial sync | `604c93f` | 3 528 192 B | +19 968 B | — | fullscreen windows, tab badges, graph edge labels and styles, day-first dates and trace/flame hover readouts; the frame was not re-measured on the reference machine |
| 0.6.0-preview.11 | `bb7793b` | 3 508 224 B | +20 480 B | — | group rows, image-from-memory decode and clock rulers; the frame was not re-measured on the reference machine |
| 0.6.0-preview.8 | `094e16c` | 3 487 744 B | −4 608 B | — | CUI table and click-on-press work; the frame was not re-measured on the reference machine |
| 0.6.0-preview.7 | `0b8113f` | 3 492 352 B | +31 232 B | — | semantic recording, hit regions and the operations registry; the gallery pays +30 720 B |
| 0.6.0-preview.6 | `cac9b7d` | 3 461 120 B | +14 336 B | 0.95 ms | 33 pages (Boards +69 632 B); ceiling to 3.40 MiB |
| preview | `8c8ff45` | 3 377 152 B | +4 608 B | — | 32 pages: board, backdrop, focus and title-bar surface together |
| — | `6864776` | 3 372 544 B | +6 656 B | 0.97 ms | native title-bar code in CUI's core, every app links it |
| 0.5.0 | `f9597a3` | 3 365 888 B | +154 624 B | 0.92 ms | `UseSystemFontFallbacks()` is the whole increment; 3 211 264 B without it |
| 0.4.2 | CUI 1.4 | 2 954 752 B | +36 352 B | 0.82 ms | mostly the app's own 34 494 B `.ico` (from 0.4.1) |
| — | CUI 1.4 | 2 918 400 B | +39 424 B | — | the five instruments |
| 0.3.x | CUI 1.3 | 2 579 456 B | +438 272 B | — | twenty upstream components, ~5 000 lines of C; frame time did not move |
| — | pre-1.3 | 2 141 184 B | — | — | before the CUI 1.3 component wave |

Reading the table:

- **Frame mean stays flat while the binary grows** (2.1 → 3.4 MB): a page draws only the widgets
  on it, and `/OPT:REF` drops the ones an app never calls. Growth tracks what every app links —
  CUI's core — not what the gallery shows.
- **The 0.4.0 profile win was one-time** (−288 768 B): the headless channel and the framework
  diagnostics a shipped app never reads, compiled out of a self-contained publish.
- **`UseSystemFontFallbacks()` costs 154 624 B** — the candidate face lists, the mapped-file probe
  and its pixel comparison; the ceiling moved 3.30 → 3.40 MiB for it plus the title-bar work.
- The frame ceiling moved 0.90 → 1.00 ms in the post-1.4.0 era; isolated `main`-worktree runs
  measured 0.82, 0.84, 0.82 ms against that sync's 0.94 ms three times — recorded, not explained,
  because one run cannot separate a cost from the tail moving.
- Ceilings are round numbers ~3% above the measurement, so a compiler or linker patch still fits
  and a new component quietly arriving in every app still fails the gate.

## Startup

`tools/startup-report.cs` publishes the smallest CUI window (480x320, a heading and a line of
text) for a package or for this checkout, then times process start to the beginning of the second
draw callback. CUI presents a frame after the callback returns, so the second callback begins once
the first frame has been handed to the OS and the rest of its pacing period has elapsed (at most
one 120 Hz period). Two runs of each executable are discarded, because a fresh binary pays the file
cache and the antivirus scan once. The rows are then interleaved, and the table quotes the median
of nine runs.

The app pins `Renderer = Renderer.Software`, as `samples/file.cs` does. With `Auto`, CUI brings up
OpenGL before the first frame; on the reference machine the NVIDIA driver's first use costs about
190 ms, more than either presentation path, so it would hide what the table measures. An opaque
app that does not need GPU rasterization should pin `Renderer.Software` when startup matters: its
first frame then lands at the 45 ms row above instead of after the GL driver is ready.

| Build | CUI | First frame | vs 0.5.1 |
|---|---|---:|---:|
| 0.5.1 | `6864776` | 45.6 ms | — |
| 0.6.0-preview.5 | `cac9b7d` | 336.1 ms | +290.5 ms |
| 0.6.0-preview.6, opaque default | `8104b88` | 45.4 ms | −0.2 ms |
| 0.6.0-preview.6, `RuntimeBackdropSwitching` | `8104b88` | 143.9 ms | +98.3 ms |

preview.5 made software-rendered windows compose through a hardware D3D11 device, and creating
that device is most of the +290 ms. WARP drops the composed path to 143.9 ms; the opaque default
does not compose at all and is back at the 0.5.1 number. A window that opts into runtime backdrop
switching, or that draws a material, takes the composed path and pays about 98 ms over the default.
Almost all of that is the first `D3D11CreateDevice` (~100 ms with WARP on the reference machine);
the swap chain, target, visual and commit together take ~3 ms. The hardware device is ~320 ms, so
WARP-first is the cheaper path, not merely the smaller one.

```sh
dotnet run tools/startup-report.cs
dotnet run tools/startup-report.cs -- -Version 0.5.1,local -Runs 15 -Csv artifacts/startup.csv
```

## Gallery, page by page

`tools/page-costs.cs` walks every page in one headless process: click, prove the heading, park
the pointer, then *dwell* — three seconds of real drawing through the silent `pulse` command, so
the measurement never pays for serialising the tree. Historical run: 29-page gallery, light theme,
reference machine. The three pages added since have steady-state allocation tested by
`GalleryPageTests` instead. `ms/frame` includes the protocol round trips, so it is an upper bound
of the page's own frame.

| Page | ms/frame | cpu ms | ws MB | priv MB |
|---|---|---|---|---|
| Overview | 0.09 | 3 219 | 56.3 | 38.9 |
| Buttons | 0.10 | 2 922 | 57.0 | 39.3 |
| Inputs | 0.08 | 2 984 | 57.7 | 39.7 |
| Selection | 0.11 | 2 984 | 54.4 | 36.4 |
| Navigation | 0.07 | 2 969 | 55.0 | 37.0 |
| Overlays | 0.07 | 3 016 | 55.2 | 37.0 |
| Feedback | 0.11 | 2 969 | 55.5 | 37.0 |
| Data display | 0.14 | 2 969 | 57.2 | 38.4 |
| Charts | 0.08 | 2 938 | 57.6 | 38.4 |
| Studio | 0.12 | 2 953 | 58.3 | 39.0 |
| Tools | 0.12 | 3 000 | 78.3 | 60.1 |
| Developer tools | 0.21 | 3 078 | 79.3 | 59.2 |
| More developer tools | 0.21 | 3 062 | 79.8 | 59.2 |
| Actions | 0.12 | 2 984 | 80.0 | 59.2 |
| Smart inputs | 0.10 | 2 969 | 80.1 | 59.2 |
| Pickers | 0.12 | 2 953 | 80.2 | 59.2 |
| Capture | 0.12 | 3 000 | 81.2 | 60.2 |
| Disclosure | 0.17 | 2 984 | 81.1 | 59.7 |
| Reader | 0.29 | 2 984 | 81.1 | 59.7 |
| Data grid | 0.18 | 2 984 | 81.7 | 60.1 |
| Code | 0.17 | 2 906 | 82.1 | 60.8 |
| Social and media | 0.21 | 2 906 | 86.1 | 64.7 |
| Planning | 0.19 | 3 062 | 81.9 | 60.8 |
| **More charts** | **0.85** | 3 062 | 82.4 | 61.5 |
| Motion | 0.15 | 2 984 | 82.6 | 61.6 |
| AI | 0.22 | 2 969 | 82.9 | 61.6 |
| Audio | 0.13 | 2 969 | 82.9 | 61.6 |
| Files | 0.13 | 2 859 | 83.1 | 62.5 |

| Reading | Number |
|---|---|
| Cheapest page (Navigation, Overlays) | 0.07 ms — buttons and labels |
| Most expensive page (More charts: 15 charts, 168-cell heatmap, sankey) | 0.85 ms — 7 fits in a 60 fps frame |
| cpu column | flat ~3 000 ms per 3 s dwell by construction; a signal only if a page cannot keep a core fed |
| ws/priv growth across the walk | one-time native state: +21 MB colour-emoji font at Tools, +4 MB scene textures at Social and media (freed on the way out) |
| Second walk of the same pages | +2.6 MB total — nothing accumulates |
| Managed heap across two walks | 6.9–18.6 MB, no trend (gen0 sawtooth); frame allocation is pinned at 0 B by tests, which is the number worth a column |
| The +21 MB at Tools | `seguiemj.ttf` (12.3 MB on disk, outlines kept whole, +7.1 MB COLR); first emoji anywhere loads it; a new pixel size adds an atlas (1 MB ≤40 px, 4 MB above) |

```sh
dotnet run tools/page-costs.cs                      # the whole walk, 3 s per page
dotnet run tools/page-costs.cs -- -Each 5 -Csv .tmp/page-costs.csv
```

## In a browser

`dotnet publish samples/CuiSharp.Gallery -c Release -p:CuiTarget=netwasm -o artifacts/pages` then
`python tools/browser-perf.py artifacts/pages --page N` measures the same gallery running as
WebAssembly in headless Chrome. The page reports a `BROWSER-FRAME-PERF` line every 180 frames —
the time its animation frame spent building and presenting, and the interval between animation
frames — and the tool prints the median of the reports it keeps. `--page` opens a gallery page by
index (the site opens on 0, Overview).

The first 180 frames are warm-up: the module has just started and the raster path is cold, and on
this machine that first report reads up to twice the settled cost (0.55 ms against 0.45 ms for
Overview). The tool therefore discards one report by default and keeps three. With that, repeats agree
within about 0.05 ms on the mean and 0.2 ms on p95 — a repeated Charts/2d run read 0.59 and
0.60 ms mean, a repeated Data grid/2d run 0.60 and 0.55 — where including the warm-up report made
two runs of one page differ by 0.3 ms and said more about when that report landed than about the
page.

| Page | Renderer | Mean | p50 | p95 | rAF p50 |
|---|---|---|---|---|---|
| Overview | webgl2 (SwiftShader) | 0.99 ms | 1.00 ms | 1.20 ms | 16.7 ms |
| | 2d canvas | 0.93 ms | 0.90 ms | 1.10 ms | 16.7 ms |
| Charts | webgl2 | 1.10 ms | 1.10 ms | 1.30 ms | 16.7 ms |
| | 2d canvas | 1.29 ms | 1.30 ms | 1.50 ms | 33.3 ms (p95) |
| Data grid | webgl2 | 1.34 ms | 1.30 ms | 1.50 ms | 16.7 ms |
| | 2d canvas | 1.21 ms | 1.20 ms | 1.40 ms | 16.7 ms |
| Boards | webgl2 | 1.20 ms | 1.20 ms | 1.40 ms | 16.7 ms |
| | 2d canvas | 1.28 ms | 1.30 ms | 1.50 ms | 16.7 ms |

These are the NetWasm 0.18.0 numbers. The same pages measured 0.44–0.60 ms on 0.17.0 with the same
CUI, so the SDK's new runtime costs roughly half a millisecond a frame — the browser waits on vsync
either way, and a frame now uses about 1 ms of a 16.7 ms budget. Charts/2d misses a frame at p95
(rAF 33.3 ms) on a shared machine; every other row holds 60 Hz.

What these numbers are and are not. Headless Chrome runs with `--disable-gpu`, so the WebGL
renderer is SwiftShader — a software GL implementation inside a software browser — and neither row
is a hardware-GPU measurement; a real GPU would rasterize the same frame and the cost would be
the build side alone. The 2d canvas row is consistently the slower of the two, which is what
drawing every pixel into a canvas costs against handing triangles to a rasterizer. The
animation-frame interval sits at 16.7 ms — the display's own 60 Hz cadence — on every page, so
nothing here is frame-bound: the browser is waiting on vsync with roughly 1 ms of a 16.7 ms budget
in use. The page draws into a canvas sized for the 1280x900 window.

This is not the same measurement as the desktop gallery: the `--fps 900` harness in the table above
measures a different page through CuiSharp's own window path and includes a present the browser
leaves to the compositor, so the two settle at different costs (0.68–0.95 ms there, 0.44–0.60 ms
here) for reasons that are the harness's, not a verdict on either platform.

## Scale: a million of something

Rows virtualize — cost is flat. Chart points do not — cost is linear. That difference decides how
a screen is built.

| Rows | Frame build | Allocated |
|---|---|---|
| 1 000 | 7.5 µs | 0 B |
| 100 000 | 11.7 µs | 0 B |
| 1 000 000 | 11.8 µs | 0 B |

| Points | Build only | Build + software raster | After decimating to 800 | Decimation itself |
|---|---|---|---|---|
| 1 000 | 0.025 ms | 2.1 ms | 0.022 ms | 0.011 ms |
| 10 000 | 0.192 ms | 9.3 ms | 0.019 ms | 0.033 ms |
| 100 000 | 3.2 ms | 60.2 ms | 0.019 ms | 0.158 ms |
| **1 000 000** | **45.9 ms** | **337 ms** | **0.018 ms** | 0.765 ms |

A million raw points is 45.9 ms before any pixels — a 22 fps CPU ceiling, 3 fps with the software
rasterizer. Decimation flattens it to **0.018 ms regardless of input size** for 0.765 ms of work.
`SeriesDecimator` collapses each bucket to its minimum and maximum in occurrence order (spikes
survive; averaging erases them); pass `width / 2` buckets for about one point per pixel.

```csharp
private readonly float[] _window = new float[SeriesDecimator.RequiredCapacity(400)];
private readonly Series[] _series = [new Series { Values = _window }];

int n = SeriesDecimator.Decimate(rawSamples, _window, 400);
_series[0].Count = n;                      // 0 would mean "all of _window"
ui.LineChart("live", _series, new ChartOpts { Height = 300 });
```

## Real time

`--fps` runs a 600-point window over a one-million-sample feed, one new sample per frame, decimated
and rasterized, 900 frames at 1280x720; an earlier revision measured 1.38 ms before the harness
settled on that window.

| | mean | p50 | p95 | p99 |
|---|---|---|---|---|
| Build + software raster | 0.82 ms | 0.69 | 1.11 | 1.17 |
| Build only (a GPU would rasterize) | 0.02 ms | 0.02 | 0.02 | 0.02 |

| Budget | Frames that fit |
|---|---|
| 144 fps (6.94 ms) | 100% |
| 120 fps (8.33 ms) | 100% |
| 60 fps (16.67 ms) | 100% |
| 30 fps (33.33 ms) | 100% |

**0 B allocated per frame** — that is what keeps p99 near p50: no Gen0 collection lands inside a
frame. With the OpenGL renderer the raster half moves to the GPU and the CPU side is the 0.02 ms
row, so the frame budget is dominated by the app's own data work.

## Allocation model

The frame arena (`Utf8`) is a chunked bump allocator reset every frame. Chunks are never moved or
reallocated, only added: CUI reads text during the paint phase, after the draw code returns, so a
pointer handed over early must stay valid to the end of the frame. It replaced a
`Dictionary<string, IntPtr>` that hashed every label every frame and grew without bound.

| Marshalling | Time | Allocated |
|---|---|---|
| `Utf8.Get("literal")` | 4.0 ns | 0 B |
| `Utf8.Get("literal"u8)` | 1.7 ns | 0 B |
| handler, two values (`$"rows {a} of {b}"`) | 24.5 ns | 0 B |
| `$"rows {a} of {b}"` as a `string` | 22.0 ns | 56 B |

`UiText`'s interpolated handler now formats numbers straight into the arena
(`IUtf8SpanFormattable`), reserves from an estimate and returns the unused tail: within noise of
string interpolation per call, and the cheaper of the two per frame. Standard specifiers (`F2`,
`N0`, `X`) and alignment (`$"{v,8}"`) work; a custom pattern like `0.00`, which `Utf8Formatter`
rejects, still falls back to an allocating `ToString` — correctness first. The numbers that
motivated the change (2 000 rows over 60 frames): string label 1 168–1 257 µs / 64 KB, interpolated
`u8` label 1 076–1 186 µs / 0 B. Both overload sets are now one method on the 0 B path.

## Bugs these measurements found

Each was invisible to a normal build; each now has a test.

| Bug | Symptom | Fix |
|---|---|---|
| Shared handler buffer | every row rendered the last value written (CUI reads text in the paint phase) | handler strings come from the frame arena; a test pins that two strings in one frame never share memory |
| Truncated values | `$"Note: {longTitle}"` rendered `Note: ` | the block grows and copies; `Utf8HandlerTests` pins a 200-byte value |
| Headless frames grew without bound | `CuiSurface` never reset the arena or the deferred-painter list | `BeginFrame` resets both; `FrameLifecycleTests` runs 1 000 frames and asserts a flat arena |
| A `byte[]` per draw call | encode then rescan for the terminator | encode once with the length known; UTF-8 bytes taken directly |
| Deferred canvas paint | a delegate cleared when `Canvas()` returned never ran | painters are kept until `cui_app_frame` returns |
| Arena reallocation | reallocating invalidated pointers already handed to CUI | chunks that never move |
| A slice per frame | 2 483 B/frame from `decimated[..n]` plus an interpolated label | `Series.Count` reuses one buffer; the harness now allocates 0 B |
