# File-based samples

Nine self-contained CuiSharp apps, one `.cs` file each. Each pins either
`#:package CuiSharp@1.6.0` or `#:project ../src/CuiSharp/CuiSharp.csproj`, with the other line
kept commented out beside it for local development, and they share the same run / publish / headless
recipe. The icon beside each file is what the published window uses. [`publish.cs`](publish.cs) is a
file-based script that publishes all nine apps as release native-AOT binaries
(`dotnet run samples/publish.cs`); it is not itself an app.

Changing one? [AGENTS.md](AGENTS.md) is the conventions page: file shape, C# style, frame rules,
and the commands that verify a sample before you say it works.

| File | What it shows |
|---|---|
| [`disk.cs`](disk.cs) | A treemap of a folder on disk: sizes, scan progress, ranking and free space. |
| [`stock.cs`](stock.cs) | A global market-cap dashboard over Eastmoney or TradingView + Yahoo, switchable in the footer, with a live tracker and cache. |
| [`music.cs`](music.cs) | A music player over your folders: library, transport, seek bar and real-audio visualizers. |
| [`download.cs`](download.cs) | A magnet + HTTP download manager: newest-first queue, peers, speed and a details pane. |
| [`file.cs`](file.cs) | A file preview: markdown with inline images, CSV grids, images to zoom, git-tracked text edited with the HEAD diff beside it, no-argument launch as an autosaving untitled Markdown draft, and per-file window placement with a footer tint picker. |
| [`hotkey.cs`](hotkey.cs) | A Windows hotkey manager: bind a global key to an app, optionally capturing the foreground selection first. |
| [`kanban.cs`](kanban.cs) | A native board and calendar over one JSON file, with optional Git sync, Microsoft 365 sign-in and subscribed ICS calendars. |
| [`theme-generator.cs`](theme-generator.cs) | A theme generator: every design token CUI draws with — radii, control heights, the type scale, motion, all 34 palette colours with their alpha, the four tones and the six shadow layers — edited live beside a preview of the controls that carry them, with the window's own backdrop, opacity and caption, and the state copied out as `CuiAppOptions` and `Design.Apply(ui)` C#. Publishes to one self-contained executable. |
| [`rtl.cs`](rtl.cs) | A Persian, right-to-left reference app: mirrored dashboard, forms, Persian date names, searchable orders table, Persian shaping and mixed bidi. References the CuiSharp source project directly and loads a Persian face (`CUISHARP_RTL_FONT` or the system fallback). |

The packaged samples that display names or paths from the machine call `ui.UseSystemFontFallbacks()` every frame: the bundled faces are Latin, and a
folder name, a download name, a music tag, a file path or an app name can be written in any script — or carry an
emoji — so
the apps install the faces the machine has instead of drawing those glyphs as nothing. Asking is
pixels, so the search runs on the pool: the first frames draw every label in the bundled faces, the
first frame after it lands installs the faces it found, and every call after that is a cached read
returning the count, so there is no flag to keep.

## Run

```sh
dotnet run disk.cs
dotnet run stock.cs
dotnet run music.cs
dotnet run download.cs
dotnet run file.cs
dotnet run hotkey.cs
dotnet run theme-generator.cs
dotnet run rtl.cs
```

`disk.cs` also takes folders: `dotnet run disk.cs -- <folder> [folder...]`.
`file.cs` takes the files to preview: `dotnet run file.cs -- <file> [more files...]`. With no path it opens a uniquely named untitled Markdown draft that autosaves under `<state>/CuiFile/drafts`. Leftover drafts restore on the next no-argument launch, while another running instance keeps its own draft; closing asks to save or discard only when an untitled document has changes.
`hotkey.cs` is Windows-only: a global hotkey is a RegisterHotKey, and no other platform offers one.

## Publish

Each publish leaves one native executable beside its source, with no .NET runtime on the target:

```sh
dotnet publish xxx.cs -c Release -o .
```

## Drive a published build headlessly

```sh
dotnet publish disk.cs -c Release -p:CuiSharpHeadless=true -o artifacts/disk
dotnet cui session --app artifacts/disk/disk --script steps.txt
```

The published app is `disk.exe` on Windows and `disk` elsewhere. A published build can be inspected
at any viewport, with its state kept away from the real profile:

```sh
dotnet cui png shot.png --app artifacts/disk/disk --size 420x720
dotnet cui png shot.png --app artifacts/disk/disk --sizes 420x720,1180x820
dotnet cui tree --app artifacts/disk/disk --state artifacts/cui-run
```

The apps read `CUISHARP_STATE_HOME`: `music` uses `<root>/CuiMusic`, `download` uses
`<root>/CuiDownload`, `file` uses `<root>/CuiFile`, and `stock` uses `<root>/GlobalMarketCap`. `CUISHARP_VIEWPORT` is read by the
library itself, so `--size` reports the viewport it really used whatever the sample references.

`dotnet cui` is the companion tool (`dotnet tool install -g CuiSharp.Tools`). Every app repeats the
full recipe at the top of its file:

```text
dotnet cui tree                  the controls the last frame drew
dotnet cui click Up              click one, print the frame it produced
dotnet cui png shot.png          that frame as a PNG
dotnet cui docs read live-debugging
dotnet cui session --script steps.txt
```

Use `dotnet tool update -g CuiSharp.Tools` to keep the tool current. `--script` works in every
shell; a POSIX shell can still pipe the same file into `dotnet cui session` if it prefers.

`#:package` and the tool are versioned separately: a sample always builds against the latest
published package, while the tool only changes when you update it.

## F# weather widget

[`Weather/Weather.fs`](Weather/Weather.fs) is a weather widget written in F#;
[`Weather/Weather.fsproj`](Weather/Weather.fsproj) is a standalone project using
the `CuiSharp` NuGet package `1.6.0`. It reads Open-Meteo (no API key) and caches the
last response, so it paints before the network answers.

```sh
dotnet run --project Weather/Weather.fsproj
dotnet publish Weather/Weather.fsproj -c Release -r win-x64 -o Weather
```
