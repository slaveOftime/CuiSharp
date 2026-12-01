# What a binary costs

A CuiSharp app publishes as one NativeAOT executable. This page says what is inside it, which
lever moves the size, and what the package now does about it. Every number is measured by
`tools/size-report.ps1` on one Windows machine (win-x64, stripped). The historical profile study
used CUI 1.3.1; the 0.5.0 snapshot below uses CUI v1.5.0 (`f9597a3`). Treat absolute values as indicative,
and do not attribute a difference across revisions to a single build switch.

```sh
pwsh tools/size-report.ps1 -All              # every shape, both widths
pwsh tools/size-report.ps1 -All -Csv .tmp/size.csv
```

## Where the bytes go

A minimal app — a column, a heading, a button, a line of text — publishes at **1 181 184 B**:

A hello world with no CuiSharp reference is **870 912 B**, roughly 74% of that size. The
remaining **305 152 B** is the incremental cost of this app over that floor, not a linker-derived
split between native and managed code. The historical native-section study below predates this pin.

## What the package ships

`build/CuiSharp.Size.targets` decides what a published binary contains. Its switches apply to a
**self-contained AOT publish** and nothing else, because that is the only build whose size is a
product: `dotnet run` keeps the headless channel and the framework's exception messages.

| Property | Default | What it does |
|---|---|---|
| `CuiSharpSizeProfile` | `true` for an AOT publish | the diagnostic switches below, as a set |
| `CuiSharpHeadless` | `false` for an AOT publish, `true` otherwise | the protocol `dotnet cui` drives an app with |
| `CuiSharpLive` | `false` for an AOT publish, `true` otherwise | the live named-pipe channel; runtime opt-in is still required |
| `CuiSharpVerboseErrors` | `false` | keeps framework exception messages and stack traces |

The set also turns `DebuggerSupport` off, which drops the debug header an AOT binary otherwise
exports on every platform. It is not part of `CuiSharpVerboseErrors`: that one is about what an
exception says, not about whether one can be stepped through on a machine that is not the user's.

`PublishAot` alone would be the wrong signal: the file-based app shape sets it for `dotnet run`
too, and compiling the channel out there would take the protocol away from the shortest way of
trying an app. The profile wants `PublishAot` **and** a `RuntimeIdentifier`.

What it is worth, same app, same native library. The "before" column is the app as 0.3.1 published
it, so it predates both changes in this release; `tools/size-report.ps1 -Widths before` measures only
the switches, and prints 1 474 048 B for `MIN`, because the `ScopeEnds` fix is in the source either
way:

| App | Before the profile | Shipped |
|---|---|---|
| minimal app | 1 498 112 | 1 165 312 (−22.2%) |
| gallery, 29 pages | 3 167 232 | 2 954 752 (−6.7%) |
| `dotnet new cui-app`, published | — | 2 282 496 |
| `dotnet new cui-mini`, published | — | 1 198 080 |

Those are historical profile measurements, not a same-library comparison with 0.5.0.
The current shipped snapshot is:

| App | 0.6.0-preview.5, shipped |
|---|---|
| minimal app | 1 205 248 B |
| gallery, 33 pages | 3 461 120 B |
| `dotnet new cui-app`, published | 2 343 424 B |
| `dotnet new cui-mini`, published | 1 417 728 B |

The file-based template grew 16 384 B in preview.3 when it started drawing its own title bar
(`Backdrop`, `TitleBarDragRegion`, `TitleBarButton`), which is the same surface the gallery uses
and the reason its row moves while `MIN` moves 512 B. Its pin is `#:package CuiSharp@*`, so a
scaffold of a *preview* template restores the latest stable and will not compile until it is
generated with `--CuiSharpVersion`; that is the documented meaning of `@*`, and the row above is
measured with the pin.

Rows are one machine's coherent set, this one. The narrative above carries the
`6864776` numbers from the machine that measured the bump itself; between two
SDK 11 installs the same rows differ by a few KB (the gallery 6 656 B, CHART
1 536 B), which is why ceilings leave room and the snapshot is re-measured per
release rather than copied forward.

The `8c8ff45` preview pin, measured the same way on this machine:

| Shape | Shipped | Budget |
|---|---|---|
| `.NET` floor (no CuiSharp) | 870 912 B | 900 000 B |
| `MIN` | 1 205 248 B | 1 210 000 B |
| `TABLE` | 1 212 928 B | 1 220 000 B |
| `CHART` | 1 262 592 B | 1 270 000 B |
| `FORM` | 1 242 112 B | 1 250 000 B |
| `RICH` | 1 270 272 B | 1 275 000 B |
| gallery, 33 pages | 3 461 120 B | 3.40 MiB |
| `dotnet new cui-app`, published | 2 331 648 B | — |
| `dotnet new cui-mini`, published | 1 396 736 B | — |

