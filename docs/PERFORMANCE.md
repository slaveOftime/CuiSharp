# Performance

One Windows machine (Windows 11, x64, .NET SDK 11.0.100-rc.3) measured every number here.
Re-measure before quoting; treat absolute values as indicative and trust the shape of the curves.

```sh
dotnet run -c Release --project src/CuiSharp.Benchmarks     # BenchmarkDotNet suites
dotnet run -c Release --project src/CuiSharp.Benchmarks -- --scale    # 1k..1M points, one shot
dotnet run -c Release --project src/CuiSharp.Benchmarks -- --fps 900  # live-chart frame times
pwsh tools/page-costs.ps1                                   # every gallery page, 3 s each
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
| Gallery AOT executable, win-x64 | **3 461 120 B** | budget 3.40 MiB |
| A million virtual list rows | ~12 µs | `--scale` |
| A million chart points, undecimated | 45.9 ms | why decimation exists |
| A million chart points, decimated to 800 | 0.018 ms | same |
| Idle window CPU | 0 % | CUI sleeps between frames |

## History

One row per measured pin, newest first. Δ is the gallery executable against the row above.

| When | CUI | Gallery exe | Δ | Frame mean | Note |
|---|---|---|---|---|---|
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

## Gallery, page by page

`tools/page-costs.ps1` walks every page in one headless process: click, prove the heading, park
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
pwsh tools/page-costs.ps1                      # the whole walk, 3 s per page
pwsh tools/page-costs.ps1 -Each 5 -Csv .tmp/page-costs.csv
```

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
and rasterized, 900 frames at 1280x720. An earlier revision measured 1.38 ms — the difference is
the 1240x820 window the harness now draws.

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
