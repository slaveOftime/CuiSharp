# Production readiness and the 1.6.x transition

This is the pre-stable review, not an upstream sync. Report each phase's changes, evidence and
blockers before proceeding. The user approved completing the remaining phases without another
approval round. The user subsequently authorized publication and the RC tag only when ready;
stable publication is not authorized. Do not bump the package
version until Phase 4. Native CUI stays pristine at the current pin.

## Version policy adopted in Phase 4

CuiSharp `1.6.x` targets the CUI `1.6` family. The patch is CuiSharp's own monotonic release
counter, not a promise to equal CUI's patch. Record the exact native version and revision
separately. Use `1.6.0-rc.1` while validating the stable contract, then `1.6.0` after all gates.
Breaking changes after the stable cut require an explicitly documented compatibility policy;
upstream alignment cannot excuse a breaking patch release.

## Phase 1 — native lifetime and runtime hardening

Status: complete; stopped for review before Phase 2.

- Resolve primary keyboard modifiers at runtime (`KeyMods.Primary`), not an enum alias compiled
  into the caller. Migrate repository callers and keep Ctrl/Super native bits unchanged.
- Own the native app handle through create, set-live-frame, frame and destroy. Keep CUI's
  modal resize callback, native input wait and presentation; do not replace them with a render loop.
- Gate worker/hot-reload/live-session wakes against destruction. Retire desktop idle heartbeats.
- Consume native close interception on the window thread. Coalesce close requests, preserve vetoes,
  and capture final placement before destruction. Announce Closed after cleanup, exactly once.
- Contain exceptions at reverse P/Invoke boundaries; rethrow after native cleanup.
- Expose Linux AppId, preserve prerelease labels in diagnostics, and wrap negative series indices.
- Regenerate binding coverage and API documentation from their inputs, never by hand.

Evidence must include real native frames, close/veto behavior, callback failure cleanup, wake
latency against a deliberately long operation interval, and live capture/input. Record each
backend as passed, skipped or untested; a Windows result is not Linux/macOS evidence.

### Phase 1 report

- `dotnet build CuiSharp.slnx -c Release -warnaserror`: passed for net10.0/net11.0, no warnings.
- Full Windows solution tests: 1 363 passed, 1 X11-only test skipped (1 364 total).
- Isolated Linux/X11 verification: 29 passed, 1 Win32-only test skipped (30 selected). Covers
  owned handles/AppId, veto/coalescing/final placement, failure cleanup, worker and reload wakes,
  no idle heartbeat, live input/pixel capture and ended-loop capture refusal. The isolated library
  was built for the WSL host, not packaged; the production glibc-2.31 baseline is unchanged.
- Regeneration and exporter checks: no diff; API baseline reviewed. Native CUI is unchanged at
  `604c93f1564e63d082c2858aca7bfcb8209adbca`; Windows library/archive hashes match provenance.
- Exact-package template gate: passed both app variants, tests, analyzer delivery, headless sessions,
  NativeAOT, installed tool, file-based app and a visible native window.
- Gallery win-x64 NativeAOT: no IL warnings, 3 535 360 B, unchanged from the previous snapshot.
- All desktop shape ceilings passed without changes (see SIZE.md). Explicit identity removal from
  the wake registry avoided 16 384 B of otherwise-rooted equality machinery on MIN.
- 900-frame chart harness: 0.96 ms mean, 0 B managed allocation/frame; existing budget passed.
- NetWasm and .NET WebAssembly: published successfully; Chrome smoke passed WebGL2 and software
  rendering on both, including input/clipboard/IME/touch. The local wasm archive was rebuilt after
  the pull because its old copy lacked the newly added touch-scroll helper exports.
- Full solution/sample/tool format verification and `git diff --check`: passed.

