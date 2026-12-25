#!/usr/bin/env bash
# Builds CUI into native/ for Linux and macOS:
#   Linux  — libcui.so (JIT) and libcui.a (NativeAOT) for X11, plus libcui-wayland.so and
#            libcui-wayland.a for the native Wayland backend
#   macOS  — libcui.dylib (JIT) and libcui.a (NativeAOT), Cocoa backend
#
#   ./native/build-native.sh [path-to-CUI-checkout]
#
# CUI picks its window backend when it is compiled, so one library cannot serve both Linux display
# servers: the Wayland build is a second pair of artifacts beside the X11 one, and the package lets
# an app name the pair it wants (see src/CuiSharp/build/CuiSharp.targets).
#
# Defaults to the CUI submodule next to this script. Requires cmake, a C compiler and,
# on Linux, the X11 development headers (apt-get install cmake build-essential libx11-dev). The
# Wayland backend also needs libwayland-dev, libxkbcommon-dev, wayland-protocols 1.31 or newer and
# wayland-scanner; CUI_BACKENDS=x11 builds only the X11 pair on a machine that has none of them.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
src="${1:-$here/CUI}"
# Keep host and cross-built artifacts separate; neither may overwrite the other's provenance.
out="${CUI_OUTPUT_DIR:-$here}"
mkdir -p "$out"
out="$(cd "$out" && pwd)"

if [[ ! -f "$src/CMakeLists.txt" ]]; then
  echo "No CUI checkout at '$src'. Run: git submodule update --init --recursive" >&2
  exit 1
fi

# CUI_PLATFORM=auto picks the backend from the host: x11 on Linux, cocoa on macOS.
# Spelling it out on Linux keeps the build honest about its hard dependencies.
backends=()
if [[ "$(uname)" == "Darwin" ]]; then
  backends=(-DCUI_PLATFORM=cocoa)
  # .NET's macOS baseline is 12.0. Compiling the archive for whatever the build
  # machine runs (26.0 on a runner) makes every object newer than the executable
  # that links it, and ld says so once per object file.
  backends+=(-DCMAKE_OSX_DEPLOYMENT_TARGET="${MACOSX_DEPLOYMENT_TARGET:-12.0}")
  osx_arch="${CUI_OSX_ARCHITECTURES:-$(uname -m)}"
  case "$osx_arch" in arm64|x86_64) ;; *) echo "Unsupported macOS architecture: $osx_arch" >&2; exit 1 ;; esac
  backends+=(-DCMAKE_OSX_ARCHITECTURES="$osx_arch")
  selected=(cocoa)
else
  read -r -a selected <<< "${CUI_BACKENDS:-x11 wayland}"
  for backend in "${selected[@]}"; do
    case "$backend" in
      x11)
        if ! pkg-config --exists x11; then
          echo "Missing X11 headers. Try: sudo apt-get install libx11-dev" >&2
          exit 1
        fi ;;
      wayland)
        if ! pkg-config --exists wayland-client wayland-egl wayland-cursor xkbcommon; then
          echo "Missing Wayland client libraries. Try: sudo apt-get install libwayland-dev libxkbcommon-dev" >&2
          exit 1
        fi
        # fractional-scale-v1 arrived in wayland-protocols 1.31, and CMake scans its XML.
        if ! pkg-config --exists 'wayland-protocols >= 1.31'; then
          echo "wayland-protocols $(pkg-config --modversion wayland-protocols 2>/dev/null || echo none) is too old:" \
               "CUI scans fractional-scale-v1, which needs 1.31 or newer." >&2
          echo "Install a newer wayland-protocols, or build the X11 pair only with CUI_BACKENDS=x11." >&2
          exit 1
        fi
        if ! command -v wayland-scanner >/dev/null; then
          echo "Missing wayland-scanner; it turns the protocol XML into code. Try: sudo apt-get install libwayland-bin" >&2
          exit 1
        fi ;;
      *)
        echo "Unknown backend '$backend' in CUI_BACKENDS; CUI builds x11 or wayland on Linux." >&2
        exit 1 ;;
    esac
  done
fi

