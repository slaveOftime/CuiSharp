# The native ABI a package promises

A CuiSharp package carries a prebuilt CUI for each supported RID. Those binaries are built once,
on one image, and then load on whatever machine installs the package — so the ABI they were built
against is a promise, not an accident of the build machine.

## Promises

| RID | Native files | Built with | Minimum runtime |
|---|---|---|---|
| `win-x64` | `cui.dll`, `cui.lib` | MSVC v143 (VS 2022), `/MT` static CRT | Windows 10 x64, no VC++ redistributable |
| `win-arm64` | `cui.dll`, `cui.lib` | native `windows-11-arm` runner, MSVC ARM64, `/MT` | Windows 11 ARM64, no VC++ redistributable |
| `linux-x64` | `libcui.so`, `libcui.a`; the Wayland pair at `native/linux-x64/wayland/libcui.{so,a}` | `debian:11`, glibc **2.31** | glibc 2.31 (Debian 11, Ubuntu 20.04); Xlib 1.6 for the X11 pair, `libwayland-client` 1.18 and `libxkbcommon` for the Wayland pair |
| `linux-arm64` | `libcui.so`, `libcui.a`; the Wayland pair at `native/linux-arm64/wayland/libcui.{so,a}` | native `ubuntu-24.04-arm` runner, `debian:11` ARM64, glibc **2.31** | glibc 2.31 on ARM64, the same libraries as `linux-x64` |
| `osx-arm64` | `libcui.dylib`, `libcui.a` | `macos-latest`, `CMAKE_OSX_DEPLOYMENT_TARGET=12.0` | macOS 12 (Monterey) on Apple silicon |

The Windows/Linux ARM64 legs build and pass their gates on hosted `windows-11-arm` and
`ubuntu-24.04-arm` runners. Each RID is compiled on its own CPU/OS runner, never populated by
copying an x64 archive. A local pack labels the flat native build using the SDK's RID (override with
`CuiNativeRid` when needed).
Release packing supplies separate `CuiNativeWinDir`, `CuiNativeWinArm64Dir`, `CuiNativeLinuxDir`,
`CuiNativeLinuxArm64Dir` and `CuiNativeOsxDir`; the package records each RID's own compiler metadata
and hashes. The build's `rid=` stamp is validated against the package path, so a cross-built
archive or an emulated SDK cannot silently label ARM64 bytes as x64.

A glibc-built `.so` records the *newest* versioned symbol it uses, and a loader older than that
refuses the whole library: `version 'GLIBC_2.38' not found`. Building the Linux binaries on a newer
image therefore narrows the promise without anyone choosing it. `native/build-native.sh` refuses to
emit a `libcui.so` that needs a newer glibc than `CUI_GLIBC_BASELINE` (default `2.31`), and writes
what it measured into `native/native-provenance.txt`.

