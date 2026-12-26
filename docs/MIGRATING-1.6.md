# Migrating from 0.6 previews to the 1.6 family

These are intentional **pre-stable** breaking changes. CuiSharp's `1.6.x` patch counter is
independent of CUI's patch counter; every package records the exact upstream revision. A stable
patch release will not silently break the contract just to follow upstream.

## Controls and advanced rendering

Use `ui.Button(...)`, `ui.LineChart(...)` and the other direct `Ui` members. Static calls through
`*UiExtensions` carrier types are gone. Custom app extension blocks still work. Borrowed inputs
that the framework copies use `scoped`; arrays and collection expressions remain supported.

Raw context/widget P/Invokes and `WidgetRecorder` are internal. Custom renderers use
`CuiSharp.Rendering`:

| Former interop name | Public rendering name |
|---|---|
| NativeColor | RenderColor |
| NativeRect | RenderRect |
| NativeRendererIface | RendererCallbacks |
| NativePlatform | PlatformCallbacks |
| NativeVertex | Vertex |
| NativeDrawCmd | DrawCommand |
| NativeScrollBlit | ScrollBlit |
| NativeDrawData | DrawData |

These records preserve native layout, not ownership. Draw pointers expire at the next frame;
callback tables and backing resources must outlive their surface. See
[rendering](../skills/cui-dotnet/rendering.md). Enum `Count` sentinels are no longer public values.

## Lifetimes and background work

A default `Ui` is not a drawing context. Calling a destroyed context or accessing window/surface
state from another thread fails in managed code. Use application operations to publish worker
results; `CuiWindow.RequestClose` is explicitly worker-safe. Scopes cannot cross frames.

Surfaces require positive finite scale, positive dimensions and finite positive delta time.
Rendering checks pixel storage and format. Changing a viewport requires another completed frame
before rendering; it does not stretch stale draw data.

`ui.LoadFont(bytes)` always copies into native-owned storage. Remove the old `copy` argument; a
caller could previously lend temporary arena memory beyond its lifetime. The path overload is
unchanged. `ui.DiffRows` validates the first row and copies the available rows into frame storage.

## Reorder

Replace begin/end pairs with a scope:

```csharp
using var list = ui.Reorder("tasks", order);
for (int position = 0; position < order.Length; position++)
    using (ui.ReorderItem(position)) ui.Text(tasks[order[position]].Title);
if (list.Finish()) SaveOrder();
```

CUI commits a move when the list opens: `order` is updated before drawing rows. `Finish` reports
that move once for its handle and closes the list; `Dispose` closes on early exit. Nested lists
close in reverse order. A closed copy cannot close a later list.

## Values and recording

- Replace `ui.DateToday(out date)` with `Date.Today`. `Date` converts to/from `DateOnly`.
  `Date`, `Size` and `RectF` have value equality and usable dictionary keys.
- Use generated complete record constructors instead of removed compatibility overloads. Explicitly
  use `HoveredLink = -1` when constructing a no-hover `TraceResult`.
- DonutChart takes value/label spans; supplied labels must cover all slices.
- `ui.Disabled(disabled, draw)` returns void. For unconditional closure, prefer its using scope.
- Password inputs, password text areas/search fields and OTP nodes expose no recorded value,
  including masks or length. They retain identity, bounds, ordinary state and `Protected` state.
  Application edits still update the real `ref string`; do not query secrets through automation.

## Browser applications

`CuiBrowserHost.Configure` is the managed entry point. Replace `PageSelected` with
`LocationChanged`, which receives path, query and fragment at startup and on browser navigation.
Parse and validate routes in your application. Managed JS transport exports are internal.

Gallery-specific smoke options were removed from `CuiBrowserOptions`. A custom test page can
declare its own fixture in HTML; the gallery's index is an example, not a package-wide convention.
