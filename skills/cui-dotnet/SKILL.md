---
name: cui-dotnet
description: Build native desktop UI in C# with CuiSharp, an immediate-mode binding over CUI, a C99 UI library. Use for any C# desktop window, form, dashboard, table, chart, dialog, custom control, or headless UI test that should avoid XAML, WinForms, WPF, Avalonia or a web view.
---

# CuiSharp — writing UI in C#

CuiSharp draws its own widgets through OpenGL or a software rasterizer: no XAML, no data binding,
no visual tree. `net10.0` and up.

Use it when the app is a desktop window with forms, tables, dashboards or charts, and you want one
small native executable and no managed UI framework. Do not use it for a website, a mobile app, or
a UI that needs an accessibility tree (CUI publishes none).

## Contents

1. [The one rule](#the-one-rule) · [A whole app](#a-whole-app) · [Cheat sheet](#cheat-sheet)
2. [Frame-local types](#frame-local-types-and-text) · [Containers](#containers-are-using-scopes) ·
   [Sizing](#sizing) · [Layout model](#the-layout-model) · [Options](#options-are-structs-of-fields) ·
   [Colours](#colours-come-from-the-theme)
3. [State in `ref`](#state-goes-in-ref) · [Grid state](#grid-state-and-value-selection) ·
   [Conditional containers](#containers-that-may-be-closed) · [Custom controls](#custom-controls) ·
   [Long series](#long-series-and-live-data)
4. [Pitfalls](#pitfalls) · [Async work](#async-work) · [Renderer](#where-it-renders) · [Keyboard](#keyboard) ·
   [Theming](#theming) · [Translation](#translating-the-date-names) · [Design rules](#design-rules)
5. [How to work on a UI](#how-to-work-on-a-ui) · [Testing](#testing-without-a-window) ·
   [Frame numbers](#frame-numbers) · [Driving a real app](#driving-a-running-app) ·
   [Roles and ids](#roles-values-and-stable-automation-ids) ·
   [Headless viewports and readiness](#headless-viewports-state-and-readiness) ·
   [Publishing for size](#publishing-for-size) · [Widget behaviour](#widget-behaviour) · [Files](#files)

## The one rule

**Rebuild the entire UI every frame, top to bottom, in call order.**

No handles, no properties to set later, no invalidation. To change something, change a variable and
draw again. Conditional UI is an `if`; a list is a `for`.

## A whole app

For a file-based C# app: install `CuiSharp.Templates`, then `dotnet new cui-mini -n demo1`
and `dotnet run demo1.cs` — a JIT build of one file, so a second or two. This creates
`demo1.cs` and a demo icon `demo1.ico` in the current directory, without a new folder; replacing
the .ico and rebuilding changes the exe and window icon. Add `-o <folder>` only for a separate
output directory. `dotnet publish demo1.cs -c Release -p:DebugType=none -o .` writes one native
binary beside the source, needing no .NET on the target machine. Set `DebugType=none` only when
publishing without symbols: `dotnet watch run demo1.cs` needs development symbols for hot reload.
The generated file uses `#:sdk CuiSharp@<version>`, the package's MSBuild SDK pinned to the
template's version; pass `--CuiSharpVersion <version>` to the template to choose another. The same
file can also run or publish for the browser with `-p:CuiTarget=netwasm` or `-p:CuiTarget=wasm`.
Use `cui-app` instead for a solution with components, services and tests.

```csharp
using CuiSharp;

int clicks = 0;
return CuiApp.Run(new CuiAppOptions { Title = "Notes", Width = 900, Height = 600 }, ui =>
{
    using (ui.Column(new Box { Pad = 24, Gap = 12 }))
    {
        ui.Heading("Notes", 1);
        foreach (var note in notes)
            ui.ListItem(note.Title, new ListItemOpts { Subtitle = note.When });
        if (ui.Button("Add note", new ButtonOpts { Variant = ButtonVariant.Primary }))
            notes.Add(new Note("Untitled", "just now"));
    }
});
```

`CuiApp.Run` creates the window, owns the message loop and calls the lambda once per frame until
the window closes. An idle window uses no CPU.

For pages and dependency injection, use `CuiApplication`. Background operations also work without DI:

```csharp
var builder = CuiApplication.CreateBuilder(args);
builder.Services.AddSingleton<TodoService>();
builder.Services.AddSingleton<TodoPage>();
builder.Window.Title = "Todos";
using var app = builder.Build();
return app.Run<TodoPage>();
```

### Custom title bar

```csharp
return CuiApp.Run(new CuiAppOptions { Title = "Notes", CustomTitleBar = true }, ui =>
{
    ui.TitleBar("Notes");
    ui.Label("Your notes go here.");
});
```

Draw the bar once at the top of every frame. On Windows the option removes the system caption and
`ui.TitleBar` *is* the window's title bar: its title and empty space move the window, a double click
maximizes it, and minimize, restore and close are CUI's own buttons — the maximize button also opens
the Windows 11 snap layouts. Elsewhere, and headless, the same bar draws without window buttons
beside the system caption.

To put a title bar around your existing toolbar, open a scope and draw the controls in the order
and layout you want. Put `ui.Spacer()` where the bar should grow; there is no implicit spacer.

```csharp
using (ui.TitleBar("notes-header", "Notes", new TitleBarOpts { Icon = Icons.FileText }))
{
    if (ui.Button("Back", new ButtonOpts { Size = ControlSize.Sm })) GoBack();
    ui.Spacer();
    if (ui.Button("Save", new ButtonOpts { Size = ControlSize.Sm })) Save();
}
```

The native title and icon precede the body. Pass `title: default` to place your own title among the
controls. CUI places window buttons at the end and handles dragging and occlusion; app controls
remain clickable. For up to four adjoining, non-nested segments, give each a distinct ID and set
`NoWindowButtons = true` on all but one. The bar belongs to the frame that drew it: without a bar,
there is no app-drawn caption or buttons. `ui.Disabled` disables controls, not native caption
dragging. Check `ui.HasCustomTitleBar` if the layout should differ when the system owns the caption.

To migrate from `leading:` and `trailing:`, place those controls in the `using` body and add a
spacer explicitly if you want them separated.

For a layout that needs its own drag regions, button order, or button styling, use the same
`CustomTitleBar = true` option with the lower-level primitives:

```csharp
using (ui.Row(new Box { Width = Size.Fill, Height = 36, PadX = 8, Gap = 4 }))
{
    if (ui.Button("Back", new ButtonOpts { Size = ControlSize.Sm })) GoBack();
    using (ui.TitleBarDragRegion(new Box { Dir = Dir.Row, Width = Size.Fill, Height = Size.Fill, Clip = true }))
        ui.Text(documentName, new TextOpts { Width = Size.Fill, NoWrap = true });
    ui.TitleBarButton(WindowButton.Minimize);
    ui.TitleBarButton(WindowButton.Maximize);
    ui.TitleBarButton(WindowButton.Close, new ButtonOpts { Variant = ButtonVariant.Danger, Size = ControlSize.Sm });
}
```

Keep interactive controls outside drag regions. Use `ui.Disabled(overlayOpen)` around the composed
chrome when a modal overlay should block it; unlike the native title bar, these drag regions do not
infer overlay occlusion. You can combine a native segment and composed chrome in separate areas of
one window, but supply only one set of window buttons. Resize borders and native hit targets take
priority. On headless surfaces and off Windows, a drag region behaves like `ui.Box` and the
composed window buttons are omitted. While fullscreen, both native and composed title bars use the
maximize button to restore the window; drag regions become ordinary layout and no button offers
Snap Layouts. The explicit `WindowButton.Restore` is also available while fullscreen.

### Window background

```csharp
return CuiApp.Run(new CuiAppOptions { Backdrop = Backdrop.Window, CustomTitleBar = true }, ui =>
{
    ui.TitleBar("Notes");
    ui.Label("The desktop shows through the window's material, not through the text.");
});
```

`Backdrop` asks for the material behind the window: `Window` (Mica on Windows), `Sidebar` (Mica Alt),
`Popover` (Acrylic), `Blur` and `BlurAlways`, or `Translucent` — where `Opacity` (0 transparent, 255
opaque) decides how much desktop shows. Backends that cannot provide one leave the window opaque, so
`ui.Window?.Backdrop` (or `app.Backdrop`) reports what was applied rather than echoing the request,
`SetBackdrop(...)` / `Opacity` change it later on the window thread, and `SetCustomTitleBar(...)`
switches between the system caption and the app-drawn bar while the window lives (`ui.HasCustomTitleBar`
and `CustomTitleBar` report which is in use). On Windows 11 22H2+ the software composition path keeps
the native caption, border and shadow across every role, including `BlurAlways` on .NET's default MTA
thread; on the legacy layered fallback, `Translucent` and `BlurAlways` have no system caption, so set
`CustomTitleBar` and draw `ui.TitleBar` there.

An app that opens with `Backdrop.None` uses the lighter legacy path and pays no composition memory.
If it will switch to `Translucent` or `BlurAlways` later and wants the native border, shadow and
caption to survive, set `RuntimeBackdropSwitching = true` when creating the window; it then stays
composed for its whole life. Set it only when the switch can actually happen.

A material is drawn behind the window, so it shows only where the app leaves the background clear.
Windows replaces `Window`, `Sidebar`, `Popover` and `Blur` with a neutral colour while the window is
inactive — its own policy, not a CUI setting — while `BlurAlways` and `Translucent` keep showing
through when unfocused: `bool keepClear = ui.Window?.Backdrop is Backdrop.BlurAlways or Backdrop.Translucent; Bg = ui.IsWindowFocused || keepClear ? Color.Transparent : Color.Background`.
On a material, `CustomTitleBar` draws only the app's bar: CUI keeps the frame's sizing metrics and
drops the system caption.

### Remembering the window

`WindowPlacementStore` keeps the size, the place and the maximized state in a small file and hands
them back the way `CuiAppOptions` takes them:

```csharp
using CuiSharp.Hosting;

WindowPlacementStore placement = new(Path.Combine(folder, "window.txt"));
return CuiApp.Run(new CuiAppOptions
{
    Width = 900,                       // a first run, before anything is saved
    Height = 600,
    Placement = placement.Placement,   // size, place, monitor and maximized state
    Closed = placement.Closed,         // saved before CUI frees the window
}, ui =>
{
    placement.Observe(ui);
    ui.Label("Your notes go here.");
});
```

### Fullscreen and window handles

A window goes fullscreen with `ui.Window?.Fullscreen()` (or `app.Fullscreen()` on a `CuiApp`), comes back with
`Restore()`, and reports its live state through `IsFullscreen` (read back from the window manager,
so F11 is `IsFullscreen ? Restore() : Fullscreen()`). `CuiAppOptions.Fullscreen` opens fullscreen at
creation — it is applied when the window is shown, so it does not combine with `Hidden = true`. A
placement saved while fullscreen holds the size and place underneath it. `ui.Window?.NativeDisplay`
(`CuiApp.NativeDisplay`) is the borrowed X11 `Display *` or Wayland `wl_display *` (0 elsewhere; never
close it), and `ui.Window?.SetSoftwareThreads(n)` changes the software renderer's thread count on a
window (1..32, ignored on GPU renderers).

`Closing` can veto a close at the next frame boundary on every desktop backend (including CUI's
own title-bar close button), and `Closed` hands over the final placement after teardown; `Monitors` answers which
display a window is on (Windows today), and `ui.Window?.Monitor` is the one this window is on.
`ui.Window?.Center()` puts the content in the middle of that display's work area, and
`Center(monitor)` targets another `MonitorInfo`. A placement's fields are not all one unit — `X`/`Y`
are pixels on Windows, `Width`/`Height` are points — so read `dotnet cui docs read hosting` before
converting one. A second top-level window is a second `CuiApp.Run` on its own thread; see
[Hosting: A second window](hosting.md#a-second-window) for the handoff and teardown pattern.

## Cheat sheet

| I want to… | Call |
|---|---|
| open a window, one callback per frame | `CuiApp.Run(options, ui => …)` |
| a DI-hosted app with pages | `CuiApplication.CreateBuilder(args).Build().Run<TRoot>()` |
| stack children / place them side by side | `using (ui.Column(box))`, `ui.Row(box)`, `ui.Box(box)` |
| a card, a scroll area, a grid | `using (ui.Card(new() { Id = "x" }))`, `ui.Scroll(...)`, `box.Dir = Dir.Grid` |
| a button that reports a click | `if (ui.Button("Save")) Save();` |
| a text field | `ui.Input("id", ref name, new InputOpts { Label = "Name" })` |
| a checkbox, switch, slider, tabs | `ui.Checkbox(l, ref b)`, `ui.Switch`, `ui.Slider(l, ref f, 0, 100)`, `ui.Tabs(id, names, ref i)` |
| a chart over a live feed | `ui.LineChart(id, series, new ChartOpts { Height = 300 })` (decimates for you) |
| a million rows | `ui.VirtualList(id, count, rowHeight, height, out first, out last)` |
| a custom drawing | `ui.Canvas(id, w, h, (paint, box) => …)` or an `extension(Ui ui)` control |
| a dialog / menu / popover | `using var d = ui.Dialog("Title", ref open); if (d) { … }` |
| a shortcut | `if (!ui.WantsKeyboard && ui.Shortcut(KeyMods.Primary, Key.K)) …` |
| async work from a click | `_mutation.Run()` and draw `_mutation.IsRunning` |
| a page that changes by itself | `WantsFrames => true` on the component, or `ui.RequestRedraw()` |
| to look at the frame without a window | `TestApp.Start(page)` · `dotnet cui tree` |
| per-widget scratch that survives frames | `ui.State<T>(id)` |
| the window centered on a display | `ui.Window?.Center()` or `Center(monitor)` |
| the window to reopen where it was | `WindowPlacementStore` (`Placement`, `Observe`, `Closed`) |

## Frame-local types and text

`Ui`, `LayoutScope`, `OpenScope` and `UiText` are `ref struct`. They cannot be fields, captured by a
lambda, or used across an `await`. Store app state, never UI.

Every text argument takes `UiText`, so one method serves strings, UTF-8 and interpolation. Numeric
interpolation formats into the frame arena: no managed string, no boxing.

```csharp
ui.Text("Saved");
ui.Text("Saved"u8);
ui.Text($"Clicked {count,6:D3} times");
```

Never keep a `UiText` for the next frame. A default or destroyed `Ui` is not a drawing context.
Windows, surfaces and native UI state are accessed on their owning thread; publish background data
through an operation. `RequestClose` is the explicitly thread-safe window request. There is no
`Textf` method.

## Containers are `using` scopes

Every `_begin`/`_end` pair is a stack-only scope, so `using` closes it even when the body throws.
`LayoutScope` always opens; `OpenScope` opens conditionally.

```csharp
using (ui.Column(new Box { Pad = 16, Gap = 8 }))
using (ui.Row(new Box { Gap = 8 }))
{
    ui.Button("Cancel");
    ui.Button("Save", new ButtonOpts { Variant = ButtonVariant.Primary });
}
```

`Box` carries layout for `Column`, `Row` and `Box`: `Width`, `Height`, `MinWidth`/`MaxWidth`,
`Pad`, `PadX`/`PadY`, `PadTop`/`Right`/`Bottom`/`Left`, `Gap`, `Align`, `Justify`, `Wrap`, `Bg`,
`Border`, `Radius`, `Dir`, `Columns` + `MinColumnWidth`, `ScrollX`/`ScrollY`, `Clip`, `Opacity`,
`Elevation`.

**`Card` or `Box`?** They are two different jobs, not two spellings of one:

| Use | When |
|---|---|
| `Box`, `Row`, `Column` | layout only: direction, size, padding, gap, scrolling, clipping, custom background/border/radius |
| `Card` | a themed surface at a real content boundary: surface colour, padding, gap, radius and elevation come from the theme; `Hoverable` lifts it and reports a click, `Selected` gives it the accent border, `Muted` drops the border |

`Card` deliberately has no `ScrollX`/`ScrollY`, `Clip`, `Bg`, `Border`, `Radius` or `Elevation`;
when a card has to scroll, put a `Scroll` (or a `Box` with `ScrollY`) inside it. Do not put a card
inside a card; use a `Box` with a hairline for the inner grouping.

```csharp
using (var card = ui.Card(new(pad: 16, gap: 12, width: Size.Fill), out bool clicked))
{
    ui.Heading("Deploy", 2);
    ui.Text("Production, two regions");
    if (clicked) Open();
}
```

## Sizing

```csharp
new Box { Width = Size.Px(240) }        // fixed, in points
new Box { Width = Size.Fill }           // fill the parent
new Box { Width = Size.Percent(50) }    // 0..100 of the parent
new Box { Width = Size.Fit }            // as wide as the content
new Box { Width = Size.Grow(2) }        // fill, with twice the share of Grow(1)
```

A component that sizes itself (`Button`, `Badge`, `Heading`) takes no size. A component that fills
space (`Table`, `Chart`, `VirtualList`, `Canvas`) needs one: `Height = Size.Px(300)` or
`Size.Fill`.

A `Size` can be inspected without reaching into CUI:

```csharp
size.IsFit      size.IsFill     size.IsFixed    size.IsPercent
size.TryGetPoints(out float points)
size.TryGetPercent(out float percent)
```

`IsFill` is true for `Fill` and every `Grow(weight)`; `TryGetPoints` succeeds only for a fixed size,
and `TryGetPercent` only for a percentage. `ToString()` prints `Fit`, `Fill`, `240px` or `50%`.

## The layout model

CUI lays out the boxes you described once per frame, after your body has run. It is a small,
predictable subset of flexbox: children size themselves from their content, `Size.Fill` and
`Size.Grow(n)` share whatever is left, and a fixed size never shrinks. When children want more
space than there is, flexible children shrink down to their minimum content — the longest word for
wrapping text, an ellipsis for single-line text. Components with a default width (selects, the
pickers, `ui.Number`, the shortcut recorder) take that width when there is room and shrink to fit
a narrower column; pin one with `Size.Px`.

Alignment has defaults, and they are usually right:

- **Columns stretch** their children to the full width — paragraphs wrap, inputs and cards fill.
- **Rows center** their children vertically.
- Components with an intrinsic size (`Button`, `Badge`, `Switch`, an avatar) never stretch: in a
  column they sit at the start; in a row they follow the row's alignment.

`Align.Default` means exactly that. `Align.Start`/`Center`/`End`/`Stretch` override it on the cross
axis; `Justify.Start`/`Center`/`End`/`Between`/`Around` distribute the children on the main axis.
Center one thing by giving its parent both:

```csharp
using (ui.Column(new Box { Width = Size.Fill, Height = Size.Fill,
                           Align = Align.Center, Justify = Justify.Center }))
{
    ui.Spinner(24);
}
```

A content column that fills a narrow window and stops growing on a wide one:

```csharp
using (ui.Row(new Box { Justify = Justify.Center }))
using (ui.Column(new Box { Width = Size.Fill, MaxWidth = 920, PadX = 40, Gap = 20 }))
{
    ui.Heading("Settings", 1);
}
```

Three spacing helpers: `ui.Spacer()` is a flexible gap that pushes what follows to the end,
`ui.Gap(24)` is a fixed gap, and `ui.Separator()` draws a hairline — horizontal in a column,
vertical in a row.

**Grids.** `Dir = Dir.Grid` places children in equal columns, row by row. Each row is as tall as
its tallest child and children stretch to fill their cell. Add `MinColumnWidth` and the grid picks
its own column count — as many columns of at least that width as fit, never fewer than one — which
is the one line that makes a metric strip work from a phone to a wide monitor:

```csharp
using (ui.Box(new Box { Dir = Dir.Grid, Columns = 4, MinColumnWidth = 180, Gap = 16 }))
{
    ui.Metric("Revenue", "$64,210", new MetricOpts { Delta = 12.4f });
    ui.Metric("Customers", "2,040", new MetricOpts { Delta = 7.3f });
}
```

**Wrap.** `Wrap = true` on a row lets children that do not fit continue on a new line. Each line is
laid out like its own row — `Justify` applies per line — and `Gap` also separates the lines. A
child breaks onto the next line at its content width; a growing child breaks at its `MinWidth` and
then shares the free space on its line. That turns side-by-side panels into a stack below a width,
with no breakpoint code:

```csharp
using (ui.Row(new Box { Width = Size.Fill, Gap = 16, Wrap = true, Align = Align.Stretch }))
{
    using (ui.Card(new Card { Pad = 16, Width = Size.Grow(2), MinWidth = 320 })) Chart();
    using (ui.Card(new Card { Pad = 16, Width = Size.Grow(1), MinWidth = 260 })) Breakdown();
}
```

**Stacks.** `Dir = Dir.Stack` draws children on top of each other: `Align` places them
horizontally and `Justify` vertically — how a badge sits on an image.

**Scrolling.** `ui.Scroll` fills the remaining height of its parent, scrolls smoothly with the
wheel, and shows a thin scrollbar while scrolling or hovered near the edge.
`ScrollOpts { Horizontal = true }` scrolls both ways; `FadeEdges = true` fades the content at an
edge that has more to scroll instead of cutting it off. Jump with `ui.ScrollTo("messages", 0)`. To
keep a keyboard-selected row of any height in view, give the row an id and call
`ui.ScrollReveal("messages", rowId)` on the frame the selection changes — it scrolls the least
that shows the row, and does nothing before the first layout. For a long list, build only the
visible window: `ui.VirtualList(id, count, rowHeight, height, out first, out last)`.

**Split views.** Two panes with a divider that highlights on hover and drags:

```csharp
float ratio = 0.3f;
using (ui.Split("main", ref ratio, new SplitOpts { MinFirst = 220, MinSecond = 360 }))
{
    Sidebar();
    ui.SplitNext();
    Editor();
}
```

`SplitOpts { Vertical = true }` splits top and bottom. When both minimums cannot fit, the panes
share the space in proportion to what they asked for.

**Reading layout results.** Layout is computed at the end of the frame, and interaction uses the
previous frame's rectangles — invisible in practice, and what keeps every component a single
method call. To read a rectangle yourself, name the box (`Id = "preview"`) and ask after it:
`ui.RectOf("preview")` returns its `RectF` from the latest layout, and `ui.LastRect` is the
rectangle of the component drawn most recently.

**Responsive layout.** In order of preference: fill up to a width instead of fixing one; wrap rows
and `MinColumnWidth` grids for anything that reflows; and only where the structure itself must
change, read `ui.ViewportSize().X` and branch:

```csharp
bool narrow = ui.ViewportSize().X < 760;
using (ui.Row(new Box { Width = Size.Fill, Height = Size.Fill, Align = Align.Stretch }))
{
    if (!narrow) { Sidebar(); ui.Separator(); }
    Content(narrow);   // when narrow, a menu button opens the drawer instead
}
```

Most components already adapt to the space they get — tabs scroll sideways rather than truncate,
tables scroll once their columns would get too narrow, chart legends wrap — so branch only when
the layout cannot say it for you.

**Reading direction.** `Box.Direction` and `TextOpts.Direction` default to `Direction.Inherit`:
left to right, inherited down the tree. `Direction.Rtl` on the outermost container mirrors every
row, wrapped row, column, grid and stack inside it — start/end alignment and horizontal padding
follow the direction, vertical positions do not — and `Direction.Ltr` overrides an RTL parent.
For the whole app set `Direction.Rtl` once: `CuiAppOptions.Direction` on a window or headless run,
`CuiBrowserOptions.Direction` in the browser, or `direction:` on `CuiSurface.Create`,
`CuiSurface.CreateGpu`, `HeadlessApp.Start` or `TestApp.Start`. CuiSharp compiles CUI with
`CUI_TEXT_SHAPING`, so `Direction.Auto` picks the first strong character in descendant text and a
container's direction is the paragraph base for bidi text; single-line fields edit RTL and mixed
text by reading order. Load a face with the script's glyphs with `ui.UseSystemFontFallbacks()` or
`ui.LoadFont(...)`/`SetFont(...)` — the bundled faces are Latin-only. Layout mirrors, while code,
hex, numbers and components that draw their own axes keep left to right on purpose; text areas,
charts, gauges, the mixer and the node editor do not mirror yet. Draw calls stay in physical
coordinates (`DrawRect` x grows right in both directions).

## Options are structs of fields

One struct per component, named `<Component>Opts`, all-defaulted to CUI's own defaults. Its members
are public fields, so the object initializer is the whole API — there are no `init` accessors and
nothing to construct with a builder:

```csharp
ui.Button("Save", new ButtonOpts { Variant = ButtonVariant.Primary, Icon = Icons.Check });
```

## Colours come from the theme

Never hardcode a colour: tokens make light and dark work without a second palette.

```csharp
Color.Background, Surface, SurfaceMuted, Foreground, TextSecondary, TextMuted, Border,
      Accent, Danger, Success, Warning, Info
Color.Series(n)        // the six chart colours
Color.Rgb(0x7747ff)    // only for a user-chosen colour
```

A theme colour like `Color.Accent` is a **token**, not the RGB it will resolve to: CUI decides that
when it draws, so light, dark, accent changes and a `ThemeStyle` override all keep working.
`Color.IsToken` says which kind you have.

`WithAlpha` only changes a real colour. A token cannot be made translucent before it is resolved,
so `Color.Accent.WithAlpha(0.14f)` is still `Color.Accent`; resolve it in a frame first:

```csharp
Color tint = ui.TokenColor(Token.Accent).WithAlpha(0.14f);
using (ui.Box(new Box { Bg = tint })) { }
```

Outside a frame there is no theme to resolve against, so keep tokens opaque and let CUI draw them.

## State goes in `ref`

Password inputs and OTP fields remain in the semantic tree, marked `protected`, but expose no
recorded value—not even a mask or its length. The app still receives edits through its `ref string`.
`Date.Today` reads today's local date without a Ui; `Date` converts to/from `DateOnly` for model data.


```csharp
bool notifications = true;
float volume = 64;
int tab = 0;

ui.Switch("Notifications", ref notifications);
ui.Slider("Volume", ref volume, 0, 100, new SliderOpts { ShowValue = true });
ui.Tabs("tabs", tabNames, ref tab);
```

`Button`, `Checkbox`, `Switch`, `Chip`, `ListItem`, `MenuItem` return `bool`: true on the frame the
user acts. Editable text is a plain `string` by `ref` — CuiSharp keeps one unmanaged buffer per
widget id, encodes only when you assigned a different string, and decodes only on frames CUI reports
an edit.

```csharp
private string _name = "Maya Okafor";       // plain state

InputResult result = ui.Input("name", ref _name, new InputOpts { Label = "Full name" });
if (result.Changed) Save(_name);      // also .Submitted, .Focused, .Blurred, .Any
```

`TextArea`, `Search`, `TagInput` and `OtpInput` work the same way.

A widget that both moves state through a `ref` and reports what the user did returns the action as
an enum, never as an `int` that reads like the state: `ui.Tour(id, steps, ref step)` returns
`TourAction`, `ui.NowPlaying` returns `PlayerEvents`, `ui.ChatComposer` returns `ComposerEvents`,
`ui.ResponseActions` returns `ResponseEvents`, `ui.Comment` returns `CommentEvents`. Assign the enum
only if you want the action; the `ref` is the state.

## Grid state and value selection

Keep one `GridState` per grid, sized to the model. Its selection array must have at least one
entry per row; replace or resize it when the model changes, outside `Draw`.

```csharp
private readonly GridState _grid = new(100);

// Inside Draw: build only the visible range.
using var grid = ui.DataGrid("people", Columns, 100, _grid, new GridOpts { Height = 320 });
if (grid)
    for (int row = _grid.First; row < _grid.Last; row++)
    {
        ui.DataGridRow(row);
        ui.DataGridCellText(people[row].Name);
    }
```

`First`, `Last`, `Sort` and keyboard/header updates to `Selected`, `Cursor` and `Anchor` are
available as soon as the grid opens; row clicks are written back when the scope closes. The
callback form `ui.DataGrid(id, columns, count, state, DrawRows, options)` closes before it returns,
even if the body throws. Hoist the callback rather than making a closure per frame. The six-`ref`
grid API has been removed because its native storage did not survive rows.

A segmented control can also take a value: `if (ui.Segmented("mode", Modes, _mode) is { } next)
_mode = next;`. It returns `null` when nothing changed; the `ref int` form remains available.
Input record arrays (`QueryField.Choices`, `ApiEndpoint.Params`, `UptimeService.Days`,
`StackFrame.Source`, `FilterField.Options`) need no companion count: their native counts always
follow the current array length (null and empty mean zero). Counts on output records remain data.

### Reorderable lists

```csharp
using var list = ui.Reorder("tasks", order);
for (int position = 0; position < order.Length; position++)
    using (ui.ReorderItem(position)) ui.Text(tasks[order[position]].Title);
if (list.Finish()) SaveOrder();
```

`using` closes on every path; `Finish` reports the move once for that handle. Native commits moves
when the list opens, so `order` is updated before its rows draw. Nested lists finish in reverse
order; closed copies cannot close a later list. Do not retain a scope across frames.

## Containers that may be closed

Menus, popovers, dialogs, sheets, tables, trees and accordions return `OpenScope`. Guard the body
with `if (scope)`, or use the callback overload, which runs only when open and closes even on a
throw.

```csharp
using (var menu = ui.Menu("Options", new MenuOpts { Icon = Icons.Settings }))
{
    if (!menu) return;
    ui.MenuItem("Rename", new MenuItemOpts { Shortcut = "F2" });
    if (ui.MenuItem("Delete", new MenuItemOpts { Danger = true })) confirm = true;
}

using var dialog = ui.Dialog("Delete project?", ref confirm);
if (dialog)
    using (ui.DialogFooter())
    {
        if (ui.Button("Cancel")) confirm = false;
        if (ui.Button("Delete", new ButtonOpts { Variant = ButtonVariant.Danger })) Delete();
    }
```

`ui.Menu("Options", static body => body.MenuItem("Save"))` is the callback form, for when the body
is one expression.

The button a menu draws is a recorded control in its own right — `MenuButton "Options"`, named by
the menu's title, or by its tooltip when `IconOnly` — so it exists in the tree and in
`dotnet cui tree` while the menu is closed, and `dotnet cui click Options` opens it. A `Popover` or
`ContextMenu` draws no trigger: it anchors to the widget drawn before it, so give that action a real
`Button` if a script has to reach it.

## Custom controls

Compose first: most custom controls are a row or column of built-ins under an id scope
(`using (ui.Id(title))`), and that is a control already — keyboard, theme and testing for free.
Reach for a canvas only when what you draw is not made of boxes: a curve, a gauge face, a plot.

Anything CUI lacks becomes an extension member on `Ui`, called exactly like a built-in: no base
class, no registration, no allocation per frame.

```csharp
internal static class MyControls
{
    extension(Ui ui)
    {
        public void Spark(float[] values) =>        // an array: a paint lambda cannot capture a Span
            ui.Canvas("spark", Size.Fill, Size.Px(60), (paint, box) =>
            {
                for (int i = 1; i < values.Length; i++)
                    paint.DrawLine(box.X + i - 1, box.Y + values[i - 1],
                                   box.X + i, box.Y + values[i], 1.5f, Color.Accent);
            });
    }
}

ui.Spark(Monthly.Revenue);
```

A paint delegate cannot capture a `ReadOnlySpan`, so pass caller-owned arrays to custom painters
and cache the delegate instead of allocating a closure per frame. The framework's arena is private. Check the built-in first:
`ui.Sparkline(values, width, height, color)`, `ui.Gauge`, `ui.Candlestick`, `ui.Knob` and friends
cover most of it.

Primitives inside a canvas: `DrawRect` (fill, border, gradient), `DrawShadow`, `DrawLine`,
`DrawPolyline`, `DrawPolygon`, `DrawCircle`, `DrawArc`, `DrawText`, `DrawIcon`, `DrawImage`,
`using (ui.Clip(rect))`, `ui.MeasureText(text, size)`.

Interactive canvases: pass `new CanvasOpts { Focusable = true }` for a Tab stop (Enter/Space clicks
it) or `new CanvasOpts { ComponentInput = true }` when the canvas handles keys itself; ask for focus
with `ui.RequestComponentFocus(id)` — the canvas grant comes from that call only — and check
eligibility with `ui.ComponentHasInput(id)`. For any other control, `ui.Focus(id)` gives it the
keyboard focus when it is next built, which is how a Ctrl+F shortcut reaches a search field.

While building the canvas, resolve `canvasId = ui.MakeId(id)` for the focus ring and
`wheelId = ui.MakeId("plot-wheel")` for the wheel region. Pass those numeric IDs to the painter:
`paint.IsFocusVisible(canvasId)` and `paint.WheelRegion(wheelId, box)`. Paint runs after build-time
ID scopes have closed, so hashing the same text in paint would lose the scope. Store the resolved
IDs in the control's own state if you use a cached paint delegate to avoid per-frame closures.
In the next build, `ui.TryTakeWheel(wheelId, out var delta)` consumes the wheel once (lines, +Y up)
instead of letting it scroll the page. Set `ui.Cursor = Cursor.Hand` when hovered.

### Content a canvas draws itself

A canvas records one node, so what it draws inside — a day cell, an event, a heat-map square — is
invisible to `dotnet cui click`, to a test and to an accessibility adapter unless the app says where
it is. `ui.HitRegion` says it once, for the rectangle the app already computed:

```csharp
HitRegionResult cell = ui.HitRegion($"event-{e.Id}", rect, new HitRegionOpts
{
    Label = $"{e.Title} {e.Start:HH:mm}",
    Role = SemanticRole.Event,
    Tooltip = e.Detail,
    State = selected ? SemanticState.Selected : SemanticState.None,
});

if (cell.Clicked) Open(e);
```

- The answer is what the region saw, so do not hit-test the rectangle a second time. `Clicked` is a
  press released on the region; `Dragging` stays true for as long as the button that went down there
  is held; both are false inside a `using (ui.Disabled(…))` block, and the node stays in the tree with
  the state that block already implies.
- A gesture belongs to the region it began in: dragging an event across a week does not press every
  cell it passes over.
- The rectangle is the app's own, in window points, and `dotnet cui layout` prints it as a fact
  instead of guessing from a layout id.
- `ui.Semantic("HeatCell", id, rect, options)` records the same node without taking input: for what
  a canvas draws but does not hit-test, and for a kind of its own that a query can name.
- Recording costs the frame nothing. The label and the id stay in the frame arena until the tree is
  built, after the frame's own allocation measurement, so a canvas that reports fifty regions still
  draws in 0 B.

A disclosure (`Accordion`, `ExpandableCard`) reports itself whether it is open or shut: the header is
in the tree at `role=disclosure` with the `expanded` bit only while its body is out.

## Long series and live data

**Rows are fine at any count**: `VirtualList` builds only the visible window, so a million rows cost
about 12 µs — the same as a thousand.

**A chart turns every point into geometry**: a million raw points is 46 ms per frame. Charts decimate
for you — `LineChart`/`BarChart` collapse anything longer than `ChartOpts.MaxPoints` (default: twice
the viewport width) into min/max pairs in the frame arena — so pass the whole feed.

`ChartOpts.Normalize` rebases each line/bar series to its own first finite non-zero sample:
`NormalizeMode.Index100` makes that point 100; `NormalizeMode.Percent` makes it 0. A negative
baseline is allowed (and reverses the direction). The setting applies to `LineChart` and
`BarChart`; `DonutChart` shares the options type but rejects normalization. When normalization is
enabled, NaN/infinity and all-zero series are errors — **NaN is not a gap marker**. CUI spaces
points uniformly by index, not by time; `Labels` are positional, and this is not a timestamp axis.

```csharp
private readonly float[] _window = new float[SeriesDecimator.RequiredCapacity(400)];
private readonly Series[] _series = [new Series { Values = _window }];

int n = SeriesDecimator.Decimate(rawSamples, _window, 400);
_series[0].Count = n;                      // 0 means "all of _window"
ui.LineChart("live", _series, new ChartOpts { Height = 300 });
```

Reuse the buffer and set `Count`; slicing a buffer allocates every frame. A 600-point window over a
million-sample feed holds 144 fps with 0 B of managed allocation per frame.

## Pitfalls

| Symptom | Cause | Fix |
|---|---|---|
| A scope's children are drawn outside it | the scope is a `ref struct`, so `using var s = …` without a block still works — but dropping the `using` closes it immediately | keep the `using` (CUI002 catches a dropped scope) |
| A popover body draws while closed | `OpenScope` was ignored | guard with `if (scope)`, or use the callback overload (CUI003) |
| Focus and scroll jump between rows | the id came from the row position | `using (ui.Id(item.Id))` or `ui.Keyed(items, key)` (CUI004) |
| The window stops updating | the page changes on its own but never asks for frames | `WantsFrames => true`, or `ui.RequestRedraw()` |
| The UI freezes on a button press | something blocked in the frame | no `.Result`, `.Wait()`, `Thread.Sleep` in `Draw` (CUI001) |
| The window freezes when a file button is pressed | an OS file dialog ran inside `Draw` | call `window.PickFile` from a click and let that frame pause, or use `ui.FilePicker` inside the frame |
| Frame rate sags | allocation per frame: LINQ, `new`, string concat | interpolate into a widget; hoist arrays with `static readonly` (CUI007) |
| Background work changes UI state from the wrong thread | a worker or `async void` handler edits frame-owned state | return data through `Mutation` or `Progressive` (CUI006) |
| A style override also affects the next widget | a `using var` declaration lasts until the end of the enclosing block | wrap only the intended widgets in `using (var style = ui.OverrideStyle()) { … }` |
| A tour never advances, or Done leaves the card on screen | the widget's return was assigned to the `ref` it also writes | `ui.Tour(…, ref step)` writes the step; its `TourAction` result is what the user pressed |

**`ui.FilePicker` is the picker that belongs in `Draw`.** It is CUI's own dialog, drawn like every
other component, so it keeps the frame loop running and needs no platform dialog. The OS picker
(`ui.Window?.PickFile(...)`) is modal and blocking on every platform: call it on the window thread
from a click, and expect that frame to pause until the user answers. On Windows no `[STAThread]`
attribute or apartment-specific code is needed for the folder picker. On Linux, install `zenity`
or `kdialog` and make it executable on `PATH`; an explicitly configured `PATH` without either
helper produces a `FilePickResult.Error`, not a user cancellation. `ui.Window` is null on a
headless surface. Tests replace
`FileDialog` with an `IFileDialogProvider`, which is also how a picker flow is checked headlessly;
`ui.FilePicker` needs no replacement because it is just a frame.

**`FileDialogKind.OpenOrCreate` is the kind for a file the app goes on to read.** It may name a path
that does not exist yet and never asks to replace one that does — `Open` refuses a new name, and
`Save` asks to replace a board it would then read rather than overwrite. That is exact on Windows
and macOS; on Linux the save dialog's own replace prompt remains and the picker falls back to
`Save`, because the flag is CUI's and this repo does not patch `native/CUI`.

IDE quick fixes are available for scope disposal (`CUI002`), conditional-body guards (`CUI003`),
repeated-widget keys (`CUI004`). Scope/id fixes are
individual, not fix-all, and are not offered if they introduce a compiler error. The id fix uses
that widget's receiver and the foreach item or a changing integer for-loop counter; a using
container's children remain inside it. Nested loops, while/do loops and ambiguous keys need an
explicit `ui.Id(item.Id)` or `ui.Keyed(items, key)` rewrite. Prefer stable model keys when rows can
move or be removed. Display text and existing-id targets are not collisions. The remaining rules
still need a manual rewrite.

Verifying:
- **Abandoned array literals cost arena space, not correctness.** Every array handed to CUI is copied
  into the frame arena, so `new[] { "a", "b" }` inside a frame is safe, just bytes copied per frame.
- **Strings are copied per frame, not interned.** Passing a `string` is fine; mutating one you already
  passed changes nothing until the next frame.
- **Never block in the draw callback.** A frame must return; CUI sleeps for you.

## Async work

Use `Mutation` / `Mutation<T>` for one outcome, or `Progressive<T>` for the newest of many
snapshots. Start the operation from an event or `OnInitialized()` in the owning frame. The worker
runs on the pool; the host handles redraw. These helpers work in a bare `CuiApp.Run` callback and
in a component. See [Hosting: Async work](hosting.md#async-work) for examples, cancellation, and
ownership. With just the tool installed, run `dotnet cui docs read hosting`.

## Where it renders

| `CuiAppOptions.Renderer` | Behaviour |
|---|---|
| `Renderer.Auto` (default) | OpenGL 3.3 if the driver offers it, else the software rasterizer |
| `Renderer.OpenGL` | demand a GL context |
| `Renderer.Software` | force the CPU rasterizer (works in VMs and over remote desktop) |
| `Renderer.Gpu` | the platform GPU renderer, in builds compiled with one — not in the shipped package ([Rendering](rendering.md)) |

Your draw code, layout, text shaping and geometry building always run on the CPU; the renderer only
fills triangles. So the frame budget is a CPU problem first, and `app.IsSoftwareRenderer` /
`app.Backend` tell you what you got. `CuiSurface` (tests, benchmarks, snapshots) always uses the
software rasterizer, which is what makes the numbers reproducible. The draw-data contract and the
windowless paths are their own page: [Rendering](rendering.md).

## Keyboard

Every component is keyboard operable already: Tab moves focus, arrows move within a control, Enter
activates, Esc closes overlays. Do not re-implement navigation.

```csharp
if (!ui.WantsKeyboard && ui.Shortcut(KeyMods.Primary, Key.K))
    paletteOpen = !paletteOpen;      // Ctrl+K, Cmd+K on macOS
```

## Theming

Two layers: the theme the app picks, and the tokens it can retune.

```csharp
CuiApp.Run(new CuiAppOptions { Theme = Theme.Dark, Accent = Accent.Violet, FollowSystemTheme = true }, Draw);
ui.Theme = Theme.Dark;                // from any frame; CUI animates the change
ui.Accent = Accent.Blue;
ui.ToggleTheme();                     // what a Ctrl+J dark-mode command is
```

### Design tokens

`ui.Style` is the live theme: radii, control heights, the text and heading scale, the motion
multiplier and the palette. Take it into a local — the local is a pointer into CUI's own theme, so
nothing is copied and nothing allocates — and an assignment applies from the next frame.

```csharp
ThemeStyle t = ui.Style;

t.RadiusControl = 6;      // buttons, inputs (10)
t.RadiusPanel = 10;       // menus, popovers; their items follow (14)
t.RadiusSurface = 14;     // cards, dialogs (18)

t.ControlMd = 32;          // default control height (36); Sm 30, Lg 44
t.TextBody = 14;           // body text (13); Xs 11, Sm 12, Lg 15
t.SetHeading(1, 32);       // h1..h4 (36, 28, 22, 17)

t.FontScale = 1.1f;       // every size at once, for a "text size" preference
t.Motion = 2f;            // slow motion while designing a transition
t[Token.Accent] = Color.Oklch(0.62f, 0.19f, 145);   // a brand colour, still a token
```

A theme or accent switch keeps the radii, the motion multiplier and the font scale, so an app that
retunes those once at startup keeps them through a dark-mode command. Every other member is a read
of what CUI is drawing with this frame, which is the honest way to react to it.

### Overriding one widget

A widget is styled by the tokens in use while it is built, so one widget is restyled by borrowing the
tokens for the block that draws it:

```csharp
using (var style = ui.OverrideStyle())
{
    style.RadiusControl = 4;
    style.ControlMd = 30;
    style[Token.Danger] = Color.Rgb(0xB42318);

    ui.Button("Delete", new ButtonOpts { Variant = ButtonVariant.Danger });
}

ui.Button("Cancel");    // the app's own tokens again
```

The scope starts from the tokens in use, not from CUI's defaults, so one assignment is the whole
override, and closing it puts them back — on the same frame, and even when the body threw. Scopes
nest: an inner block starts from the outer block's tokens and closing it restores those.

- **Only the innermost scope can write.** Writes through `ui.Style` inside a scope are also
  reverted when it closes. For an app-wide change, write `ui.Style` outside all overrides.
- **Open the scope while building widgets, not during paint.** It is stack-only, and the frame
  reuses snapshot storage after warming up to the needed nesting depth. CUI002 catches a dropped
  scope result.
- **Prefer the widget's own option when it has one** — `ButtonOpts.Variant`, `TextOpts.Color`,
  `Box.Bg`. The scope is for the tokens an option does not reach.
- **Some tokens are read during paint**, including focus-ring colours and elevation shadows.
  Those use the restored theme, so this scope cannot customize them per widget.
- **Change theme, accent and reduced motion outside the override.** These operations affect
  native state beyond the tokens and throw while a scope is open.

**Spacing is not a token.** Padding and gap belong to the container that has them, so one rhythm is
a preset struct the app declares once and passes around:

```csharp
internal static class Rhythm
{
    public static readonly Box Panel = new() { Pad = 20, Gap = 12 };
    public static readonly Box Tight = new() { Pad = 12, Gap = 6 };
}

using (ui.Column(Rhythm.Panel)) { … }
```

Everything here participates in the frame's budget: reading and writing tokens allocates nothing, so
it is safe to do it every frame (`TextBody = MathF.Round(13 * Scale)` for a slider) and just as safe
to do it once at startup.

### Fonts and scripts

The bundled faces are Latin, Latin-1, Latin Extended-A and common symbols. A file name, a folder or
a tag from another machine can be written in any script, and a glyph no loaded face has draws
nothing at all — no box, no warning. Call `ui.UseSystemFontFallbacks()` directly in Draw, before
text that needs it:

```csharp
public void Draw(Ui ui)
{
    ui.UseSystemFontFallbacks();
    ui.Label("Downloads · 下载 · ダウンロード");
}
```

Asking is pixels — a font load and a render per candidate, because a missing glyph still reports a
`.notdef` advance — so the search runs on the pool instead of in the frame that asks for it. The
first call starts it and returns 0; the frames that follow draw the bundled faces, so the window
opens at once instead of waiting with nothing on screen; and the frame after the search lands loads
the faces it chose for CJK, Cyrillic, Greek, Arabic, Hebrew, Thai, Devanagari and emoji. Later calls
on the same UI context do no IO, load no fonts and allocate 0 B — no `_fonts` flag is needed. Each
new window or test surface searches independently, and a script the bundled faces already draw is
skipped. `ui.UseSystemFontFallback("中文")` is the synchronous single-sample form: it searches for
one sample inside the frame and caches the result, reusing faces installed by either helper.

An app that knows it needs Chinese, Japanese or Korean from the start can opt in at creation
instead: `LoadSystemCjk = true` on `CuiAppOptions` (or `loadSystemCjk: true` on `CuiSurface.Create`,
`HeadlessApp.Start` or `TestApp.Start`) makes CUI load the system's CJK face once — Microsoft YaHei,
PingFang or Noto Sans CJK, in that probe order — as a fallback of the text roles, so the first frame
already draws those glyphs. A headless run honours the `CuiAppOptions` switch too, so the frame a
tool screenshots is the frame the window draws. The face takes 17 to 20 MB and reading it adds up to
about 10 ms to startup, so it is off by default; when the system has no such face, nothing is loaded.
On Linux the shared managed bootstrap first uses CUI's normal discovery, then checks Debian's Droid
fallback and local Noto locations if native discovery found no face. All creation routes use the
same bootstrap; a successful native load is not duplicated.

`ui.LoadFont(ReadOnlySpan<byte>)` always gives native an owned copy. The former `copy: false`
overload was unsafe because native could borrow frame-arena memory beyond its lifetime; it was
removed. The path overload remains, and system-font helpers keep their private mappings alive.

The opt-in composes with the search above; it does not conflict with it. Three things to know when
both are on. The native face takes one of each role's four fallback slots (two on Display and Mono,
which already fall back to Medium and Body) — past the cap CUI silently scans every loaded face
instead, slower but never invisible. The managed search probes in isolated contexts, so it cannot
see the native face: it will still find and install its own copy of the CJK face (a read-only
mapping) and count it, which is wasted work — with the opt-in on, let the search cover the other
scripts, not CJK. And the fallback attaches to the role fonts as they are at creation, so a
`ui.SetFont(...)` remap afterwards leaves the new face with an empty chain (CJK still paints via
CUI's scan of all loaded faces); remap first, then call the search, as with any fallback.

A loaded face costs memory for the life of the window. Searches that find nothing are cached for
that lifetime too; fonts installed on the OS later are picked up by a new context. The return value
is an installed-face count, not a coverage guarantee. Candidates are a best-effort list, and short
samples check visible Unicode scalars, not every glyph in a language or its shaping: check the text
you ship. Text that needs colour emoji still goes through `ui.Emoji` or the emoji picker; a colour
emoji font that carries outlines (Segoe UI Emoji) also lets an emoji inside a name paint as text,
and one that does not (bitmap fonts) leaves that glyph to the emoji APIs.

## Translating the date names

The date picker, the calendars, the gantt and the file browser read their month, weekday and
"Today" text from one table. Fill in only what you translate; every entry left null falls back
to English, and `null` itself restores English:

```csharp
using var spanish = new Localization
{
    Months = ["enero", "febrero", "marzo", "abril", "mayo", "junio",
              "julio", "agosto", "septiembre", "octubre", "noviembre", "diciembre"],
    MonthsShort = ["ene", "feb", "mar", "abr", "may", "jun", "jul", "ago", "sep", "oct", "nov", "dic"],
    Weekdays = ["lunes", "martes", "miércoles", "jueves", "viernes", "sábado", "domingo"],
    Today = "Hoy",
};

ui.SetLocalization(spanish);   // once; CUI reads the same table, and a name edited later, every frame
```

`DayFirst = true` on `Localization` writes dates day before month ("15 Nov", "15 Nov 2025") instead
of month first in the date and calendar components, schedules, uptime bars and clock rulers. It
works without translating any names, and like a name it reaches the next frame without calling
`SetLocalization` again.

CUI keeps the pointer it is given and reads it every frame, so the table cannot live in the frame
arena: `Localization` owns one unmanaged block, rebuilt only when a name or `DayFirst` changes, and
the surface keeps the object alive after the call. One call is enough — change a name or `DayFirst` on the table and
the next frame shows it. The surface publishes a replaced block at its frame boundary and frees the one it
replaced after the frame that was drawing it, so disposing the table while it is published stays
safe. Weeks start on Monday, as in every CUI calendar. A component's own option (such as the month
calendar's `MonthNames`) wins over the table.

A table belongs to one surface: publishing the same one to a second app throws, because only the
owner is told when a block is replaced. Give each window its own table.

## Design rules

Follow these or the result looks generic:

- One primary action per screen; everything else secondary, outline or ghost.
- Group with proximity and a hairline first; a card only at a real boundary. No cards inside cards.
- Sentence case. A button is a verb and an object: "Create project", not "Submit".
- Colour carries meaning only when reporting state, always with a label or an icon.
- Never truncate what someone must read to act: wrap it or let it scroll.
- Spacing has rhythm: tight inside a group, clearly looser between groups.
- Report a result in place ("Saved") rather than in a toast.

## How to work on a UI

Write the test first, then make it pass. It is the fastest loop and the only one that leaves
evidence behind.

1. **Model and layout belong in a test.** `TestApp.Start(page, 800, 600)` draws frames on demand, so
   a click is deterministic, nothing sleeps, and the whole check costs milliseconds. Set the state
   you need directly (`page.Draft = "Milk"`) instead of clicking your way to it.
2. **Look at the pixels when the question is visual.** A semantic tree cannot tell you that a label
   overflows, that two things overlap, or that the contrast is unreadable. `app.SavePng(...)` from a
   test, or `dotnet cui png out.png` from the shell, then look at the file.
3. **`dotnet cui` is for reaching the app the tests cannot.** It runs the real entry point, its real
   startup code and its real size, with no edit to the app:

   ```sh
   dotnet cui tree          # what the first frame drew
   dotnet cui click Save    # the frame that reacted
   dotnet cui png shot.png  # the frame as an image
   ```

   Use it to see what a build actually starts up as, or to reproduce a bug in the shipped binary.
   Do not build a workflow on it: a command costs a process, and a suite of them cannot be rerun by
   anyone else.
4. **Edit and look, repeatedly.** For a running window, `dotnet watch` in one terminal and edit in
   the other; the app restarts or reloads, and a reloaded frame is drawn on its own — you do not
   have to click the window to make it appear. That is a human loop — an agent should prefer the
   test, because a test says pass or fail without anybody looking.

The rule underneath all four: **one reproduction per task, in a file.** If a check mattered once, it
belongs in the test suite, not in a shell history.

This guide and the pages beside it are also inside the tool, so a reader with no repository can ask
for them: `dotnet cui docs` lists the topics by task (`testing`, `debugging`, `layout`,
`publishing`, …), `dotnet cui docs search <words>` ranks sections, and `dotnet cui docs read <topic>`
prints one — `docs read debugging` is the two sections above that this tool drives the app with.

## Testing without a window

`CuiSharp.Testing` drives the real component with no window. Frames happen when the test asks, so a
click is deterministic and nothing sleeps or polls.

```csharp
using var app = TestApp.Start(new TodoPage(), 800, 600);
app.FindButton("Save").Click();          // pointer over it, press frame, release frame
app.FindInput("draft").Click();
app.Type("Milk");
Assert.Equal("Milk", page.Draft);
Assert.Empty(app.Faults);
Assert.True(app.PaintedAnything());
```

- `Find`/`FindButton`/`FindInput`/`TryFind` search the last frame by a query; `app.Tree.Find(...)` and
  `app.Print()` show the nesting.
- A query is a label (`Save`), a kind and a label (`Button "Save"`), or a path
  (`editor > Save`, the containers by the id or label the tree prints). It ranks: the label *is* the query, then starts with it, then contains
  it — and a control beats a heading that repeats the text.
- `MoveTo`, `Press`, `Release`, `Type`, `Key`, `Focus`, `Frame(n)` are the whole input surface; each
  draws the frames the input needs.
- Time is not free: `Frame(n)` does not move the clock, so `app.Advance(TimeSpan, frames)` is how an
  animation gets somewhere, and `app.Settle()` draws until nothing wants another frame instead of
  the `sleep` loop every snapshot test used to write by hand. `app.Animating` is the flag behind it.
- Name a control by id, not by the words on it, or the test breaks when the UI is translated:
  `app.FindById("draft")`, `app.FindItem("pages", 1)` (the second tab, whatever it says), and
  `id:draft` in a query string. `Find`/`FindButton` still rank by label for exploration.
- `app.SavePng()` takes the pointer off the UI first, so a tooltip the last click left behind is not
  in the picture; `app.ParkPointer()` does the same without saving.
- A tab strip and a segmented control record each item, so `Find("Segment", "Dark")` and
  `click Markets` address the item, not the middle of the strip. Any other multi-item widget records
  the widget, and a test clicks it once.
- `app.Surface.LastFrame` is what that frame cost (`DrawMs`, `AllocatedBytes`) and whether it was
  live, without reading the process-wide `FrameStats`.
- `RawPixels`, `PaintedAnything`, `SavePng` assert on what was painted. Assert behaviour on the model
  and layout on the pixels.

## Frame numbers

The host measures every frame around `Draw`, so a footer costs nothing and an allocation shows up as
a number instead of a stutter:

```csharp
ui.Badge(FrameStats.IsLive ? $"{FrameStats.Fps:0} fps" : "idle", new() { Dot = FrameStats.IsLive });
ui.Secondary($"draw {FrameStats.DrawMs:0.00} ms · alloc {FrameStats.AllocatedBytes} B");
```

- `AllocatedBytes` is the app's own draw; it reads 0 and any other value is something in `Draw`.
- `FrameMs` is wall clock, so an idle app reports the gap since it last woke. `Fps` averages runs of
  frames only, and `IsLive` (a component's `WantsFrames`, or work in flight) says whether there is a
  rate at all. Show `idle` rather than a meaningless number.
- `CUI_TRACE=trace.txt` writes the same numbers to a file every 60 frames, for a `WinExe` with no
  console.

## Driving a running app

`dotnet cui` drives the app process itself: it builds the project in Release, runs it headless and
speaks one command per line. No window, no code added to the app.

```sh
dotnet cui tree                     # the controls of the last frame, nested
dotnet cui tree --details           # …with role, automation id, value and state
dotnet cui find Save                # one control: kind, label, rectangle
dotnet cui find id:draft            # or by the id the app gave it, in any language
dotnet cui find --role button Save  # by semantic role, with an optional label
dotnet cui find --value Milk        # by the value a field or slider holds
dotnet cui click Save               # click it, print the frame that reacted
dotnet cui click "120 400"          # …or a point, one argument like any query
dotnet cui click "Button Save type" # be specific when a label is ambiguous
dotnet cui click "editor > Save"    # or the path to the control, containers bare
dotnet cui click --id pause:42      # a stable automation id, independent of the label
dotnet cui drag 40 90 260 210 8     # press, eight steps, release
dotnet cui press Save               # down now, release later: a drag the app owns
dotnet cui release middle           # let go of the button the pointer is holding
dotnet cui double-click "Button Rename"
dotnet cui right-click task-cell    # the context menu of a custom-drawn region
dotnet cui value "Input url"        # what a field holds right now
dotnet cui select-all               # in the focused field, then `type` over it
dotnet cui clear                    # select-all and backspace
dotnet cui type Milk                # type into the focused control
dotnet cui key Tab                  # a key by name, or `key ctrl+Home`
dotnet cui ops                      # what the app's background work is doing
dotnet cui wait-idle 5              # draw until no background work or queued apply is left
dotnet cui faults                   # what the app threw while drawing
dotnet cui faults --operations      # …and which background operations failed
dotnet cui png frame.png            # the frame as a PNG, to look at
dotnet cui session --script commands.txt   # many commands against one build, in order
dotnet cui doctor                   # tool/app version, icon and NativeAOT setup
```

`session` is the cheapest way to explore an app you have not read: one build, one startup, a page of
answers. State carries across the commands because it is one process — but a run leaves nothing
behind, so anything that should be checked twice belongs in a test instead. `--script` names the
command file, so the same command works in Windows PowerShell, where `<` is not input redirection;
`dotnet cui session < commands.txt` still works in a POSIX shell.

`doctor` checks the things a bug report should establish first: this tool's version against the
CuiSharp package the app resolves, a floating package or SDK version, an `ApplicationIcon` that names
no file, and whether a NativeAOT publish is configured. `--json` makes it machine-readable;
`--aot` performs the Release publish of an app that enables `PublishAot` and reports its
IL2xxx/IL3xxx warnings, which ordinary builds never show. Use `--project path` when the terminal is
not in the app's folder.

- `click` answers with the frame *after* the click; a transition may need `frame N` first (the
  same is true of `double-click`, `right-click` and `drag`).
- A pointer command's target is either a point — `x y [button]` — or a control, and the point form is
  strict: two finite numbers, then at most one of `left`/`right`/`middle`. A control called
  `10 30 Standup` therefore stays a control, and a word where a button belongs is answered as the
  query it looks like. `click Save`, `click 120 400` and `press 10 20 right` are all the shapes there
  are.
- Keyboard commands need no `focus` first: `type`, `key`, `clear` and `select-all` focus the window
  themselves, and clicking a field is what puts the keyboard in it. `focus` is still there for an
  explicit ask. A shortcut also lets go of its modifier, so `select-all` then `type` replaces the
  text instead of typing into a selection that still holds Ctrl.
- `--frames N` draws N frames before the command; `--app bin/App` inspects a published build
  (`.exe` on Windows); `--no-build` reuses the last build; `--` passes the rest to the app.
- To drive a **live window** while a human watches it (`dotnet watch run -- --live`, `CUISHARP_LIVE=1`,
  or `CuiAppOptions { LiveAttach = true }`), run `dotnet cui ps` to list active windows and
  pass `-a <pid|title>` to any command, or a bare `-a` when only one window is open
  (`dotnet cui tree -a 15036`, `dotnet cui click Save -a`, `dotnet cui quit -a`). Commands travel over
  a user-only local named pipe (`cui-live-<pid>-<nonce>`) and leave the window open between calls.
  Desktop hosts own the native app handle, so `png` can capture the live frame on every backend.
  Commands wake the native loop rather than polling it: an attached idle window needs no heartbeat.
  Published AOT apps omit the listener by default: publish with `-p:CuiSharpLive=true` to retain it,
  then opt in at runtime with `--live` or `LiveAttach`. Disconnecting abandons pending commands;
  already-consumed input cannot be undone, but injected held input is released before the next
  client is accepted. A wait timeout is an error, including when the frame completes late.
- The app's own output — `Console.WriteLine`, a logger, a stack trace — reaches your stderr, so stdout
  is exactly the answer you asked for.
- Text in a script the bundled Latin faces do not cover draws nothing at all, with no box and no
  warning. `ui.UseSystemFontFallbacks()` installs this machine's faces for CJK, Cyrillic, Greek,
  Arabic, Hebrew, Thai, Devanagari and emoji; call directly in Draw (the search runs on the pool the
  first time and is a cached read per context after) and check the scripts you ship.
  `ui.UseSystemFontFallback("中文")` is the synchronous single-sample form.
- The app serves this itself (`CUISHARP_HEADLESS=1`), so any app works — `dotnet cui` passes
  `-p:CuiSharpHeadless=true` to the builds it runs. A **published** app carries the channel only when
  it was published for it, because the package compiles it out of a self-contained AOT publish to
  save about 180 KB (`docs/SIZE.md`): publish with `-p:CuiSharpHeadless=true` before pointing
  `--app` at it.

### Roles, values and stable automation ids

Every recorded node has a `Role` (`button`, `textbox`, `checkbox`, `tab`, `menuitem`, `dialog`, …),
a `Name`, an optional `Value`, `SemanticState` flags and an optional `AutomationId`. The plain tree
keeps its short `Button "Save"` form; `tree --details` adds the rest:

```sh
dotnet cui tree --details
dotnet cui find --role button Save
dotnet cui find --value Milk
dotnet cui find --id pause:42
```

`ui.Id` gives the native state and the automation id the same stable key. When the label is
translated but the native identity must not change, use the smaller scope:

```csharp
using (ui.Automation("pause:42"))
    ui.IconButton(Icons.Pause, new ButtonOpts { Tooltip = "Pause" });
```

`ui.Keyed(items, key)` gives each row the integer automation id `#<key>`. The same data is exposed
in-process as `SemanticNode.Role`/`Value`/`State`/`AutomationId`, and
`SemanticNode.ToAccessibility()` projects it into the flat record a UIA, AT-SPI or NSAccessibility
adapter will consume; the platform adapters themselves are not implemented yet.

## Headless viewports, state and readiness

A headless run takes its frame size from `CUISHARP_VIEWPORT`, not from the app's own
`CuiAppOptions`. `dotnet cui` sets that variable when you ask for a size, so the same build can be
checked at desktop and phone widths without editing `Width` or `Height`:

```sh
dotnet cui png shot.png --size 420x720
dotnet cui png shot.png --sizes 420x720,1180x820   # png only: shot-420x720.png and shot-1180x820.png
dotnet cui tree --size 620x700
```

`--sizes` is a `png` convenience: each viewport gets its own app start and its result is written with
the size in the name. The app's banner is the frame size the tool compares with the request; a
package that predates `CUISHARP_VIEWPORT` reports its own size and the tool exits nonzero instead of
passing off a different frame as the requested one.

A headless run can also be given an isolated state root and extra environment:

```sh
dotnet cui png shot.png --state artifacts/cui-run --env LOG_LEVEL=debug
```

`--state` sets `CUISHARP_STATE_HOME` to that directory. Apps that keep state should put their own
folder under it (`CuiMusic`, `CuiDownload`, `GlobalMarketCap`, ...); the samples do. `--env
KEY=VALUE` is repeated for each variable and is applied before the app starts; `CUISHARP_HEADLESS`
stays the tool's decision. This keeps a screenshot or a scripted click from reading or changing the
real user profile.

Async data needs a readiness signal, not a guess at how many frames a decode or a network call
takes. Mark the frame when the data is usable:

```csharp
ui.Label(ready ? $"data {rows}" : "loading");
if (ready) ui.MarkReady();
```

```sh
dotnet cui png shot.png --wait ready --wait-timeout 20
dotnet cui waittext 20 "data 42"
```

`--wait ready` draws until `ui.MarkReady()`; `--wait-text` waits for a label or query and names the
last frame when the window closes. A `wait` that times out is an error, not an empty screenshot.

`find` and `click` refuse to guess between equally good matches. A frame with two rows both called
`Pause` needs a kind, a path or an id:

```sh
dotnet cui click "Button Pause"
dotnet cui click "row:42 > Button Pause"
dotnet cui click id:pause-42
```

The error lists the candidates and the forms that disambiguate them. An icon-only button is named by
its tooltip (`IconButton "Pause"`), not by the glyph it draws.

## Publishing for size

`dotnet publish -c Release -r win-x64` (or the host's RID: `linux-x64`, `osx-arm64`, …) links CUI
into one executable. The package already trims it:
a self-contained publish compiles the headless channel and the framework diagnostics a shipped app
never reads out of the binary, which is about 20% of a small app. Four properties are the whole
vocabulary, and the defaults are right for most apps:

| Property | Default on a publish | Set it when |
|---|---|---|
| `CuiSharpSizeProfile` | `true` | `false` keeps telemetry, hot-reload metadata and HTTP tracing |
| `CuiSharpHeadless` | `false` | `true` keeps the channel a tool drives the published exe with |
| `CuiSharpLive` | `false` | `true` keeps live attach; the app must still opt in at runtime |
| `CuiSharpVerboseErrors` | `false` | `true` keeps framework exception messages and stack traces |

`OptimizationPreference=Size` and `InvariantGlobalization=true` are the app's call, not the
package's: the first slows your own arithmetic, the second changes how a culture formats. Both
templates set them, and the file-based template also sets `StripSymbols=true`. Use
`-p:DebugType=none` on the publish command if you want no separate native symbols. Do not set it
in a file-based app that you run with `dotnet watch`. For size measurements, see `docs/SIZE.md` in
the CuiSharp repository.

## Widget behaviour

Every component's behaviour — selection, focus, keyboard, what a return value means, when state
survives a frame — is in `widgets.md` and `widgets-more.md`, beside this guide. Read the page for the
widget instead of guessing from a signature: a data grid keeps its selection in your variables, a
dialog is modal, a dropzone returns the paths it received.

## Components

- **Text** — `Heading(text, 1..4)`, `Label`, `Secondary`, `Muted`, `Text(text, TextOpts)`, `Code`, `Link`
- **Actions** — `Button`, `IconButton`, `Chip`, `ButtonGroup()`, `HoldButton`, `CopyButton`
- **Selection** — `Checkbox(label, ref bool)`, `Switch`, `Radio(label, ref int, option)`, `RadioGroup`, `RadioCards`, `Slider(label, ref float, min, max)`, `RangeSlider`, `Rating`, `Segmented`
- **Input** — `Input(id, ref string, InputOpts)`, `TextArea`, `Search`, `Number`, `Select`, `DatePicker`, `TagInput`, `OtpInput`, `ColorPicker`
- **Navigation** — `Tabs`, `NavItem`, `NavSection`, `Breadcrumb`, `Pagination`, `Stepper`
- **Overlays** — `Menu`, `MenuItem`, `Popover`, `ContextMenu`, `Dialog`, `DialogFooter`, `Sheet`, `Toast`, `CommandPalette`, `Tooltip`
- **Feedback** — `Alert`, `Progress`, `ProgressRing`, `Meter`, `Spinner`, `Skeleton`, `Badge`, `Avatar`, `AvatarGroup`, `TimelineItem`, `EmptyState`
- **Data** — `Table(id, ReadOnlySpan<TableColumn>, ref TableSort, TableOpts)` + `TableRow`/`TableCell`, and `TableGroupRow(ref open)` for a folding group header: Tab to it, then Left/Right, Enter or Space (or click it) toggles `open`; draw the group's rows only while it is open, and `TableRevealRow` counts data rows only. `Tree`, `ListItem`, `Accordion`, `VirtualList`, `Metric`, `TreeTable`, `DataGrid`. The tree table drags (`TreeTableOpts.Draggable`): the table reports the drop in `TreeTableEvents.Dropped`/`DropTarget`/`DropWhere` and `CuiTree.Move(nodes, root, move, target, where)` relinks the model — until then the model is untouched. A `canDrop` predicate gets the target node and a `TreeDrop` value. Build `TreeTableMenu(id, ref node)` after `TreeTable` with the **same** id; guard the returned scope before building items. Right click opens it for the pointer's row, Shift+F10 for the keyboard's row. Pass the new root returned by `CuiTree.Move` back as `TreeTableOpts.Root`.
- **Charts** — `LineChart`, `BarChart`, `DonutChart`, `Sparkline`, `Candlestick`, `Gauge`, `RadialGauge`. Line and bar charts take `XMin`/`XMax`: what the first and last sample stand for, which is also the unit a `ChartAnnotation`'s x is read in. An annotation takes a `Color` of its own; without one `Accent` decides.
- **Instruments** — `DotChart(id, series, count, DotChartOpts)` with `ChartAnnotation`s drawn over it, `EventTrack(id, times, ref int count, min, max, ref int selected, EventTrackOpts)`, `Readout(label, value, ReadoutOpts)`, `DotDisplay(text, DotDisplayOpts)` — dot-matrix charts and displays, and an event track that lines up under a dot chart of the same width. Use `DotChartOpts.XLabel` / `ValueLabel` and `EventTrackOpts.Label` for month names or dates a format string cannot write. Cache the `Func<double, string?>` and avoid allocating result strings in hot callbacks; CUI invokes them during paint.
- **Studio** — `Knob(id, ref float, min, max)`, `Fader(id, ref float, min, max)`, `LevelMeter(id, values)`
- **Calendar** — `MonthCalendar(id, ref Date, events, ref Date selected, MonthOpts)` returning `MonthResult`
- **Workspace** — `Terminal(id, terminal, TerminalOpts)`, `LogView(id, log, LogViewOpts)`, `HexView`, `DiffView`, `CodeEditor`, `FileBrowser`, `FilePicker`, `ImageViewer`, `Cropper`
- **Developer tools** — `TraceView(id, tracks, spans, ref TraceViewState, ref int selected)`, whose `TraceOpts.Links` draws dependencies between spans as curves with an arrowhead (bright when they touch the selected or hovered span; `TraceResult.HoveredLink` says which one is under the pointer, and `ui.TraceSpanRect(trace, span)` says where a span was drawn, for overlays; with `TraceOpts.ClockEpoch` (and `FlameOpts.ClockEpoch`) set to the Unix time span time 0 happened, the ruler reads clock time — "14:00", "Sat, Nov 15" — instead of durations from the first span, and `Utc` reads UTC instead of local time), `Waterfall(id, requests, ref int selected)`, `GraphView(id, nodes, edges, ref int selected)`, `CommitGraph`, `Pipeline(id, stages, jobs, ref int selected)`, `Problems(id, items)`, `KvEditor(id, pairs, ref int count)`, `QueryBuilder(id, fields, nodes, ref int count)`, `SchedulePicker(id, ref string cron)`, `Keymap`, `TestExplorer`, `StackTrace`, `Blame`, `Coverage`, `RegexTester(id, ref pattern, patternCap, ref text, textCap, ref RegexFlags)`, `RequestBar(id, ref HttpVerb, ref url)` + `ResponseStatus`, `ApiExplorer`, `FeatureFlags(id, flags, envs)`, `Uptime`, `TimeHistogram` — each returns a typed result record, and the arrays it edits (`KvEditor`, `QueryBuilder`, `FeatureFlags`, the editors) come back through the `Span` you pass
- **Creative controls** — `StatusTag`, `RatioSlider`, `GradientSlider`, `StepSlider`, `PaletteStrip`, `AspectPicker`, `OptionAction`, `SeedField`, `PatternMeter`, `SkeletonGroup`, `Veil`. The controls with action buttons return `WellEvents`. Palette colors and lock flags must have equal lengths; omit the seed to report Shuffle without recoloring.
- **Collaboration** — `PresencePill`, `LiveCursors`, `CanvasControls` over a `ref NodeView` and `Span<CanvasToggle>`, `SelectionRing`, `SelectionBar`, `ResultCard`, `FormatBar` over `ref TextFormat`. `SelectionBar` returns an action index, -1 for no action, or -2 when selection was cleared.
- **Voice** — `VoiceWave` (optional `ref float progress` for seeking), `VoiceNote` over `ref VoiceNoteState`, `VoiceSession` (optional `ref bool muted`), `TypingIndicator`, `StatusSpinner`. `VoiceNote` returns `PlayerEvents` and preserves its input waveform; `CuiVoice.Resample` needs non-overlapping spans and runs without a frame.
- **Without a frame** — the pure helpers the widgets use, callable from a component or a test: `CuiRegex.TrySearch(…)` with its groups, `CuiCron.TryNext(…)`, `CuiHttp.ParseQuery`/`SetQuery`/`Reason`/`MethodName`, `CuiQuery.Text`/`Match`/`OperatorName`, `CuiFiles.ListDirectory`/`SortFlameSpans`/`SortTraceSpans`, `CuiMath.EvaluateCurve`/`EvaluateGradient`/`DiffLines`
- **AI interfaces** — `ChatComposer`, `ModelPicker`, `PromptSuggestions`, `Reasoning`, `ResponseActions`, `Citation`, `ContextMeter`, `AgentPlan`, `AgentStatus`
- **Onboarding** — `Tour(id, steps, ref int step, TourOpts)`; build each `TourStep.Target` from `ui.LastId` right after the control
- **Boards** — `Board(id, ref NodeView view, BoardOpts)` with `BoardItem(itemId, ref RectF rect, BoardItemOpts)`, `BoardLink`, `BoardMenu(id, ref BoardTarget)` and the report calls (`BoardItemDeleted`, `BoardLinkRemoved`, `BoardLabelChanged`, `BoardLinkCreated`, `BoardLinkDropped`, `BoardActivated`, `BoardSelected`). Use `BoardLinkOpts.Label` for a static label or pass `ref string` to edit one. You own the ids, rectangles and links; `Snap`, `Minimap`, `ReadOnly`, `NoConnect`, `DragSelects` and `NoGrid` shape it, and `CanvasControls`/`LiveCursors` share its view.
- **Custom drawing** — inside `ui.Canvas(...)` (with `CanvasOpts` for focus and `WheelRegion` / `TryTakeWheel` for the wheel), `ui.HitRegion` for a region a click or a query can name and `ui.Semantic` for one that only reports itself, plus `ui.SignaturePoints` to read strokes from `SignaturePad`; see [Custom controls](#custom-controls) and [Content a canvas draws itself](#content-a-canvas-draws-itself)
- **Per-id state** — `ui.State<T>(id)`, `ui.State<T>(id, onFree)` when it owns something CUI should release
- **Gates and clocks** — `using (ui.Disabled(flag)) { … }`, `ui.Time`, `ui.DeltaTime`, `ui.FrameCount`, `ui.MousePosition`, `ui.MouseDown`, `ui.MouseClicked`, `ui.KeyDown`, `ui.KeyPressed`, `ui.Cursor`, `ui.FocusedId`, `ui.IsWindowFocused`, `ui.RectOf(id)`
- **Icons** — 168 constants generated from `cui_icons.h`: `Icons.Check`, `Icons.Plus`, `Icons.Search`, …

Each generated component has one line of documentation with its exact signature in `llms.txt`, and a
per-section page under `api/`. To look one up without opening a file, `dotnet cui api <name>` prints
the live declarations of `ChartOpts`, `Ui.LineChart`, or a bare member name from the catalog packaged
with the tool (`--json` for machine output), and `dotnet cui icons [filter]` lists every glyph with
its code point. Both answer offline from `api/catalog.json`: no app, no build, no native library.

The request bar's method is `HttpVerb`, not `HttpMethod`: the latter is `System.Net.Http.HttpMethod`,
and a file that uses both should not need an alias for the one CUI draws. `CuiHttp.MethodName` takes
the same `HttpVerb`.

## Files

Everything below is in this folder, beside this guide; nothing here points outside it.

| Need | File |
|---|---|
| this guide: the rules, the workflow, the pitfalls | `SKILL.md` |
| every signature, one line each | `llms.txt` |
| option structs and their fields | `api/Options.md` |
| records used as array items | `api/Records.md` |
| the whole API paged, one file per section | `api/` |
| every declaration as data, for offline lookup | `api/catalog.json` (`dotnet cui api <name> --json`) |
| the whole folder, offline, with nothing installed but the tool | `dotnet tool install -g CuiSharp.Tools` then `dotnet cui docs` |
| what each widget does, and its keyboard | `widgets.md`, `widgets-more.md` |
| hosting: components, mutations, DI | `hosting.md` |
| which RIDs the package carries, and the glibc floor | `native-abi.md` |

Outside this folder the repository also has a complete solution or file-based C# app to start from (`dotnet new cui-app` / `cui-mini`), a
working page per component (`samples/CuiSharp.Gallery/`), and the measured cost per frame
(`docs/PERFORMANCE.md`).