The Linux binaries are built by `native/build-native-container.sh` inside the image named above, not
on the runner: glibc merges and moves symbols between releases (libpthread's are in libc from 2.34),
so a library linked on a newer image refuses to load on an older one. Raising the baseline is a
deliberate act: change the default in the script, the image in the workflows, the table above and
`CuiNative.LinuxFloor` together — a test fails when the last two disagree — and say why in the
release notes.

## What the package records

Every `CuiSharp` package contains `runtimes/native-provenance.txt`, generated at pack time:

```text
CuiSharp 0.1.0 native artifacts
win-x64 cui.dll 24EDF8DB…348C
win-x64 cui.lib FEB51ECF…1C03
repository https://github.com/slaveoftime/CuiSharp @ b27a909…
cui-rev=<CUI submodule revision>
text-shaping=on
os=Linux-x86_64
built-on=Debian GNU/Linux 11 (bullseye)
cc=gcc (Debian 10.2.1-6) 10.2.1 20210110
requires-glibc=2.31
baseline-glibc=2.31
file=libcui.so sha256=…
```

The hashes come from the files as packed, so a consumer that wants to know whether two machines are
running the same CUI has an answer that does not depend on a file listing.

## Two window backends on Linux

CUI picks its window backend when it is compiled: the X11 library cannot open a Wayland surface, and
the Wayland one needs no X server at all. So the package carries both Linux builds and the app says
which one it wants:

```xml
<PropertyGroup>
  <CuiSharpBackend>wayland</CuiSharpBackend> <!-- auto (the default) | x11 | wayland -->
</PropertyGroup>
```

| `CuiSharpBackend` | What the app loads | When |
|---|---|---|
| `auto` or `x11` | `runtimes/<rid>/native/libcui.so` | the default: X11, which also runs on a Wayland desktop through XWayland |
| `wayland` | `native/<rid>/wayland/libcui.so`, copied into the output under the name `libcui.so` | a session with no X server, or one where the native path is wanted: the compositor's own scale (fractional included), its own decorations, no XWayland in the middle |

A NativeAOT publish follows the same switch: `wayland` links the Wayland archive and needs
`libwayland-dev` and `libxkbcommon-dev` on the build machine, because the archive names those
libraries. Which backend a running process ended up with is `CuiDiagnostics.Report().Backend`
(`x11` or `wayland`), read from CUI itself.

The property names a *Linux* backend, so it is read where it can mean something: a cross-platform
project sets it once and still builds, runs and publishes its Windows and macOS outputs with the
host's own backend. Only a publish that names a non-Linux RID is refused, because
`-r win-x64 -p:CuiSharpBackend=wayland` asks for a window that can never exist. The value is read
case- and whitespace-insensitively (`Wayland` works); anything else is an error naming the three it
accepts rather than a build that quietly keeps X11.

Where the library is replaced depends on the build, and it is always the place the app loads from: a
build for one RID flattens its native assets beside the executable, so the `libcui.so` there is the
Wayland one; a portable build flattens nothing and keeps every RID's assets under
`runtimes/<rid>/native/`, so both Linux RIDs are replaced in place — the `libcui.a` beside them too,
so no folder describes two backends at once — while the path `deps.json` names stays exactly what it
was, which is what lets the app find the library.

Where the two differ is worth knowing before choosing: on Wayland a window cannot read or set its
position (`HasPosition` is false, `Monitors` answers nothing), and input methods, dropped files and
touch are not there yet. Those are CUI's own limits for that backend, not the binding's.

The Wayland pair is not under `runtimes/` because NuGet copies everything it finds there into every
app: only an app that asked for it should carry a second 2 MB library and a second archive.

## How a consumer sees the failure early

`build/CuiSharp.targets` matches the RID exactly and fails a NativeAOT publish that cannot be one:

- a RID the package has no archive for (`linux-musl-arm64`, `linux-musl-x64`) is an error naming the
  supported set, instead of linking the wrong architecture's archive;
- a missing archive for a supported RID is an error, instead of a publish that silently depends on
  the shared library and then deletes it;
- an AOT publish that linked statically has `cui.dll`, `cui.lib`, `libcui.so`, `libcui.dylib` and
  `libcui.a` removed from the output directory, on every platform, so "one file" stays true;
- `CuiSharpBackend` is checked before anything is copied: a value that is not `auto`, `x11` or
  `wayland` is an error, and so is `wayland` on a RID whose Wayland pair this package does not carry.

## Clean-consumer check

The release gates ask for the package to be proven in a consumer that does not rebuild it:

```sh
dotnet pack src/CuiSharp/CuiSharp.csproj -c Release -o artifacts/packages
dotnet new console -n Smoke -o /tmp/smoke && cd /tmp/smoke
dotnet add package CuiSharp --prerelease -s <repo>/artifacts/packages
dotnet run                                    # JIT: loads runtimes/<rid>/native/
dotnet run --property:CuiSharpBackend=wayland # JIT on the Wayland pair
dotnet publish -c Release -r <rid>            # AOT: links the archive, one executable
```

CI runs exactly that in `ci.yml`'s `packaged-consumer` job, on the oldest supported Linux image
(`ubuntu-22.04`) as well as Windows. ARM64 legs use native Windows/Linux ARM64 runners, with the
native library coming only from the package.