Every shape grew against the `6864776` set: `MIN` by 6 144 B, `CHART` by 6 656 B, the gallery by
4 608 B. The preview adds the board, backdrop, focus and title-bar surface in one pin, so these
increments are the pin's cost as a whole and not any one feature's. No ceiling moved for the
preview pin itself, but the `c245807` follow-up added 4 096 B to every shape (`MIN` 1 190 912 →
1 195 008 B, `CHART` 1 247 232 → 1 251 840 B — the same increment, so it is CUI's core, not a
chart-specific cost), and 1 840 B of that carried `CHART` over its 1 250 000 B ceiling. The ceiling
moves to 1 255 000 B, and the `cac9b7d` pin then added about 10 KB to every shape at once
(`MIN` 1 195 520 → 1 205 248 B, `CHART` 1 251 840 → 1 262 592 B), so every ceiling moves 10 000 B
with it — `CHART` 15 000 B, the chronic grower — and the gallery's from 3.30 to 3.40 MiB. These are
preview-branch costs: stable 0.6.0 verifies against official v1.6.0 and either buys a trim win or
records the acceptance again.

The boards gallery page, measured with the same script: the gallery publishes at **3 446 784 B** with
thirty-three pages, 69 632 B more than the thirty-two-page row above, and the other shapes re-measured
within a few KB of their rows (`MIN` 1 191 912 B, `TABLE` 1 199 104 B, `CHART` 1 247 232 B, `FORM`
1 227 264 B, `RICH` 1 255 424 B). No ceiling moved; `CHART` still has the least headroom.

The cross-revision gallery growth includes native and managed changes together, not the cost of
any one feature or the size profile's effectiveness. The gallery drawn today measures 3 372 544 B:
the only change since 0.5.0 is its Draw installing the system font fallbacks, and the same commit
published without that call measured 3 211 264 B, so the face lists and the probe are the whole
154 624 B; the `6864776` pin added 6 656 B of native title-bar code to that. The file-based app
(`dotnet new cui-mini`, published) measures 1 391 616 B, 3 072 B more than at `f9597a3` for the same
reason. [PERFORMANCE.md](PERFORMANCE.md) carries the ceiling that follows from it.

The CHART row measures 1 242 624 B at the `6864776` pin, against 1 239 552 B at `f9597a3` on the same
machine — 448 B under this ceiling before the bump and 2 624 B over it after. The cause is measured,
not guessed: `MIN` grew by the same 3 072 B (1 182 720 → 1 185 792 B), so the increment is in CUI's
native code that every app links (the title-bar work in the core), not in the managed surface a
chart app uses. The ceiling moved from 1 240 000 B to 1 250 000 B for it, to 1 255 000 B when the `c245807`
follow-up added 4 096 B to every shape, and to 1 270 000 B with the `cac9b7d` pin's wholesale move;
it remains the tightest of the six rows.
0.4.6 reworks the templates to teach one interaction end to end, and the two template rows moved in
opposite directions then: the scaffolded app lost 43 008 B to the simpler pages it now shows, while
the file-based app gained 178 176 B because its example is now a `Mutation` — a three-second delay
with a spinner — and background work brings the async machinery and the thread pool into the
executable. The teaching example is the cost, not the framework: an app that never starts
background work pays nothing of it.

System-font fallbacks read their candidate files through a read-only memory mapping instead of
copying them, which is what a 19 MB `.ttc` collection costs in a running app. In the executable
that cost 512 B on `MIN` when it was authored; 3 072 B on a published `cui-mini` where the change
was written — the reach `System.IO.MemoryMappedFiles` gives the trimmer. The gallery and the
scaffolded app were byte-identical, and the mini measured byte-identical on the machine that
produced that table: template-row bytes move by a few KB across SDK versions, the same tolerance
the name-in-the-binary rows above carry. Measured runtime goes the other way: an idle disk app at
200 % scaling held
76.8 MiB of private working set when every chosen face was copied against 26.3 MiB mapped, with
the same scripts installed.

Nearly all of it is the headless channel: `System.IO`, `Console`, `Encoding` and the reflection
over an enum the command lexer reads arrive with it, and a switch only removes them when the
trimmer knows the answer at build time. The rest is `StackTraceSupport` and
`UseSystemResourceKeys`, which rewrite framework exception messages, plus telemetry and
hot-reload metadata that a shipped app never reads.

The two template rows carry the app's own name and version inside the executable, so `-n` moves them
by a few hundred bytes; the mini template sets the properties that keep that publish to one file.
Both now also embed the template's demo .ico, which adds the 34 494 B of the icon plus a few
kilobytes of resource directory to the executable.

`dotnet cui` passes `-p:CuiSharpHeadless=true` to the builds it runs itself, and says so when a
**published** app has no channel: publishing one for a tool to inspect needs the same property.
For live-window attach, publish with `-p:CuiSharpLive=true`, then enable the listener at runtime
with `--live`, `CUISHARP_LIVE=1`, or `CuiAppOptions.LiveAttach`. Both IPC channels are excluded
from an ordinary AOT publish; merely not opening a listener does not let the trimmer remove it.

## What a feature costs

Difference from the minimal app on the shipped width — the same frame plus one widget family:

