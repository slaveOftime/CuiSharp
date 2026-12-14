# CuiSharp Gallery on NetWasm

The same gallery as [`../CuiSharp.Gallery.Browser`](../CuiSharp.Gallery.Browser/README.md), compiled
by [NetWasm](https://github.com/zion-sati/netwasm) instead of Blazor WebAssembly's Mono: NetWasm's
own compiler, CoreLib and garbage collector replace the .NET runtime inside the wasm, and the page
host talks to C# with `[JSExport]`/`[JSImport]` only. The application code is unchanged —
`GalleryApp*.cs`, the pages, and CuiSharp are the browser sample's, and `cui.a` is the same
Emscripten archive, linked through a `NativeLibrary` item.

```sh
dotnet run
# Now listening on: http://localhost:5080/
```

## Renderers

`WebGL2` by default, the software rasterizer where WebGL2 is missing or fails to start;
`?renderer=software` forces the fallback, and `document.documentElement.dataset.renderer` says which
one drew (`webgl2` or `2d`).

Both work the way the Blazor host's do — same shaders, same damage-rectangle software path — with one
boundary difference. That host hands the page a *pointer* into a wasm heap JavaScript indexes itself.
NetWasm lends JavaScript a *view* instead: a `Span<byte>` parameter arrives as a typed array, valid
for the call. So the frame crosses as data, not as an address:

| | Blazor sample | this sample |
|---|---|---|
| software frame | `present(address, w, h, damage)` over `HEAPU8` | `present(ReadOnlySpan<byte> rgba, …)`, the damage rect is `putImageData` |
| GL frame | `presentGpu(draw_data pointer)`; JS reads vertices, indices and commands out of the heap | `presentGpu(vertices, indices, commands, w, h, count, clear, atlas)`, three views |
| font atlas and images | `textures.create(w, h, fmt, address)` | `textures.create(w, h, fmt, ReadOnlySpan<byte> pixels)`; an empty view is CUI's null pointer |
| emoji | `emoji.draw(utf8 address, len, px, out address)` | `emoji.draw(ReadOnlySpan<byte> utf8, px, Span<byte> rgba)` |

`app.host.mjs` is the Blazor sample's page code with that boundary swapped: pointer, wheel, keyboard,
the editing proxy that anchors the IME candidate window on CUI's caret, the CJK and emoji fallbacks,
the smoke run and `?perf` are the same code path. **A change to input handling belongs in both
files** — `../CuiSharp.Gallery.Browser/wwwroot/main.js` and `app.host.mjs`.

The fallback fonts and the stylesheet are not duplicated: this project publishes the browser
sample's `wwwroot/fonts/` and `site.css` at the same paths.

## Build and run

NetWasm's SDK and toolchain (compiler, linker, Binaryen) come from NuGet, so this project needs
network access for its first restore and is deliberately **not** in `CuiSharp.slnx`. The repository
build does not depend on it. It needs the already documented .NET 10.0.303+ SDK; NetWasm accepts the
.NET 11 SDK this repository pins.

The native archive first:

```powershell
pwsh tools/build-cui-wasm.ps1     # artifacts/wasm/cui.a, the net11.0 / Emscripten 6.0.2 band
```

Then, from this directory:

```sh
dotnet run                        # builds, serves http://localhost:5080/ (or the next free port); Ctrl+C stops
```

Debug builds are incremental: NetWasm recompiles only the methods that changed, so a rebuild is a few
seconds. Release (`dotnet run -c Release`, `dotnet publish -c Release`) optimizes the module with
`wasm-opt -Oz`.

## The development loop

```sh
dotnet watch --no-hot-reload run
```

Save a `.cs` file and watch rebuilds the module, restarts the dev server, and the page it was serving
reloads itself — *that* is this toolchain's hot reload. Verified: the open page reloads after the
rebuild and comes back drawing, and an edit to a shared gallery page shows up on the next reload.

Why the flags:

- **`--no-hot-reload` is required.** NetWasm's dev server runs inside the `dotnet run` MSBuild
  process, so the runtime never connects to `dotnet watch`'s hot-reload pipe: plain
  `dotnet watch run` prints `Waiting for application to connect to pipe` and then ignores every
  edit. With `--no-hot-reload`, watch falls back to rebuild-and-restart, which is what a
  recompiled wasm needs anyway — C# cannot be patched into a module that was already compiled.
- **Do not pair `dotnet run` with a separate `dotnet watch build`.** The running dev server holds
  the linked `.wasm` open, so the rebuild fails with `NWSDK026: System.UnauthorizedAccessException`
  on Windows, and the page then reports `raw artifact integrity check failed` because
  `deployment.json` and the wasm it describes come from different builds.
- If you reload by hand while a build is running, you get the same integrity error. Wait for the
  build; the page reload that follows it is safe.

## Verify

With the dev server up, from the repository root:

```sh
python tools/test-browser-smoke.py --url http://localhost:5080/
python tools/test-browser-smoke.py --url http://localhost:5080/ --renderer 2d
```

For a published site, pass its directory instead of `--url`. The test is the one the Blazor sample
uses, unchanged: real widget bounds from the widget recorder, a click into the Inputs page's name
field, the IME proxy anchored inside that field, Ctrl+A, typed text, a rejected preedit, a committed
`中文`, an emoji, and colour pixels in the emoji picker. Both renderers pass:

```
BROWSER-WASM-SMOKE PASS 1254x800 renderer=webgl2 nonBackgroundSamples=105467
BROWSER-WASM-SMOKE PASS 1254x800 renderer=2d     nonBackgroundSamples=105428
```

`?page=23` opens More charts, and `&perf=1` reports 180-frame cost to the console.

## What it costs and what it buys

Measured on this machine, Release, 1254x800, page 23:

| | NetWasm | Blazor / Mono |
|---|---|---|
| frame cost, WebGL2 | p50 0.60 ms, p95 2.8–3.0 ms | p50 1.4–1.7 ms, p95 4.4–5.0 ms |
| frame cost, software | p50 0.70 ms, p95 4.6–6.8 ms | p50 1.2–1.4 ms, p95 6.1–10.7 ms |
| the program | one `CuiSharp.Gallery.NetWasm.wasm`, 2,269,925 B raw / 757,543 B brotli-11 | six `.wasm` files (`dotnet.native` + CoreLib + app + …) plus three JS files |
| publish tree | 5,275,048 B (2,597,212 B of it fonts) | 13,217,818 B |

The comparison is dominated by CUI: the linked archive is most of both programs, and it is the same
archive. What NetWasm removes is the .NET runtime's own share and the per-assembly `.wasm` split;
what it costs is ~600 KB of generated JavaScript glue (loader, adapter, manifest) that a page host
needs. CUI rasterization appears in both columns, so the roughly two-fold difference on the same page
is the managed side: the frame callback, the draw-data walk and the boundary crossing.

Release output, in `bin/Release/net10.0-netwasm/publish`: no `/netwasm-sidecars/*.type-symbols`
beyond the exception types, because this project sets `NetWasmTypeNames=false` — nothing on this page
reads a type name, and the sidecar would be 242 KB otherwise.

## Known limits

- NetWasm is pre-1.0 and moving. Its compiler is free for individuals, open source, education and
  small organizations; everything that ships (CoreLib, runtime, JS host) is MIT. Read its licence
  before depending on it.
- Managed threads, `dynamic` and runtime reflection over members are outside its profile. The
  gallery does not need them; an app that does will not build here.
- No desktop-only features: file dialogs and local paths stay absent, exactly as in the browser
  sample.
- Both hosts draw the *same* pages, so a missing glyph, an IME quirk or a layout bug shows up in
  both: fix it in the shared gallery sources, not here.