Additional teardown fixes release retained text buffers, reject recursive destruction, stop
without presenting an unbuilt extra frame, and refuse screenshots after a manual loop ends.
Regression fixtures were corrected for X11's mapped-window placement tracking and for the
notification-before-task-completion wake race; no assertion or budget was relaxed.

macOS, native Wayland and ARM64 execution are still untested locally. The previous native access
violation remains open for Phase 3; successful suite runs do not explain it. No version bump,
package publication or stable-contract freeze was performed.

## Phase 2 — intentional stable public API

Status: complete; reported before Phase 3.

### Phase 2 report

- Generated and hand-written controls are direct partial Ui members; copied inputs are scoped.
  Private raw widget/context bindings are separated from eight public Rendering ABI records.
- Reorder has an identity/frame/depth-checked scope, with begin-time copyback and Finish reporting.
  Font spans always copy. DiffRows uses bounded arena storage. Removed enum sentinels and redundant
  constructors; added date conversions and value equality. See [migration](MIGRATING-1.6.md).
- Password and OTP recording preserves identity/state but no value or masked length. New real-input,
  semantic/query/accessibility and allocation tests pass. Ui/window/surface access and viewport
  contracts fail safely in managed code; external-consumer compiler tests cover the new signatures.
- Browser public configuration is separated from internal JS transport. LocationChanged receives
  application routes; the gallery owns its fixture HTML. Both NetWasm and .NET WebAssembly published
  and passed Chrome WebGL2/software smokes, including input, clipboard, IME and touch. One initial
  smoke exposed an unquoted kind query; fixing it to the documented WidgetQuery grammar passed.
- The approved baseline now includes core, Testing and consumer browser API, protected hooks,
  qualified signatures, constraints, defaults, operators and scoped/readonly/ref markers. The API
  exporter and CLI render direct-member calls. A parallel nullable-reflection cache race was fixed
  with thread-local contexts; the approval and formatting tests pass together.
- Warning-as-error net10/net11 solution build passed. Full Windows solution: 1 407 passed, 1 X11-only
  skip, 1 408 total, 61.9 s reported test wall time. Generator/exporter and API regeneration passed.
- All size ceilings unchanged and passed: MIN 1 233 920, TABLE 1 266 176, CHART 1 291 264,
  FORM 1 270 784, RICH 1 299 456 bytes. Chart: 0.96 ms mean, 0 B/frame.
- Evidence: artifacts/phase2 (build/test/size/browser sessions and size.csv). Native pin unchanged.

Complete final formatting, exact-package/template, Linux and repeated runtime verification are
combined into Phases 3/4's final gates; no stable release claim is made. The historical terminal
access violation is still open for Phase 3.

- Review raw interop visibility against consumer-compiled browser sources and custom renderers.
  Internalizing everything without a replacement contract would break those sources.
- Evaluate direct partial Ui members versus generated extension carriers. Preserve trimming,
  declaration grouping, analyzers and source generation; measure before claiming a size benefit.
- Separate browser implementation/test hooks from application configuration.
- Review reorder lifetimes, enum sentinels, compatibility constructors, naming, result semantics,
  span inputs and value types. Make frame/thread/post-loop access rules explicit. Remove only APIs
  whose replacement is demonstrably better.
- Harden semantic-value privacy. Source inspection shows `Ui.TextField` records the managed value
  even when `InputOpts.Password` is true; recording is opt-in, but sensitive input must not leak
  into tree/CLI output. Pin redaction with a behavior test before changing the recording contract.
- Produce a readable approved API baseline for every shipped assembly and browser contract.
- Document each breaking change and migrate samples/templates in the same change.

## Phase 3 — tests that provide evidence

Status: audit and bounded fixes complete; release blockers reported before Phase 4.

### Phase 3 report

- Removed 209 false-success Windows guards from portable native/headless tests across 29 files;
  display and Win32/COM checks report real platform skips. No assertions were removed. The guard
  worker's write scope/report and reviewed diff are in artifacts/phase3.
