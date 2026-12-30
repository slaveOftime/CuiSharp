# CuiSharp.Gallery

Every component the binding wraps, in thirty-three pages, one file per page. It is the integration test
and the size/performance canary at the same time: it uses no hosting, no DI and no test project, so
it measures the library a person gets.

The gallery opts into `CuiAppOptions.CustomTitleBar` on Windows. Its `ui.TitleBar` scope places the
brand, responsive component drawer and command palette inline. CUI draws the window buttons after
those controls and makes the title and empty space draggable. Other platforms keep their system
caption without duplicating the window buttons in the header.

![Overview](../../docs/images/gallery/01-overview.png)

One project, several publish targets. `CuiTarget` chooses the flavor before evaluation; the
application sources stay the same. Package apps get this selection from
`<Project Sdk="CuiSharp/...">`, which imports the package's `Sdk/Sdk.props` and `Sdk/Sdk.targets`;
this in-repo gallery imports those same source files directly so it builds against the project.
From the repository root:

```sh
dotnet run --project samples/CuiSharp.Gallery                    # desktop JIT, loads the CUI shared library
dotnet watch run --project samples/CuiSharp.Gallery              # the same, with hot reload on the page files
dotnet run --project samples/CuiSharp.Gallery -- --page=8        # open one page directly
dotnet publish samples/CuiSharp.Gallery -c Release               # desktop publish with normal .NET defaults
dotnet publish samples/CuiSharp.Gallery -c Release -r win-x64    # one self-contained executable
dotnet publish samples/CuiSharp.Gallery -c Release -r osx-arm64
dotnet publish samples/CuiSharp.Gallery -c Release -r linux-x64

dotnet run --project samples/CuiSharp.Gallery -p:CuiTarget=netwasm       # NetWasm dev server, http://localhost:5080/
dotnet publish samples/CuiSharp.Gallery -c Release -p:CuiTarget=netwasm -o artifacts/pages

dotnet run --project samples/CuiSharp.Gallery -p:CuiTarget=wasm          # .NET WebAssembly dev server, http://localhost:5000/
dotnet publish samples/CuiSharp.Gallery -c Release -p:CuiTarget=wasm -o artifacts/web
```

`CuiTarget` names the flavor (`desktop`, `netwasm`, or `wasm`); desktop runtime identifiers stay on
`-r`, so ordinary .NET publish behavior still works.

The desktop target is `net10.0` (JIT locally, NativeAOT when a RID is given); NetWasm is
`net10.0-netwasm`; .NET WebAssembly (`wasm`) is `net11.0`. The local `wasm` dev server uses the
development-only Gateway host, so it serves plain HTTP on port 5000 without a dev certificate.
The browser host, its default `index.html`, `site.css`, JavaScript renderer and page loop, and the
wasm32 `cui.a` live in `src/CuiSharp` and are published automatically by `CuiSharp.Browser.targets`.
Before building the native archive:

```powershell
pwsh tools/build-cui-wasm.ps1 -TargetFramework net11.0
```

Customise a target with conditional properties or items, for example:

```xml
<PropertyGroup Condition="'$(CuiTarget)' == 'wasm'">
  <CuiBrowserIndexFile>wwwroot/index.html</CuiBrowserIndexFile>
</PropertyGroup>
```

Put app files in `wwwroot/` and both browser flavors publish them at the site root (the fonts under
`wwwroot/fonts/` are the example). The common browser switches are:

| Property | Effect |
|---|---|
| `CuiBrowserAssets=false` | Do not publish the default page assets. |
| `CuiBrowserIndexFile` | Override the default `index.html`. |
| `CuiBrowserStyleFile` | Override the default `site.css`. |

Advanced overrides for a fork of the bridge are `CuiBrowserPageScript`, `CuiBrowserHostScript`,
`CuiBrowserAppScript`, and `CuiBrowserWasmArchive`.

The browser defaults use WebGL2, falling back to the software rasterizer where WebGL2 is missing or
fails; `?renderer=software` forces the fallback. `?page=23` opens More charts, `?perf=1` reports
180-frame cost to the console, and the browser smoke gate runs on both renderers:

```sh
python tools/test-browser-smoke.py artifacts/pages --renderer webgl2
python tools/test-browser-smoke.py artifacts/pages --renderer 2d
# or against a dev server: --url http://localhost:5080/ (NetWasm) or http://localhost:5000/ (wasm)
```

The gallery's fallback fonts are ordinary static assets under `wwwroot/fonts/`; clear `CjkFontUrl`
and `EmojiFontUrl` in `Program.Browser.cs` to omit them.

Environment and arguments:

| Setting | Effect |
|---|---|
| `--page=N` | start on page N (0-based, in sidebar order) |
| `CUI_THEME=dark` | start in dark mode (Ctrl+J toggles at runtime) |
| `CUI_SCREENSHOT=shot.png` | CUI draws N frames, writes a PNG and exits |
| `CUI_SCREENSHOT_FRAMES=8` | how many frames before that PNG |

## Driving it without a window

Any CuiSharp app serves the headless protocol when it is asked to, so the gallery needs no debug
mode — `dotnet cui` builds it, runs it and talks to it:

```sh
dotnet cui tree                     # every control the last frame drew, nested
dotnet cui click NavItem "Charts"   # navigate, and print the page the click opened
dotnet cui frame 6                  # let an animation settle
dotnet cui png docs/images/gallery/09-charts.png
```

