<div align="center">

# CuiSharp

**Native desktop UI in plain C#.** No XAML, no WPF, no Avalonia, no web view.

![.NET](https://img.shields.io/badge/.NET-10%20%7C%2011-512bd4?style=flat-square&labelColor=24292f)
![NativeAOT](https://img.shields.io/badge/one%20file-1.4%20MB-success?style=flat-square&labelColor=24292f)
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

CuiSharp binds [CUI](https://github.com/yappologistic/CUI), an immediate-mode UI library written in C99
that draws every component itself. You rebuild the screen in plain C# every frame; CUI lays it out,
handles input, and renders it with OpenGL or its software rasterizer on Windows, macOS, Linux, or in
the browser via WebAssembly.

- **Over 200 components** — inputs, virtualized data grids, charts, editors, docking, and AI views.
- **One native executable.** NativeAOT links CUI statically with no runtime, `cui.dll`, or VC++
  redistributable. A single-file app is ~1.4 MB; the 33-page gallery is 3.4 MB.
- **0 B per frame** in steady state: labels, options, and interpolated strings format into a
  per-frame arena.
- **Built for tests and agents.** Drive components in memory with `CuiSharp.Testing`, or inspect
  and click a running app from the shell with `dotnet cui`.

`1.6.1` is the current stable release for the CUI 1.6 family. CuiSharp patch numbers advance
independently and each package records its exact native pin. See [migration](docs/MIGRATING-1.6.md),
[release gates](docs/RELEASING.md), and [production limits](#production-limits).

## Quick start

**Project template** — a two-page app with live data, theming, tests, `AGENTS.md`, and desktop,
NetWasm, and WebAssembly publishing:

```sh
dotnet new install CuiSharp.Templates
dotnet new cui-app -n MyApp && cd MyApp
dotnet watch run --project MyApp
```

**Single-file app** — no project or solution required:

```sh
dotnet new cui-mini -n demo1
dotnet watch run demo1.cs
dotnet publish demo1.cs -c Release -p:DebugType=none -o .
```

**Existing project** (`net10.0` or `net11.0`). CuiSharp is also the app's MSBuild SDK, so one
project can publish to desktop, NetWasm, or WebAssembly without extra targeting files:

```xml
<Project Sdk="CuiSharp/1.6.1">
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

- A frame reads and edits your fields; conditional UI is an `if` and a list is a `for`.
- `Ui` and container scopes are `ref struct` values: do not store them, capture them, or hold them
  across frames or `await`.
- String interpolation writes straight into the frame arena; `"text"`, `"text"u8`, and `$"..."` share
  one overload.

## Writing UI

Containers are `using` scopes. Interactive widgets mutate state by `ref` and return `true` when the
user acts:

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

Options are plain structs of public fields defaulted to CUI's values. Stable IDs keep focus and
state across frames (`ui.Keyed(items, key)` for lists), and theme tokens (`Color.Accent`,
`ui.TokenColor(token)`) follow light, dark, accent, and style overrides automatically.

Group state and frame logic in a `Component`; background work uses `Mutation<T>` for one result or
`Progressive<T>` for snapshots, and the host schedules frames as results arrive. See
[Hosting](skills/cui-dotnet/hosting.md#async-work).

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

Custom controls are extension blocks on `Ui`. Cache paint delegates and reusable arrays on the owner,
since a deferred painter cannot capture a span:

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

Roslyn analyzers and IDE fixes ship in the `CuiSharp` package (`CUI001`–`CUI008`) to catch blocking
frames, leaked scopes, unstable ids, `async void`, per-frame allocations, and reflection JSON under
NativeAOT.

## Testing and automation

Drive any `Component` without a window — find controls by label or role, click, type, and assert on
state or rendered pixels:

```csharp
var page = new TodoPage(service);
using var app = TestApp.Start(page, 800, 600);
app.FindButton("Add").Click();
app.Type("Milk");

Assert.Equal("Milk", page.Draft);
Assert.Empty(app.Faults);
Assert.True(app.PaintedAnything());
```

`dotnet cui` inspects and drives apps headlessly or live, and carries the full guide, component
documentation, and API catalog offline:

```sh
dotnet tool install -g CuiSharp.Tools
dotnet cui tree                          # controls in the last frame
dotnet cui click Save                    # click a control and print the new frame
dotnet cui png shot.png --size 420x720   # render a frame to a PNG
dotnet cui session --script script.txt   # run a batch of commands
dotnet cui docs read testing             # read a guide topic
dotnet cui api ChartOpts                 # exact API declarations
```

## Install and publish

```sh
dotnet add package CuiSharp              # library, analyzers, native binaries
dotnet add package CuiSharp.Testing      # headless test driver
dotnet tool install -g CuiSharp.Tools    # dotnet cui CLI
```

Enable NativeAOT for publishing with a Runtime Identifier (the templates already do this):

```xml
<PropertyGroup Condition="'$(RuntimeIdentifier)' != ''">
  <PublishAot>true</PublishAot>
</PropertyGroup>
```

```sh
dotnet publish -c Release -r win-x64     # or win-arm64, linux-x64, linux-arm64, osx-arm64
```

NativeAOT links `cui.lib` / `libcui.a` statically into one executable with no `cui.dll` or
`libcui.so` beside it. Publish on the target OS; Linux needs `libx11-dev` at build time and
**glibc 2.31+** at runtime (see [native-abi.md](skills/cui-dotnet/native-abi.md)). On Linux the
package carries both X11 and Wayland builds; set `<CuiSharpBackend>wayland</CuiSharpBackend>` in the
project to use native Wayland.

## Production limits

- **Accessibility:** the recorded semantic tree is for testing and automation, not an OS
  accessibility provider. No UIA, AT-SPI, or NSAccessibility integration ships. Password/OTP nodes
  withhold values and masked lengths, but apps own and must protect their real state.
- **Input:** browser smoke covers tested clipboard, IME, and touch paths, not every IME, language,
  assistive technology, or browser. Right-to-left layout mirrors and RTL text shaping is compiled in
  (an experimental OpenType subset; the bundled faces are Latin-only, so load a covering face or use
  the system fallback search); single-line fields edit by reading order, while text areas, IME
  composition and some custom-drawn components do not mirror yet. Emoji/font support follow CUI's
  capabilities.
- **Platforms:** CI executes the suite on Windows x64/ARM64, Linux x64/ARM64, and macOS x64, native
  Wayland under Weston, and macOS ARM64 tests plus a real window screenshot; cross-linking alone is
  not execution. Local evidence covers Windows x64 and isolated Linux/X11; Linux CJK creation also
  covers Droid fallback and local Noto paths. The historical terminal crash's cause remains unproven
  after fixing a deferred lifetime; collection/teardown stress passes.
- **Distribution:** one native window per app. macOS signing/notarization and installers are
  application release work; the four NuGet packages do not provide a signed application bundle.

## Documentation

The [`skills/cui-dotnet/`](skills/cui-dotnet) folder is self-contained and ships in both the NuGet
package and `dotnet cui`:

| Guide | Contents |
|---|---|
| [Authoring guide](skills/cui-dotnet/SKILL.md) | Frame model, layout, state, styling, pitfalls — start here |
| [API reference](skills/cui-dotnet/api/) | Generated signatures, options, records, and `Ui` members |
| [Components](skills/cui-dotnet/widgets.md) | Behavior, options, and keyboard shortcuts for every widget |
| [Hosting](skills/cui-dotnet/hosting.md) | `Component`, `Mutation<T>`, `Progressive<T>`, dependency injection |
| [Rendering](skills/cui-dotnet/rendering.md) | OpenGL vs. software rasterizer and custom draw data |
| [Native ABI](skills/cui-dotnet/native-abi.md) | RIDs, glibc floor, and native provenance |
| [Architecture](docs/ARCHITECTURE.md) | Binding pipeline and maintainer invariants |

## Building from source

Requires the **.NET 10 and .NET 11 SDKs** (`dotnet --list-sdks`).

```sh
git clone --recurse-submodules https://github.com/Slaveoftime/CuiSharp.git
cd CuiSharp
pwsh native/build-native.ps1                        # or ./native/build-native.sh on Linux/macOS
dotnet build CuiSharp.slnx -c Release -warnaserror
dotnet test  CuiSharp.slnx -c Release
dotnet run --project samples/CuiSharp.Gallery
```

- **Samples:** [`samples/`](samples/README.md) has eight single-file apps and the F# weather sample.
- **Gallery:** [`samples/CuiSharp.Gallery/`](samples/CuiSharp.Gallery/README.md) publishes the same
  33-page project as a desktop NativeAOT app, NetWasm page, or .NET WebAssembly page.
- **Generated bindings:** never edit `.g.cs`, `bindings/{api.json,docs-plan.json,coverage.txt}`, or
  generated files under `skills/cui-dotnet/`; change `tools/bindgen.cs` or
  `bindings/overrides.json` and run `pwsh tools/regen.ps1`.

## License

MIT. [CUI](https://github.com/yappologistic/CUI) is MIT. Icons are [Lucide](https://lucide.dev)
(ISC). Fonts are [Inter](https://rsms.me/inter/) and [Geist](https://vercel.com/font) (OFL 1.1).
