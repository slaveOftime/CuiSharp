# What the tests prove

Run `dotnet build CuiSharp.slnx -c Release -warnaserror` before `dotnet test CuiSharp.slnx -c Release
--no-build`. The core and Testing packages target .NET 10 and 11; the main regression suite executes
on .NET 10. Browser execution is a separate gate, not a desktop assembly test.

| Evidence | Representative suites | Failure it must detect |
|---|---|---|
| ABI and memory safety | GeneratedAbi, EnumContract, InOutArrayWriteBack, TerminalLifetime, ReorderScope, SurfaceContract | Changed native sizes/offsets, bad counts, borrowed memory, stale scopes/contexts |
| Runtime and pixels | FrameLifecycle, GalleryPage, NewComponent, ImageApi, SensitiveValue, TestingHarness | Broken input/state, missing paint, sensitive values, steady-state allocation |
| Desktop lifecycle | WindowRuntime, WindowLifecycle, WindowControl, HotReloadWake | Lost/vetoed close requests, destroyed-handle wakes, callback cleanup, stale captures |
| Consumer compiler/analyzer | StableApiCompiler, UiCompiler, ConvenienceCompiler, Analyzer, CodeFix | API that compiles only inside this assembly; missing immediate-mode diagnostics |
| Tool and protocol | ToolArgument, ToolResolution, LiveControl, ApiCatalogCli, DocsCommand | Rejected documented commands, wrong resolution, incomplete live frames or offline docs |
| Package and documentation | NativePackaging, TemplateVersion, PublicSurface, ReadmeCompiler, ShippedDoc, DocumentationDrift | Wrong RID/archive, stale versions/API/docs, unusable published examples |

## Real execution versus skips

Portable native/headless tests run on every supported host. Missing native assets fail: installing
only the managed DLL does not count as verification. Windows COM/message tests use actual xUnit
skips elsewhere. Display tests use DesktopFact/DesktopTheory and opt in with
`CUISHARP_WINDOW_TESTS=1` only after providing an X11/Cocoa display. Non-Windows monitor tests assert
the documented empty response instead of claiming a Windows display was checked.

CI supplies the production native artifacts. Local Linux verification may build an isolated host
library, but must not package it or raise the declared glibc 2.31 floor. Windows passing does not
prove macOS, Wayland or ARM64 execution. Browser tests publish **both** targets and check WebGL2
and software paint, real input/clipboard/IME/touch; a successful publish is not a smoke pass.

## Consolidation and cost

The 347 generated ABI records now run in one assertion report. Every libclang size/offset remains
checked, and all mismatches name the record/field plus both values; it is not a deletion of ABI
coverage. The old per-record discovery cost was small (about 0.26 s in the original audit), so this
is primarily a simpler maintenance/reporting boundary, not a promised speedup.

Subprocess-heavy package/tool suites remain independent where they prove different published
contracts. Full Windows Phase 2 reported 61.9 s test wall time, including the isolated window/
allocation collection. Sum of parallel TRX test durations is **not** wall time. Do not convert a
slow real package consumer into a source-shape assertion or relax size/allocation budgets to
reach a test-count or latency quota.

One owner runs builds, formatters and package experiments. Tests sharing process-wide desktop
state or allocation counters use ProcessWindowState; the dark pickers regression belongs there
rather than an unclassified probe. Temporary fixture directories are isolated and removed.

## The terminal investigation

CUI's `cui_terminal_ex` stores the supplied buffer descriptor pointer in deferred paint data.
The old wrapper put that descriptor in a managed object field: its ref P/Invoke pin ends at return,
while paint is still pending. Text and line storage were unmanaged already; the descriptor now is
too. Compacting-collection tests assert scrollback and real pixel consistency through deferred
paint, then verify clearing changes the pixels. Disposal is idempotent.

The isolated old-wrapper experiments completed without an access violation and did not observe
descriptor movement on this runtime. This is a verified unsafe lifetime by source, **not** proof
that it caused the historical full-suite crash. Keep that distinction in the release report;
passing repeated suites is useful evidence but cannot retrospectively identify a fault's cause.