- All 347 native record sizes/offsets remain independently checked against libclang, now in one
  report with every failing record/field and both values. Added [test map](TESTING.md).
- README's five C# recipes compile against actual assemblies. Fixed the uncapturable span painter,
  invalid dialog using syntax, missing namespaces and undeclared test-page owner. Moved the dark
  pickers regression into the isolated gallery collection and removed tree-drag debug file writes.
- Terminal owns a stable unmanaged descriptor as well as its text/line blocks; CUI retains that
  descriptor through deferred paint. Compacting collections preserve scrollback and pixels; clearing
  changes those pixels, and release is idempotent. Old-wrapper isolated runs did not reproduce the
  historical access violation or descriptor movement: its historical cause remains unproven.
- Warning-free net10/net11 build passed. Windows full solution: 1 064 passed, 1 skip, 1 065 total,
  68.2 s reported wall time. No latency target is claimed. TRX aggregates identify NativePackaging
  (35 cases, 41.25 s) and ToolArgument (71, 22.66 s) as the expensive suites; their parallel sums are
  not elapsed suite time and their independent real consumers are retained.
- Isolated Linux/X11 full suite: 980 passed, 29 platform skips, 3 failed, 1 012 total, 39.1 s.
  All three failures are LoadSystemCjk creation routes: a managed probe finds a local CJK face,
  while native common-path bootstrapping does not paint it. Explicit fallback tests passed. The
  package-fixture restore error was fixed by allowing genuine SDK reference packs, then verified.
  Native was built only inside the isolated source tree, never packaged; glibc floor unchanged.
- Generator self-tests: 24 passed. Full solution/sample/tool formatting completed. Final exporter
  and repeated Windows checks are recorded with Phase 4 gates.

Stable release remains blocked by the observed Linux CJK gap and unproven historical crash cause;
macOS/Wayland/ARM64 execution also remains unverified locally. Phase 4 prepares an RC and verifies
packages without publication, tags, native patches, relaxed assertions or increased budgets.

- Remove Windows-only guards from portable native/headless tests; use real skips for platform-only
  tests and fail on missing required native assets in CI.
- Classify suites by safety/ABI, runtime, compiler/analyzer, tool/protocol, package and documentation.
- Review duplicate tests and self-tests of helpers declared only inside tests. Retain independent
  ABI checks and tests capable of detecting a real regression.
- Measure subprocess/build/pack costs and shared-resource ownership before consolidating fixtures.
- Compile published examples and check meaningful pixels/state, not merely successful execution.
- Investigate the previously recorded native access violation; passing reruns do not resolve it.

There is no test-count quota or promised 15-second suite. In the initial audit 347 generated ABI
cases took about 0.26 seconds, while subprocess-heavy suites were much more expensive. Summed
per-test durations overlap under parallel execution and are not additive wall time. Reduce
maintenance and latency without hiding failure locations or deleting safety coverage.

## Phase 4 — packaged product and release

Status: RC preparation and local dry run complete. Stable release is **not cleared**.

### Phase 4 report

- Set the four hand-edited stamps to 1.6.0-rc.1; README/catalog/dated notes agree. Release preflight
  also rejects mismatched native major/minor families. It now checks out the submodule before that
  check. No tag, push, package publication, Pages deployment or remote workflow dispatch was done.
- Generated native CMake version (1.6.0) and exact revision into assembly metadata and diagnostics;
  an independent source/Git identity test passes. Native revision/repository remain unchanged.
- The API exporter self-test caught three stale carrier/scoped expectations; fixed those and emitted
  static-member metadata explicitly. The exporter self-test and catalog parity/CLI tests pass.
- Final warning-as-error net10/net11 build passed. Full Windows solution: 1 065 passed, 1 X11-only
  skip, 1 066 total, approximately 61 s reported wall time. No retry or assertion relaxation.
