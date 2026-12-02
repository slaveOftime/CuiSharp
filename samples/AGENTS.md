# AGENTS.md — samples

Start with [README.md](README.md): it is the run, publish and headless recipe for every file in this
folder. This page is how to change one.

## What a sample is

One `.cs` file that runs with `dotnet run <file>.cs`. Two shapes exist, and a sample picks one:

- `#:package CuiSharp@<version>` — the six packaged samples, built against the published library.
- `#:project ../src/CuiSharp/CuiSharp.csproj` — `theme-generator.cs` only, which tracks this checkout.

Rules for the file itself:

- The directive block comes first, then `using`s, then a banner comment: what it is, the `run` /
  `ship` / `iterate` commands, and the order to read it in. Keep that banner true.
- Top-level statements only for the entry point (`return App.Run();`). Everything else is a class.
- Read top to bottom in the order the app is built: entry → window shell → panels → model. Do not
  scatter one feature over the file; a section that draws sits next to the state it draws.
- One file per sample is the constraint, not an excuse for one class: split the model (`ThemeSpec`,
  `ColourSlot`) out of the UI class rather than adding fields and methods to it.

## C# style

`.editorconfig` is the source of truth and `pwsh tools/format.ps1` applies it; these are the rules
that matter when you read the diff:

- **Braces on everything.** An `if`, a `for`, a `while` gets a block even for one statement.
- **Name the type.** `List<Doc> docs = new();` — no `var`, and `new()` because the declaration
  already says what it is. Collection expressions (`[a, b]`), pattern matching (`is { } x`,
  `is not null`, switch expressions) cover the rest. `var` survives only where it is required: an
  anonymous type, or a pattern (`case var x`).
- File-scoped namespaces (gallery only — a sample has none), `using`s outside the namespace, and
  `System.*` first.
- `private` fields are `_camelCase`; `static readonly` data is `PascalCase`; a method that draws a
  region is `DrawX`, and one that builds a widget row is named for the row.
- A comment explains *why*, above the thing it explains. Do not narrate what the next line does.
- No LINQ, no closures, no string building per frame in anything a frame calls.

## Frames

- A frame is synchronous. Never `await`, block, or touch the disk from it; start work elsewhere and
  read the result.
- `Ui` and every scope are `ref struct`: `using` on all of them, `if (scope)` before drawing into a
  conditional container.
- Steady-state draw allocates 0 B. Hoist labels and ids into `static readonly` fields, pass
  interpolation straight to a widget, and give a repeated row `ui.Id` or `ui.Keyed`.
- State lives in the class that draws it. A control reads and writes the app's own fields; the theme
  tokens are the one piece of state written back into `ui.Style` every frame, because a theme or
  accent switch rebuilds CUI's palette.

## Colour and theme

- Draw with tokens (`Color.Foreground`, `Color.Surface`, `ui.Style[Token.Border]`), never a literal
  hex value, so light, dark and the accent keep working.
- A custom colour belongs in a token: `style[Token.Accent] = …` in one place, not at each call site.
- `Color.FromToken(Token.BorderSubtle)` when a token has no static shorthand.

## Verify

```sh
dotnet build <file>.cs -c Release -o .                     # the analyzers run with it
pwsh ../tools/format.ps1                                   # .editorconfig, samples included
dotnet cui png artifacts/shot.png -p samples/<file>.cs --size 1280x840
dotnet cui session -p samples/<file>.cs --script steps.txt  # click, frame, print, png, faults
dotnet cui faults -p samples/<file>.cs                      # must print nothing
```

Look at the picture before saying a layout works, and drive the interaction you changed: a widget
query that matches nothing fails the whole script, which is the cheap way to find out that a control
moved. Run `pwsh ../tools/format.ps1 -Verify` before you push.