The screenshots in `../docs/images/gallery` come from exactly that; `dotnet run tools/snapshots.cs`
regenerates all of them (and `-Theme dark` the dark set).

`dotnet run tools/page-costs.cs` uses the same driving to walk every page and measure what the app
costs while it shows each one — the page-by-page table in `docs/PERFORMANCE.md` is its output.

## Files

| File | Contents |
|---|---|
| `Program.Desktop.cs`, `Program.Browser.cs` | desktop `CuiApp.Run` host, and browser `CuiBrowserHost.Configure` registration |
| `GalleryApp.cs` | state, page list, static data |
| `GalleryApp.Shell.cs` | frame loop, title bar, sidebar, navigation, command palette, dialogs |
| `Pages/*.cs` | one page each |
| `Pages/CustomControls.cs` | hand-written controls as `extension(Ui ui)` members |
| `wwwroot/fonts/` | the optional CJK and emoji fallback faces |

## Font provenance

`wwwroot/fonts/GallerySansSC-Regular.otf` is a renamed subset of
[`NotoSansCJKsc-Regular.otf` from Sans 2.004](https://github.com/notofonts/noto-cjk/blob/Sans2.004/Sans/OTF/SimplifiedChinese/NotoSansCJKsc-Regular.otf)
under the [SIL Open Font License](wwwroot/fonts/OFL.txt); source SHA-256
`2c76254f6fc379fddfce0a7e84fb5385bb135d3e399294f6eeb6680d0365b74b`.
`wwwroot/fonts/GalleryEmoji-Regular.ttf` is a renamed static regular instance of
[Noto Emoji 3.002](https://github.com/google/fonts/blob/6ebe737e44fd64ee736bbc6feed6136a6dbfd222/ofl/notoemoji/NotoEmoji%5Bwght%5D.ttf)
under the [SIL Open Font License](wwwroot/fonts/OFL-Emoji.txt); source SHA-256
`de6c18832938afc99caf132b39d6a30a19bac7f2e812e28db2535b4608d27551`.
To regenerate them with `fonttools==4.60.1`:

```powershell
python tools/subset-browser-font.py NotoSansCJKsc-Regular.otf samples/CuiSharp.Gallery/wwwroot/fonts/GallerySansSC-Regular.otf
python tools/subset-browser-font.py 'NotoEmoji[wght].ttf' samples/CuiSharp.Gallery/wwwroot/fonts/GalleryEmoji-Regular.ttf --emoji
```

## What is ported

All nine pages of CUI's `examples/gallery_ui.c` — Overview, Buttons, Inputs, Selection, Navigation,
Overlays, Feedback, Data display, Charts — plus Studio (gauge, knobs, faders, meters), Tools
(terminal, log view, hex view, diff), and CUI 1.3's two developer-tools pages, **Developer tools**
(trace, waterfall, dependency graph, commit graph, pipeline, problems, key = value pairs, filter
builder, cron schedule, keymap) and **More developer tools** (tests, stack trace, blame, coverage,
regex tester, HTTP client, API reference, feature flags, uptime, event histogram).

All fifteen pages of `examples/gallery_more.c` are ported too: **Actions** (split buttons, toggle
groups, reactions, swipe, speed dial), **Smart inputs** (inline edit, scrub, money, affixes,
shortcut recorder, emoji), **Pickers** (multi-select, date range, time, wheel, dial, ruler),
**Capture** (dropzones, avatar, signature), **Disclosure** (banner, hover card, expandable,
countdown, checklist, undo toast), **Reader** (scroll-spy ToC), **Data grid** (filter bar,
2 000-row virtualized grid, tree table), **Code** (highlighted blocks, JSON viewer), **Social and
media** (chat, comments, presence, carousel, image viewer/cropper/compare, card stack),
**Planning** (kanban, week calendar, gantt, month calendar), **More charts** (heatmap, treemap,
radar, funnel, waffle, sankey, activity rings, candlestick…), **Motion** (shimmer, typewriter,
spotlight, dock, now playing, waveform), **AI** (composer, reasoning, tool calls, sources, plan,
voice orb), **Audio** (knobs, faders, meters, tour) and **Files** (browser, dialogs, terminal).

The remaining pages cover CUI 1.4 and later additions: **Instruments** (dot-matrix chart,
annotations, event track, readouts), **Creative controls** (status tags, well sliders, palette,
aspect picker, seed, pattern meter, veil, skeleton), **Collaboration** (presence, live cursors,
selection rings, canvas rail, text format bar), **Voice** (seekable waveform, voice note, spoken
timeline, busy indicators) and **Boards** (a freeform board with tiles, edges and handles).

Some nav items sit below the sidebar's fold; `dotnet cui wheel 120 400 -8` scrolls it before the
click, which is also how `tools/snapshots.cs` reaches them.

## A page

A page is a method that draws into the `Ui` it is given. State lives in `GalleryApp` fields, and
nothing subscribes to anything:

```csharp
private void PageCharts(Ui ui)
{
    Section(ui, "Line chart", "Hover to inspect values.");
    using (ui.Card(new Card()))
        ui.LineChart("revenue", _lineSeries, new ChartOpts { Height = 240 });
}
```