- The gallery initially grew to 3 621 888 B, over its unchanged 3.40 MiB ceiling. A same-SDK/native-pin
  baseline worktree reproduced 3 535 360 B. Link maps showed duplicated page widget bodies and GC
  information. Sharing generated bodies (NoInlining) reduced the gallery to **3 514 368 B**, and
  both frame/allocation and size gates passed. Experiments on Handle inlining/readonly Ui did not
  help and were reverted; access guards remain intact. No API, feature or budget was removed.
- All final app-shape ceilings passed: hello 870 912, MIN 1 234 432, TABLE 1 265 664,
  CHART 1 291 264, FORM 1 271 296, RICH 1 299 968 bytes. Frame: **0.96 ms**, **0 B/frame**.
  Gallery NativeAOT had no IL2xxx/IL3xxx warnings. SIZE/PERFORMANCE record measured snapshots.
- Packed exactly CuiSharp, Testing, Tools and Templates at the RC version. Inspected required
  assemblies/XML, core symbols, analyzer/code-fix outputs, SDK/targets/browser sources/archive,
  tool command, template files, Testing dependency and actual native hashes/provenance. Local native
  package assets are win-x64 only; complete five-RID release assembly still needs remote runners.
- Exact packed template consumers passed both variants (41 and 25 tests), analyzer delivery,
  installed CLI/docs/API, headless sessions, Unicode diagnostics, NativeAOT and visible window/input.
  App: 2 442 752 B; mini: 1 456 640 B. Both template browser flavors/renderers passed smoke.
- Gallery NetWasm/.NET WebAssembly × WebGL2/software smokes passed on the final shared-wrapper build,
  including clipboard/IME/touch. Full regeneration NoDiff, exporter --check, generator self-tests
  (24), complete solution/sample/tool format verification and git diff --check passed.
- Final isolated Linux/X11 on the RC/shared-wrapper source: **981 passed, 29 skipped, 3 failed**,
  1 013 total, 32.6 s. The same three CJK creation routes failed; no new runtime/ABI/privacy failure.
  Source identity uses read-only native Git metadata. Host-built native assets were not packaged.
- Evidence: artifacts/phase4/final-gates.log, final-size.csv, frame.txt, linux-final.log, packages/;
  map-diff.txt, baseline.map.xml and baseline-build.log retain the isolated size investigation;
  the temporary baseline worktree was removed after its process exited. Owned workers were stopped
  after releasing ownership; verification logs retained.

### Release decision and outstanding gates

**Do not publish stable 1.6.0 yet.** The Linux CJK bootstrap discrepancy is resolved, and macOS,
ARM64, Wayland, five-RID assembly and the remote dry run now have independent evidence. What stays
open before stable: the historical terminal fault's exact cause (the unsafe lifetime is fixed and
stress passes, but the original fault was never reproduced), an intermittent runtime-side allocation
on some hosted Windows runners, and the documented accessibility/IME/signing limits. Those are
stable-release decisions; they do not block a pre-release whose limitations are published. The RC is
not represented as production-certified.

- Validate metadata, symbols, analyzer outputs, native/browser assets and exact-package consumers.
- Consolidate version stamping according to the repository's release rules; add native provenance
  to diagnostics/assembly metadata and check upstream-family alignment.
- Repair stale documentation and explicitly state accessibility, IME, platform and signing limits.
- Run all build, test, regeneration, format, template, AOT, performance, size and browser gates.
- Review the release dry run before choosing the stable tag. Do not infer production readiness
  from a test count, a green local build, or a version change.

## RC1 release-validation follow-up

The user authorized finishing the outstanding validation and publishing 1.6.0-rc.1 when ready.

- The Linux CJK discrepancy is resolved: this host has DroidSansFallbackFull.ttf, absent from
  native's common-path list. One shared managed creation bootstrap calls native discovery first
  and supplements Droid/local Noto only on a miss. No native patch or duplicate successful load.