# Stage pristine upstream outside the checkout; CMake outputs must not dirty the submodule.
repo="$(cd "$here/.." && pwd)"
# The baseline container runs as root over a runner-owned checkout. Trust this specific source
# directory, not every repository on the host, so Git can read the pinned submodule's identity.
cui_rev="${CUI_SOURCE_REVISION:-$(git -c safe.directory="$src" -C "$src" rev-parse HEAD 2>/dev/null || echo unknown)}"
# Outside the repository on purpose: the container build runs as root, and a
# root-owned artifacts/ later rejects the runner user's pack output with
# "access denied". Scratch in TMPDIR keeps the tree free of root-owned dirs.
stage="$(mktemp -d "${TMPDIR:-/tmp}/cui-native-src.XXXXXX")"
trap 'rm -rf "$stage"' EXIT
tar -C "$src" --exclude='build-*' --exclude=.git -cf - . | tar -C "$stage" -xf -
for patch in "$here"/patches/*.patch; do
  [[ -e "$patch" ]] || continue
  echo "==> patch $(basename "$patch")"
  ( cd "$stage" && git apply "$patch" ) || { echo "native patch failed to apply: $patch" >&2; exit 1; }
done
src="$stage"

# nproc is GNU coreutils; getconf works on both Linux and macOS.
jobs="$(getconf _NPROCESSORS_ONLN)"

# The library CUI builds is always `libcui`; the file each Linux backend lands under says which one
# it is, so the two Linux pairs sit side by side in native/ and in the package. Cocoa has no second
# pair to be told apart from, so it keeps the plain names.
suffix_for() {
  case "$1" in
    x11|cocoa) echo "" ;;
    *) echo "-$1" ;;
  esac
}
shared_for() {
  if [[ "$(uname)" == "Darwin" ]]; then echo "libcui.dylib"; else echo "libcui$(suffix_for "$1").so"; fi
}
archive_for() {
  if [[ "$(uname)" == "Darwin" ]]; then echo "libcui.a"; else echo "libcui$(suffix_for "$1").a"; fi
}

produced=()
for backend in "${selected[@]}"; do
  echo "==> $backend"
  # One build directory per backend: CMake caches the platform, so a second configure in the same
  # directory would only reconfigure the first backend instead of building the second.
  cmake -S "$src" -B "$src/build-$backend-shared" -G "Unix Makefiles" \
        -DCMAKE_BUILD_TYPE=Release -DCUI_BUILD_TESTS=OFF -DCUI_BUILD_EXAMPLES=OFF \
        -DCUI_WITH_APP=ON -DCUI_PLATFORM="$backend" -DCUI_BUILD_SHARED=ON "${backends[@]}"
  cmake --build "$src/build-$backend-shared" -j"$jobs"
  echo "==> $backend (static, for NativeAOT)"
  cmake -S "$src" -B "$src/build-$backend-static" -G "Unix Makefiles" \
        -DCMAKE_BUILD_TYPE=Release -DCUI_BUILD_TESTS=OFF -DCUI_BUILD_EXAMPLES=OFF \
        -DCUI_WITH_APP=ON -DCUI_PLATFORM="$backend" "${backends[@]}"
  cmake --build "$src/build-$backend-static" -j"$jobs"

  # VERSION/SOVERSION turn the shared build into libcui.so.1.5.0 plus symlinks; cp follows the
  # unversioned link, which is the name a dynamic load asks for.
  for built in libcui.dylib libcui.so; do
    if [[ -f "$src/build-$backend-shared/$built" ]]; then
      cp "$src/build-$backend-shared/$built" "$out/$(shared_for "$backend")"
    fi
  done
  cp "$src/build-$backend-static/"libcui.a "$out/$(archive_for "$backend")"
  produced+=("$(shared_for "$backend")" "$(archive_for "$backend")")
done

# Name the files this platform produced; `ls` on the ones it does not build would
# fail the pipeline and, under set -e, the script with it.
for f in "${produced[@]}"; do
  ls -l "$out/$f" | awk '{printf "    %-20s %8.0f KB\n", $9, $5/1024}'
done

# The ABI a Linux package promises, checked rather than inherited from whichever image
# happened to build it: a .so linked against a newer glibc loads on nothing older, and
# that failure surfaces in a consumer's environment, not here.
baseline="${CUI_GLIBC_BASELINE:-2.31}"
provenance="$out/native-provenance.txt"
{
  echo "cui-rev=$cui_rev"
  echo "os=$(uname -s)-$(uname -m)"
  case "$(uname -s)-$(uname -m)" in
    Linux-x86_64) echo "rid=linux-x64" ;;
    Linux-aarch64) echo "rid=linux-arm64" ;;
    Darwin-*)
      if [[ "$osx_arch" == "arm64" ]]; then echo "rid=osx-arm64"; else echo "rid=osx-x64"; fi ;;
    *) echo "ERROR: unsupported native build host" >&2; exit 1 ;;
  esac
  echo "backends=${selected[*]}"
  echo "built-on=$( . /etc/os-release 2>/dev/null && echo "${PRETTY_NAME:-unknown}" || echo unknown)"
  echo "cc=$("${CC:-cc}" --version 2>/dev/null | head -1)"
} > "$provenance"

if [[ "$(uname)" != "Darwin" ]] && command -v objdump >/dev/null; then
  # The newest symbol any produced library needs, which is the newest one the package promises:
  # the Wayland pair loads through the same loader as the X11 pair.
  required=""
  for f in "${produced[@]}"; do
    case "$f" in *.so)
      used="$(objdump -T "$out/$f" | grep -o 'GLIBC_[0-9.]*' | sed 's/GLIBC_//' | sort -Vu | tail -1)"
      if [[ -n "$used" && -n "$required" ]]; then
        required="$(printf '%s\n%s\n' "$required" "$used" | sort -V | tail -1)"
      elif [[ -n "$used" ]]; then
        required="$used"
      fi ;;
    esac
  done
  echo "requires-glibc=$required" >> "$provenance"
  echo "baseline-glibc=$baseline" >> "$provenance"
  if [[ -n "$required" && "$(printf '%s\n%s\n' "$baseline" "$required" | sort -V | tail -1)" != "$baseline" ]]; then
    echo "ERROR: libcui.so needs glibc $required but the package promises $baseline." >&2
    echo "       Build on an image at or below the baseline (CUI_GLIBC_BASELINE=$baseline)," >&2
    echo "       or raise the promise deliberately and record it in skills/cui-dotnet/native-abi.md." >&2
    exit 1
  fi
fi

# Recorded with the artifact, not reconstructed later: a package that cannot say which
# CUI revision and compiler produced its library is a package nobody can audit.
for f in "${produced[@]}"; do
  if command -v sha256sum >/dev/null; then
    echo "file=$f sha256=$(sha256sum "$out/$f" | cut -d' ' -f1)" >> "$provenance"
  else
    echo "file=$f sha256=$(shasum -a 256 "$out/$f" | cut -d' ' -f1)" >> "$provenance"
  fi
done

echo "Provenance written to $provenance."
echo "Native artifacts ready."