| Added | Cost |
|---|---|
| a table with eight rows | +7 168 B (0.6%) |
| a line chart, 200 points | +56 832 B (4.8%) |
| an inline edit, a checkbox, a slider | +36 352 B (3.1%) |
| Markdown and a code block | +65 536 B (5.5%) |

**A feature costs tens of kilobytes, not hundreds.** An app that uses a table and a chart pays about
3% over one that does not, which is why the work in this release was about the floor and not about
widgets.

## And what the native library costs

In the historical CUI 1.3.1 section study, the archive was 1 372 KB across 58 translation units; the biggest are the embedded font
blob (94 KB of `.rdata`), then `cui_viz` 83, `cui_pickers` 56, `cui_emoji` 56, `cui_image` 49,
`cui_devtools` 49, `cui_flame` 44, `cui_text` 44.

But the archive is not what ships. CUI compiles with `/Gy /Gw` and the ILC link runs
`/OPT:REF /OPT:ICF`, so `cui.lib` is a catalogue and the linker keeps only the functions the app
reaches. A minimal app links **280 KB of it, from 14 translation units** — 20% of the archive — and
that set is the minimum: `cui_font_data` 94, `cui_text` 39, `cui_render_sw` 32, `cui_layout` 21,
`cui_core` 14, `cui_draw` 13, `cui_overlay` 11, `cui_theme` 10, `cui_render_gl` 9, `cui_widgets` 9,
`cui_app_win32` 8.5, `cui_nodes` 7, `cui_app` 5, `cui_inflate` 4.

So a second package that linked only the basic widgets would not have made a binary smaller. CUI
1.3 added twenty components and about 5 000 lines of C; the minimal app above did not grow a byte,
because nothing calls them.

## The one place where a widget used to cost its neighbours

`LayoutScope.Dispose` used to call `ScopeEnds.Close(ui, kind)` — one `switch` naming all 39
`*_end` functions. Every app that opened a box therefore rooted every container's end function, and
the linker pulled the translation unit each one lives in: `cui_pickers` (16 KB), `cui_dock` (3 KB)
and the rest arriving in an app that asked for none of them. A reduced archive could not even link
until the switch was limited, which is how the dependency was found.

The generator now takes the end function at the call site — `new LayoutScope(ui.Handle,
&Native.BoxEnd, "Box", o.Id)` — so an end function is reachable exactly when the wrapper that calls
it is, which is the rule the rest of the binding already follows. Worth **−24 064 B** on the minimal
app, and **−2 048 B** on the gallery when it was thirteen pages: the more an app draws, the less
there is left to drop, which is why the size profile further down is what a full gallery notices.

## Still open

- **The fonts.** 94 KB, 8% of a minimal app, is the one large unconditional blob in the archive.
  `CUI_DEFAULT_FONTS=OFF` removes it and the Inter/Geist/Lucide glyphs with it; CUI has no
  system-font fallback, so an app that takes that deal ships or loads its own faces. That is an
  app's decision (branding, licensing), not a tier.

## Budgets

`tools/budget-check.ps1 -SizeCsv` reads these ceilings, so the gate and the table cannot disagree.
Each one is a round number about 3% above the measurement, which leaves room for a compiler or
linker patch and none for a new component quietly arriving in every app.

| Shape | Ceiling | What it is |
|---|---|---|
| `hello` | budget 900 000 B | the .NET AOT floor with no CuiSharp reference at all |
| `MIN` | budget 1 210 000 B | a column, a heading, a button, a line of text |
| `TABLE` | budget 1 220 000 B | MIN plus a table with eight rows |
| `CHART` | budget 1 270 000 B | MIN plus a line chart of 200 points |
| `FORM` | budget 1 250 000 B | MIN plus an inline edit, a checkbox and a slider |
| `RICH` | budget 1 275 000 B | MIN plus Markdown and a code block |

Every pull request measures the floor and the gallery (`hello`, `MIN`, and the gallery's own row in
[PERFORMANCE.md](PERFORMANCE.md)); every shape, with `-RequireAll` so a shape that stopped being
measured fails instead of passing quietly, is the on-demand `budget` job.

```sh
pwsh tools/size-report.ps1 -All -Widths shipped -Csv artifacts/size.csv
pwsh tools/budget-check.ps1 -SizeCsv artifacts/size.csv -RequireAll
```

## Reproducing the numbers

`tools/size-report.ps1` builds `tools/size-matrix` (five app shapes, one per widget family) and
prints the tables above. It imports `build/CuiSharp.Size.targets` rather than restating the
switches, so it measures the profile that ships. The native library must already be built
(`pwsh native/build-native.ps1`); the script does not rebuild it.

The archive breakdowns come from a link map: publish with `-p:IlcGenerateMapFile=true` and read
`obj/Release/net10.0/<rid>/native/<assembly>.map.xml` for the managed side, or add
`<LinkerArg Include="/MAP:$(MSBuildProjectDirectory)\aot.map" />` and read the `cui:*` objects for
the native side.
