<div align="center">

# CuiSharp

**Native desktop UI in plain C#.** No XAML, no WPF, no Avalonia, no web view.

![.NET](https://img.shields.io/badge/.NET-10%20%7C%2011-512bd4?style=flat-square&labelColor=24292f)
![NativeAOT](https://img.shields.io/badge/one%20file-3.3%20MB-success?style=flat-square&labelColor=24292f)
![Allocations](https://img.shields.io/badge/steady--state-0%20B%2Fframe-success?style=flat-square&labelColor=24292f)
[![License: MIT](https://img.shields.io/badge/license-MIT-57606a?style=flat-square&labelColor=24292f)](LICENSE)

[Guide](skills/cui-dotnet/SKILL.md) ·
[API reference](skills/cui-dotnet/api/) ·
[Components](skills/cui-dotnet/widgets.md) ·
[Performance](docs/PERFORMANCE.md) ·
[Binary size](docs/SIZE.md) ·
[Architecture](docs/ARCHITECTURE.md)

<br>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/gallery/01-overview-dark.png">
  <img src="docs/images/gallery/01-overview.png" alt="The CuiSharp gallery: a workspace form, metric cards, a sparkline and a team list">
</picture>

<sub>Every image on this page is drawn by the gallery itself, in light and dark.</sub>

</div>

<br>

CuiSharp binds [CUI](https://github.com/yappologistic/CUI), an immediate-mode UI library written in C99 that draws every component itself. You describe the screen with plain C# calls each frame; CUI lays it out, handles input, and renders it with OpenGL or its own software rasterizer on Windows, macOS, Linux, or in the browser via WebAssembly.

- **Over 200 components**, from buttons and inputs to a virtualized data grid, charts, a code editor, docking panels, and AI conversation views.
- **One native executable.** NativeAOT links CUI statically — no runtime, no `cui.dll`, no VC++ redistributable. A single-file app is ~1.4 MB; the 33-page gallery is 3.3 MB.
- **0 B per frame** in steady state. Labels, options, and interpolated strings format directly into a per-frame arena.
- **Built for tests and AI agents.** Drive components in-memory without a window (`CuiSharp.Testing`), or inspect and click a live app from the shell (`dotnet cui`).

## Release status

`1.6.0-rc.1` is the published pre-stable candidate for the CUI 1.6 family
([release](https://github.com/slaveOftime/CuiSharp/releases/tag/v1.6.0-rc.1)). CuiSharp patch
numbers advance independently; the package records its exact native pin. See
[migration](docs/MIGRATING-1.6.md) and [readiness evidence](docs/PRODUCTION-READINESS.md).
It was verified by five-platform CI (including native Wayland and macOS ARM64 execution), a
five-RID release dry run, and consumption of the published packages from nuget.org. No stable
release is claimed yet: stable review still covers the unreproduced historical terminal fault, an
intermittent hosted-runner allocation, and the documented accessibility, IME and signing limits.

## Quick start

**Full project template** — a two-page app with live feed, theme switch, frame profiler, test project, `AGENTS.md`, and desktop/NetWasm/WebAssembly publish targets:

```sh
dotnet new install CuiSharp.Templates
dotnet new cui-app -n MyApp && cd MyApp
dotnet watch run --project MyApp
dotnet run --project MyApp -p:CuiTarget=netwasm   # or wasm on localhost:5000
```

**Single-file app** — no `.csproj` or solution required:

```sh
dotnet new cui-mini -n demo1
dotnet watch run demo1.cs                                        # JIT build in a second or two
dotnet publish demo1.cs -c Release -p:DebugType=none -o .  # ~1.4 MB native binary
dotnet run demo1.cs -p:CuiTarget=netwasm                  # or wasm, published from the same file
```

**Existing project** (`net10.0` or `net11.0`):

The package is also the app's MSBuild SDK, so one project can publish to desktop, NetWasm or
WebAssembly without extra targeting files:

```xml
<Project Sdk="CuiSharp/1.6.0-rc.1">
```

Or add the package to an ordinary SDK project for desktop use:

```sh
dotnet add package CuiSharp
```

## A small program

```csharp
using CuiSharp;

var clicks = 0;
return CuiApp.Run(new() { Title = "Hello", Width = 420, Height = 300 }, ui =>
{
    using (ui.Column(new() { Pad = 32, Gap = 16 }))
    {
        ui.Heading("Hello, CUI", 2);
        if (ui.Button("Click me", new() { Variant = ButtonVariant.Primary }))
        {
            clicks++;
        }
        ui.Text($"Clicked {clicks} times");
    }
});
```

- **A frame reads and edits your fields.** No retained managed control tree, no data binding, no invalidation: conditional UI is an `if`, a list is a `for`.
- **`Ui` and every container scope are `ref struct`.** The compiler rejects heap fields and lambda capture. Do not retain them across frames or `await`; native state belongs to its host's thread.
- **String interpolation is zero-allocation.** `ui.Text("Saved")`, `ui.Text("Saved"u8)`, and `ui.Text($"Clicked {clicks,6:D3}")` share one overload; interpolation formats straight into the frame arena.

## Size and speed

| | |
|---|---|
| **One executable** | NativeAOT links `cui.lib` / `libcui.a` statically. A single-file app publishes at ~1.4 MB; the full 33-page gallery with embedded fonts is 3.3 MB. |
| **Sub-millisecond frames** | 0.85 ms mean for the live gallery on the software rasterizer at 1240×820 (`--fps 900`). |
| **0 B per frame** | Arena-backed text and stack option structs keep GC pressure at zero, even on live charts with a million samples. |
| **0% CPU when idle** | The window sleeps until an input event, a background mutation, or an animation requests a frame. |
| **Virtualized data** | Lists virtualize (~12 µs for 1M rows); charts decimate long feeds automatically (`ChartOpts.MaxPoints`). |
| **Hot reload** | The frame loop is managed, so `dotnet watch` patches your UI between frames. |

Methodology and benchmarks: [docs/PERFORMANCE.md](docs/PERFORMANCE.md). Per-widget binary cost: [docs/SIZE.md](docs/SIZE.md).

## Gallery

Eleven of the 33 gallery pages ([all snapshots](docs/images/gallery), regenerated by `dotnet run tools/snapshots.cs`):

| | | |
|---|---|---|
| [![Overview](docs/images/gallery/01-overview.png)](docs/images/gallery/01-overview.png) **Overview** | [![Buttons](docs/images/gallery/02-buttons.png)](docs/images/gallery/02-buttons.png) **Buttons** | [![Inputs](docs/images/gallery/03-inputs.png)](docs/images/gallery/03-inputs.png) **Inputs** |
| [![Selection](docs/images/gallery/04-selection.png)](docs/images/gallery/04-selection.png) **Selection** | [![Navigation](docs/images/gallery/05-navigation.png)](docs/images/gallery/05-navigation.png) **Navigation** | [![Overlays](docs/images/gallery/06-overlays.png)](docs/images/gallery/06-overlays.png) **Overlays** |
| [![Feedback](docs/images/gallery/07-feedback.png)](docs/images/gallery/07-feedback.png) **Feedback** | [![Data display](docs/images/gallery/08-data.png)](docs/images/gallery/08-data.png) **Data display** | [![Charts](docs/images/gallery/09-charts.png)](docs/images/gallery/09-charts.png) **Charts** |
| [![Studio](docs/images/gallery/10-studio.png)](docs/images/gallery/10-studio.png) **Studio** | [![Tools](docs/images/gallery/11-tools.png)](docs/images/gallery/11-tools.png) **Tools** | [![Dark](docs/images/gallery/10-studio-dark.png)](docs/images/gallery/10-studio-dark.png) **Dark** |

## Writing UI

### Layout and interactive controls

Containers are `using` scopes; interactive widgets mutate your state by `ref` and return `true` when changed or clicked:

```csharp
using (ui.Column(new() { Pad = 16, Gap = 8 }))          // vertical stack
using (ui.Row(new() { Gap = 8 }))                       // horizontal row
using (ui.Card(new() { Id = "editor", Width = Size.Fill }))
{
    using var dialog = ui.Dialog("confirm", ref open);
    if (dialog.Open)                                  // draw the body only when open
    {
        ui.Input("draft", ref draft, new() { AutoFocus = true });
        ui.Select("tone", Tones, ref tone);
        ui.Checkbox("Pinned", ref pinned);
        if (ui.Button("Save")) Save();
    }
}
```

- **Options** are plain structs of public fields (`ButtonOpts`, `InputOpts`, `Box`), defaulted to CUI's defaults.
- **Stable IDs** identify state across frames; `ui.Keyed(items, key)` keeps list row IDs stable across reordering.
- **Theme tokens** (`Color.Accent`, `ui.ColorOf(color)`, `ui.TokenColor(token)`) adapt to light and dark modes automatically.

### Components and async work

Group state and frame logic into a `Component`. Compose children with `ui.Component(child)`:

```csharp
using CuiSharp;
using CuiSharp.Hosting;

sealed class CounterPage : Component
{
    private int _clicks;

    protected override void Draw(Ui ui)
    {
        if (ui.Button("Count")) 
        {
            _clicks++;
        }
        ui.Label($"Clicked {_clicks} times");
    }
}
```

For background work, use `Mutation` for a single result or `Progressive<T>` for streaming updates; the host schedules frames as results arrive. See [Hosting: Async work](skills/cui-dotnet/hosting.md#async-work).

### Custom controls

Custom controls can be `static` extension blocks on `Ui`. Cache paint delegates on an owner and
use reusable arrays: spans cannot be captured by a deferred painter. This allocates the owner and
delegate once, not on each frame:

```csharp
using CuiSharp;
using CuiSharp.Hosting;

internal static class MyControls
{
    extension(Ui ui)
    {
        public void Spark(PaintFn paint) =>
            ui.Canvas("spark", Size.Fill, Size.Px(60), paint);
    }
}

sealed class SparkPage : Component
{
    private readonly float[] _values;
    private readonly PaintFn _paint;

    public SparkPage(float[] values)
    {
        _values = values;
        _paint = Paint;
    }

    protected override void Draw(Ui ui) => ui.Spark(_paint);

    private void Paint(Ui paint, RectF box)
    {
        for (int i = 1; i < _values.Length; i++)
            paint.DrawLine(box.X + i - 1, box.Y + _values[i - 1],
                           box.X + i, box.Y + _values[i], 1.5f, Color.Accent);
    }
}
```

### Compile-time analyzers

Roslyn analyzers and IDE code fixes ship inside the `CuiSharp` package to catch immediate-mode and AOT mistakes at build time:

| Rule | Catches |
|---|---|
| `CUI001` | Blocking I/O or sleep inside a frame |
| `CUI002` | Container scope opened without `using` *(has quick fix)* |
| `CUI003` | `OpenScope` body that never checks `.Open` *(has quick fix)* |
| `CUI004` | Constant widget ID inside a loop *(has quick fix)* |
| `CUI006` | `async void` in a component (use `Mutation` instead) |
| `CUI007` | Heap allocation inside a frame |
| `CUI008` | Reflection-based JSON serialization under NativeAOT |

## Testing and CLI automation

### In-memory tests (`CuiSharp.Testing`)

Run any component headlessly in milliseconds — find controls by role or label, click, type, and assert on state or rendered pixels:

```csharp
var page = new TodoPage(service);
using var app = TestApp.Start(page, 800, 600);
app.FindButton("Add").Click();
app.Type("Milk");

Assert.Equal("Milk", page.Draft);
Assert.Empty(app.Faults);
Assert.True(app.PaintedAnything());
```

### Driving apps and serving docs (`dotnet cui`)

Install the CLI tool to inspect live apps, automate headless runs, and browse offline documentation:

```sh
dotnet tool install -g CuiSharp.Tools
```

Every CuiSharp app supports headless inspection out of the box (`CUISHARP_HEADLESS=1`) — no debug build or instrumentation required:

```sh
dotnet cui tree                          # semantic control tree of the last frame
dotnet cui tree --details                # include role, automation id, value and state
dotnet cui find --role button Save       # find by semantic role and label
dotnet cui click Save                    # click a control and print the resulting frame
dotnet cui click "editor > Save"         # disambiguate by container path
dotnet cui type Milk                     # type into the focused field
dotnet cui png shot.png --size 420x720   # render the frame to a PNG at a given viewport
dotnet cui tree -a 15036                 # attach to a live windowed process by PID
dotnet cui session --script script.txt   # run a batch of commands against one process
dotnet cui doctor                        # verify project and tool setup
```

`dotnet cui` also carries the full guide, component documentation, and API catalog offline for coding agents and developers:

```sh
dotnet cui docs                          # list all topics and bundled documents
dotnet cui docs read testing             # read a topic
dotnet cui docs search "decimate chart"  # search ranked sections across all docs
dotnet cui api ChartOpts                 # exact C# declarations and field summaries
dotnet cui icons chart                   # search built-in Lucide icon glyphs
```

To onboard an AI coding assistant in your repository, add this paragraph to your project's `AGENTS.md`:

> This project uses CuiSharp. Run `dotnet cui docs` before writing UI code. Use `dotnet cui docs search "<question>"` and `dotnet cui docs read <topic>` for rules and pitfalls, `dotnet cui api <Name>` for exact signatures, and `dotnet cui tree` / `find` / `click` / `png` to verify what the build draws. Put checks that must keep holding in the test project with `CuiSharp.Testing`.

## Install and publish

```sh
dotnet add package CuiSharp              # library + analyzers + native binaries
dotnet add package CuiSharp.Testing      # headless test driver
dotnet tool install -g CuiSharp.Tools    # `dotnet cui` CLI
```

Enable NativeAOT when publishing with a Runtime Identifier (already set in `cui-app` and `cui-mini` templates):

```xml
<PropertyGroup Condition="'$(RuntimeIdentifier)' != ''">
  <PublishAot>true</PublishAot>
</PropertyGroup>
```

```sh
dotnet publish -c Release -r win-x64     # or win-arm64, linux-x64, linux-arm64, osx-arm64
```

NativeAOT links `cui.lib` / `libcui.a` statically into a single executable with no external `cui.dll` or `libcui.so`. Publish on the target OS (Linux requires `libx11-dev` at build time and **glibc 2.31+** at runtime; see [native-abi.md](skills/cui-dotnet/native-abi.md)).

On Linux the package carries both window backends, because CUI picks one when it is compiled: the
default X11 library (which also runs on a Wayland desktop through XWayland) and a native Wayland one.
An app that wants the native Wayland path sets it in its project file:

```xml
<PropertyGroup>
  <CuiSharpBackend>wayland</CuiSharpBackend>
</PropertyGroup>
```

## Production limits

- **Accessibility:** the recorded semantic tree is for testing/automation. It is not an OS
  accessibility provider: no UIA, AT-SPI or NSAccessibility integration is shipped. Password/OTP
  nodes withhold values and masked lengths, but apps still own and must protect their real state.
- **Input:** browser smoke covers the tested clipboard/IME/touch paths, not every IME, language,
  assistive technology or browser. Static shaping and emoji/font support follow CUI's capabilities.
- **Platforms:** Windows x64 and isolated Linux/X11 have local execution evidence. Native Wayland,
  macOS and ARM64 execution need their own release-runner evidence; cross-linking is not execution.
  Linux CJK creation also covers Droid fallback and local Noto paths. The historical terminal
  crash's cause remains unproven after fixing a deferred lifetime; collection/teardown stress passes.
- **Distribution:** one native window per app; macOS signing/notarization and platform installers are
  application release work. The four NuGet packages do not provide a signed application bundle.

## Documentation

The [`skills/cui-dotnet/`](skills/cui-dotnet) folder is self-contained and ships inside both the NuGet package and `dotnet cui`:

| Guide | What it covers |
|---|---|
| [Authoring guide (`SKILL.md`)](skills/cui-dotnet/SKILL.md) | **Start here:** frame model, workflow, layout, state, and common pitfalls |
| [One-line reference (`llms.txt`)](skills/cui-dotnet/llms.txt) | Every widget and signature on a single line |
| [API reference (`api/`)](skills/cui-dotnet/api/) | Per-section component signatures, `Options`, `Records`, and `Ui` members |
| [Hosting (`hosting.md`)](skills/cui-dotnet/hosting.md) | `Component`, `Mutation<T>`, `Progressive<T>`, dependency injection |
| [Components (`widgets.md`)](skills/cui-dotnet/widgets.md) & [more](skills/cui-dotnet/widgets-more.md) | Visual behavior, options, and keyboard shortcuts for every widget |
| [Rendering (`rendering.md`)](skills/cui-dotnet/rendering.md) | OpenGL vs. software rasterizer and custom draw-data integration |
| [Native ABI (`native-abi.md`)](skills/cui-dotnet/native-abi.md) | Packaged RIDs, glibc floor, and native build provenance |
| [Architecture (`docs/ARCHITECTURE.md`)](docs/ARCHITECTURE.md) | Binding pipeline, design rules, and maintainer invariants |

## Building from source

Building this repository requires **both** the .NET 10 SDK and the .NET 11 SDK (`dotnet --list-sdks` must list `10.0.*` and `11.0.*`).

```sh
git clone --recurse-submodules https://github.com/Slaveoftime/CuiSharp.git
cd CuiSharp
pwsh native/build-native.ps1                        # or ./native/build-native.sh on Linux/macOS
dotnet build CuiSharp.slnx -c Release -warnaserror
dotnet test  CuiSharp.slnx -c Release
dotnet run --project samples/CuiSharp.Gallery
```

- **Standalone samples:** [`samples/`](samples/README.md) includes four single-file apps (Disk Usage, Global Market Cap, Music, Downloads).
- **Gallery:** [`samples/CuiSharp.Gallery/`](samples/CuiSharp.Gallery/README.md) is one project that publishes the 33-page gallery as a desktop NativeAOT app, a NetWasm page, or a .NET WebAssembly page — `dotnet run --project samples/CuiSharp.Gallery -p:CuiTarget=netwasm` serves it on `localhost:5080`.
- **Generated bindings:** `Interop/*.g.cs`, `Rendering/*.g.cs`, `Ui/*.g.cs`, `Icons.g.cs`, `bindings/{api.json,docs-plan.json,coverage.txt}`, and the generated docs under `skills/cui-dotnet/` are produced from the CUI headers and built assembly. Never hand-edit them — change `tools/bindgen.cs` or `bindings/overrides.json` and run `pwsh tools/regen.ps1`. See [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) and [docs/PLAN.md](docs/PLAN.md).

## License

MIT. [CUI](https://github.com/yappologistic/CUI) is MIT. Icons are [Lucide](https://lucide.dev) (ISC). Fonts are [Inter](https://rsms.me/inter/) and [Geist](https://vercel.com/font) (OFL 1.1).
