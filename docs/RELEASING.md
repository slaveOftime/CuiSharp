# Releasing

How a version gets from this repository to NuGet. Every command is meant to be pasted; every
number comes from a gate that can fail.

## 1. Decide the version

`Directory.Build.props` holds the `<Version>` every package inherits. CuiSharp `1.6.x` targets the
CUI 1.6 family: the patch is CuiSharp's independent monotonic counter, not CUI's patch. Exact native
version/revision are recorded separately in generated assembly metadata and package provenance.
Stable patches cannot break the public contract just to align upstream. Breaking changes need a
new explicitly documented compatibility boundary.

```xml
<Version>1.6.0-rc.1</Version>
```

The current candidate is not a stable release. [PRODUCTION-READINESS.md](PRODUCTION-READINESS.md)
records observed failures and unverified platforms; do not tag `1.6.0` until the blocking gates are
resolved and reviewed. A local dry run does not prove remote five-RID execution or publication.

Three more files carry the version and are edited by hand at a bump: both templates'
`CuiSharpVersion.defaultValue` (`CuiSharp.App` and `CuiSharp.Mini`), which are the pins a scaffolded
app writes into its project or `#:sdk` directive (`TemplateVersionTests` fails if any disagree),
and the gallery's `ReleaseVersion`. `pwsh tools/regen.ps1` moves `catalog.json`, which is
generated.

Use NuGet SemVer candidates such as `1.6.0-rc.1`, then `1.6.0` only after release approval.
The submodule already points to official CUI master at the recorded 1.6.0-family revision; never
patch it for release preparation. Both templates pin the version they shipped with; pass
`--CuiSharpVersion 1.6.0-rc.1` to choose this candidate. Update the README's SDK example and dated
changelog section alongside the four hand-edited stamps; regenerate the API catalog and native
provenance source with `pwsh tools/regen.ps1`.

## 2. Run every gate

```sh
dotnet build CuiSharp.slnx -c Release -warnaserror
dotnet test  CuiSharp.slnx -c Release
dotnet run tools/format.cs -- -Verify
pwsh tools/regen.ps1 -NoNative -NoDiff
pwsh tools/api-surface.ps1                      # then review the diff of docs/API-SURFACE.txt
pwsh tools/verify-template.ps1                  # dotnet new, build, test, AOT, dotnet cui
dotnet publish samples/CuiSharp.Gallery -c Release -r win-x64
dotnet run -c Release --project src/CuiSharp.Benchmarks -- --fps 900
```

What each one protects:

The Linux native build must run inside the declared ABI baseline (`debian:11`, glibc 2.31), which is
what `release.yml` and `ci.yml` pin; `build-native.sh` fails if the produced `libcui.so` needs more.

| Gate | Fails when |
|---|---|
| `-warnaserror` | a warning appeared, including a nullable or doc-comment regression |
| `dotnet test` | behaviour changed; includes ABI, enum contract, frame allocation and doc drift tests |
| `format --verify-no-changes` | formatting drifted (`dotnet format CuiSharp.slnx` fixes it) |
| `regen -NoDiff` | a generated file is stale, or a generator contract check broke |
| `api-surface.ps1` | the public surface changed — read the diff, that is the review |
| `verify-template.ps1` | what a user gets from `dotnet new` no longer builds, tests, publishes, or is drivable |
| AOT publish | an IL2xxx/IL3xxx warning appeared |
| `--fps 900` | the mean frame time is more than 10 % over the budget in [PERFORMANCE.md](PERFORMANCE.md), or allocation is not 0 B |

## 3. Regenerate the face of the release

```sh
dotnet run tools/snapshots.cs                                     # light, thirty-three pages
dotnet run tools/snapshots.cs -- -Theme dark -Suffix -dark -Pages overview,charts,studio,data
```

The snapshots in `docs/images/gallery` are what the README shows and what a person compares against
their own machine, so they are taken from the app — never edited. Three of them photograph the
machine they ran on: the calendar's today, the year of activity, and the directory the file browser
opens, so their pictures move with the date and the checkout.

## 4. Update the record

- `CHANGELOG.md`: give the version its section, `## [x.y.z] — unreleased` while the work is going
  in and `## [x.y.z] — date` once the release is cut. User-facing facts only (new API, behaviour
  changes, fixes), each with the migration if there is one; detail stays in the pull request. This
  section *is* the release page: `release.yml` runs `tools/release-notes.cs` and publishes it
  verbatim, so a version with no section — or one still marked unreleased — fails the pack job,
  before anything is pushed to nuget.org. Check it locally with
  `dotnet run tools/release-notes.cs -- -Version x.y.z`.
- `skills/cui-dotnet/{llms.txt,api/*.md}` are generated from the headers; check them in the `regen`
  diff rather than editing them by hand. `SKILL.md` beside them is hand-written.

## 5. Pack and inspect

```sh
dotnet pack CuiSharp.slnx -c Release -o artifacts/packages
```

Then open the packages, because a package that looks right in a file listing can still be wrong:

```sh
# the native library, the analyzers, the MSBuild SDK and the targets must be inside the main package
unzip -l artifacts/packages/CuiSharp.*.nupkg | grep -E 'cui\.(dll|lib)|analyzers/|build/|Sdk/'

# the template must carry the whole solution, not just one file
unzip -l artifacts/packages/CuiSharp.Templates.*.nupkg | head -20
```