- Isolated Linux/X11 full suite: 984 passed, 29 platform skips, 1 013 total; all font tests pass.
  Windows after the follow-up tests: 1 066 passed, 2 backend skips, 1 068 total, with crash capture.
- Three independent TerminalLifetimeTests runs pass, including 768 deferred-paint/compacting-GC
  frames and repeated context teardown per run. The historical fault's exact cause remains
  unproven, but the concrete unsafe lifetime is fixed and no current fault was observed. This
  uncertainty is disclosed for the RC; it is not represented as a reproducible unresolved crash.
- Gallery remains 3 514 368 B, chart 0.98 ms and 0 B/frame; unchanged budgets pass.
- Remote CI now includes isolated Weston/Wayland execution and an actual macOS ARM64 host, in
  addition to the existing Windows/Linux x64/ARM64 and macOS x64 execution/link checks.
- Remote CI (`51928896884`, `da52883`) passed every job: format, regeneration, workflow contracts,
  five native builds, browser smoke (both flavors × WebGL2/software), build+test on win-x64,
  win-arm64, linux-x64, linux-arm64 and osx-x64, packaged consumers on four RIDs, NativeAOT on five
  RIDs, macOS scaffold + ARM64 link, **native Wayland execution**, and **macOS ARM64 execution**.
- Native Wayland execution ran under Weston headless-pixman on a real runner: notably the first
  attempt failed because the test project force-copied the X11 `libcui.so` over the Wayland pair;
  removing that duplicate copy (the core project already selects the pair) made 20/20 tests pass,
  including a real Wayland window, screenshot, wakes, close and terminal stress.
- macOS ARM64 execution on `macos-15` (real `arm64` host check): 41 template tests and 969 suite
  tests passed with 43 platform skips; the published arm64 gallery produced a real 1024×653 PNG.
  A preceding attempt was cancelled by GitHub for lack of a runner; that was not a product result.
- Release dry run (`51928896809`, same commit) passed preflight, five native builds, browser verify,
  pack-and-verify, and the exact-package template gate; publish/release/pages were skipped by design.
  Downloaded artifacts were re-verified locally: four packages plus core symbols, all five RIDs,
  both Wayland pairs, the wasm archive, pin `604c93f`, and **14/14 packaged native hashes matching
  provenance** (an earlier local "mismatch" was case handling in the ad-hoc checker).
- Decision: the RC gates were met and `1.6.0-rc.1` was published as a pre-release.
- Release run `51951632279` (tag `v1.6.0-rc.1`) passed preflight, five native builds, browser
  verification, pack-and-verify, NuGet push, the GitHub pre-release and Pages. All five pushes
  returned HTTP 201; nuget.org served all four packages and the symbol package, and the browser
  gallery responded 200 with its wasm payload.
- The published packages were then consumed **from nuget.org** in an isolated template hive, package
  cache and tool path: the template scaffolded `CuiSharp/1.6.0-rc.1`, its app and tests built with
  `-warnaserror` and passed 41/41 tests, the NativeAOT app published at 2,444,800 B with no native
  library beside it, the published tool answered `docs`/`api` offline and drove the published
  headless build to a real semantic tree, and the downloaded package matched provenance for 14
  native files across all five RIDs. The fixture's own retries were checker bugs (a quoted attribute,
  the test project's package references, a missing build, `--no-build` paired with `--app`); the
  product failed none of them, and the tool correctly rejected the invalid option pair.
- Stable `1.6.0` still requires resolving or explicitly accepting the remaining stable-contract
  items below.

## Corrections to the initial audit

Background operations off Windows already armed timed frames: completions could be delayed,
not necessarily lost forever. Native CUI already exposes the app's native window/display with
NULL as the current app; retaining the actual app handle removes dependence on that global
fallback and enables lifetime-safe cross-thread wakes and screenshots. Platform validation
must support those capabilities before they are claimed as verified.