| Package | Must contain |
|---|---|
| `CuiSharp` | `lib/net10.0/CuiSharp.dll`, each RID's `runtimes/<rid>/native/` files, `runtimes/native-provenance.txt` (revision, compiler, ABI, hashes — see [native-abi.md](../skills/cui-dotnet/native-abi.md)), `analyzers/dotnet/cs/CuiSharp.Analyzers.dll`, `analyzers/dotnet/cs/CuiSharp.CodeFixes.dll`, `Sdk/Sdk.props`, `Sdk/Sdk.targets`, `build/CuiSharp.targets`, `README.md` |
| `CuiSharp.Testing` | `lib/net10.0/CuiSharp.Testing.dll` and a dependency on `CuiSharp` |
| `CuiSharp.Tools` | a `DotnetToolSettings.xml` with `CommandName=dotnet-cui` |
| `CuiSharp.Templates` | `content/CuiSharp.App/…` including the app, its tests and `AGENTS.md` |

`dotnet pack` warns when no native artifacts are found, because a managed-only package installs
cleanly and then fails at the first frame. Release packing must assemble all five RIDs from their
own runners, including the Windows/Linux ARM64 legs. Separate RID directories prevent same-named
archives from replacing each other, and a `rid=` stamp that disagrees with the package path fails
the pack instead of mislabelling an archive.

## 6. Smoke-test the packages the way a user gets them

```sh
mkdir /tmp/nuget-smoke && cd /tmp/nuget-smoke
dotnet new console -n Smoke && cd Smoke
dotnet add package CuiSharp -s <repo>/artifacts/packages
# or name the package as the project's MSBuild SDK for target selection:
#   <Project Sdk="CuiSharp/<version>">
# paste the README's five-line example, then:
dotnet run                       # a window opens
dotnet publish -c Release -r <rid> -p:PublishAot=true
ls bin/Release/net10.0/<rid>/publish/     # one executable, no native library beside it
```

A publish for a RID the package does not carry, or without its archive, is an error naming the RID
and the path — that is the package refusing to ship a binary that would fail at start.

Then the template, from the same local feed:

```sh
dotnet new install <repo>/artifacts/packages/CuiSharp.Templates.*.nupkg
dotnet new cui-app -n FreshApp && cd FreshApp && dotnet test
dotnet tool install --add-source <repo>/artifacts/packages -g CuiSharp.Tools
dotnet cui tree --project CuiSharp.App --no-build
```

## 7. Publish

### Pipeline ownership

- `native.yml` builds each RID once. CI and release consume its artifacts instead of independently
  rebuilding CUI in test, template and AOT jobs. Cache identity includes the pin, build scripts,
  architecture, compiler/runner image and glibc baseline; restored files are checked against provenance.
- Every build uses .NET SDKs 10.0.404 and 11.0.100 from `.github/actions/setup`; the job selects
  11.0.100 explicitly. Update that pair in one place, then run CI and a release dry run.
- macOS runs on `macos-15-intel`, because the hosted ARM64 pool repeatedly failed to acquire jobs.
  CUI is compiled separately for x64 (host tests) and ARM64 (the shipped package). CI executes an x64
  gallery and checks ARM64 linking/architecture; it does **not** claim to have executed ARM64 on Intel.
- Release preflight checks the tag/input against both templates, gallery, README, catalog and dated
  changelog. Neither a version override nor a later successful command can hide an earlier failure.
- Before publication, both browser targets/renderers are exercised and the exact packed packages
  pass the template gate. Pages deploys that already-verified tree after the GitHub release; there
  is no second build or independent tag-triggered deploy. A release is never cancelled by a newer run.
- Job timeouts and failure artifacts bound failures. Tests are not retried automatically and their
  behavioural/allocation assertions are not relaxed to make a workflow green.

Exercise the whole release without pushing packages or deploying Pages:

```sh
gh workflow run release.yml --ref main -f version=1.6.0-rc.1 -f dry_run=true
```

Manual runs default to `dry_run`; publication requires a tag. Confirm the native, browser and pack
jobs succeeded, rather than treating intentionally skipped publish/deploy jobs as missing checks.

`.github/workflows/release.yml` does this on a `v*.*.*` tag: it packs, verifies the package
contents, and pushes with NuGet trusted publishing (OIDC), so no key is stored in the repository.
Tagging is the whole act:

```sh
git tag -a v1.6.0 -m "CuiSharp 1.6.0" && git push --tags
```

To publish by hand instead — a local dry run, or a yanked release — the order matters:
`CuiSharp` first, then `Testing`, `Tools`, `Templates`, because NuGet rejects a package whose
dependency is not there yet. Symbol packages (`.snupkg`) go in the same push.

```sh
dotnet nuget push "artifacts/packages/*.nupkg" -s https://api.nuget.org/v3/index.json -k $NUGET_API_KEY
```

## 8. After

- Check the NuGet page renders the README and the version is listed.
- `dotnet tool update -g CuiSharp.Tools` on a clean machine and run `dotnet cui tree` once.
- Record the numbers the gates printed in the release notes, next to the version.
