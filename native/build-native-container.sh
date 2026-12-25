#!/usr/bin/env bash
# Builds the Linux native libraries inside an image whose glibc is the one the package
# promises, and puts the result where build-native.sh would:
#
#   ./native/build-native-container.sh [image]     # debian:11 by default, glibc 2.31
#
# glibc merges and moves symbols between releases — libpthread's are in libc from 2.34 —
# so a .so linked on a newer image refuses to load on an older one, and the failure shows
# up in a consumer's container, not here. Building on the baseline image is what makes the
# promise true rather than inherited from whichever runner happened to compile it.
#
# Both window backends are built: the X11 pair and the Wayland pair, because CUI picks its backend
# when it is compiled and a package has to serve either display server (see build-native.sh).
#
# Needs docker; the image is pulled on first use. Runs as root inside the container, so the
# files it writes are root-owned unless it is told whose they should be: HOST_UID/HOST_GID are
# handed in and the outputs are chowned at the end, which is what keeps a local run from
# leaving a `runtimes/` that `rm`, `git clean` or the next non-root build cannot touch.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo="$(cd "$here/.." && pwd)"
image="${1:-debian:11}"
baseline="${CUI_GLIBC_BASELINE:-2.31}"
owner="$(id -u):$(id -g)"
# Git's submodule metadata may live outside the directory mounted into Docker (for example,
# an Actions checkout). Read identity on the host and carry it into the baseline build.
revision="$(git -C "$here/CUI" rev-parse HEAD)"

if ! command -v docker >/dev/null; then
  echo "docker is needed to build on the $image baseline image" >&2
  exit 1
fi

echo "==> building in $image (glibc baseline $baseline)"
# The script arrives on stdin, quoted, so it is the same bytes the file holds and no host-side
# expansion reaches it; what the container needs from here comes through -e.
docker run --rm -i \
  -v "$repo:/work" \
  -w /work \
  -e CUI_GLIBC_BASELINE="$baseline" \
  -e CUI_SOURCE_REVISION="$revision" \
  -e HOST_OWNER="$owner" \
  -e CUI_BACKENDS="${CUI_BACKENDS:-x11 wayland}" \
  "$image" \
  bash -s <<'CONTAINER'
set -e
export DEBIAN_FRONTEND=noninteractive
# Bullseye left LTS: deb.debian.org still serves its security index but has
# dropped the .debs it names, so installing anything with a security update
# 404s. archive.debian.org keeps the last point release of every package, and
# it is never refreshed again — hence Check-Valid-Until, or apt would call
# the Release file expired and only warn on its way to the same failure.
sed -i "s|deb.debian.org/debian-security|archive.debian.org/debian-security|" /etc/apt/sources.list
echo "Acquire::Check-Valid-Until \"false\";" > /etc/apt/apt.conf.d/99-archive
apt_options=(-o Acquire::Retries=2 -o Acquire::http::Timeout=15 -o Acquire::https::Timeout=15
             -o APT::Update::Error-Mode=any)
timeout --kill-after=10s 120s apt-get "${apt_options[@]}" update -qq
# X11 headers because CUI's x11 backend needs Xlib; the Wayland headers because its wayland
# backend needs the client libraries, xkbcommon and wayland-scanner for the protocol code.
timeout --kill-after=10s 240s apt-get "${apt_options[@]}" install -y -qq --no-install-recommends \
  build-essential cmake pkg-config libx11-dev libwayland-dev libxkbcommon-dev \
  binutils git ca-certificates curl xz-utils python3-pip >/dev/null

# wayland-protocols 1.31 is the first release with fractional-scale-v1, whose XML CUI scans, and
# bullseye carries 1.20. The package is protocol XML and a .pc file — no code is compiled — so a
# newer copy is installed by hand: the compiler and glibc stay the image's, which is what the
# baseline promise rests on. Pinned, and checked, because the tarball decides what CUI generates.
wp_version=1.31
wp_sha256=a07fa722ed87676ec020d867714bc9a2f24c464da73912f39706eeef5219e238
timeout --kill-after=10s 120s curl -fsSL --retry 2 -o /tmp/wayland-protocols.tar.xz \
  "https://gitlab.freedesktop.org/wayland/wayland-protocols/-/releases/$wp_version/downloads/wayland-protocols-$wp_version.tar.xz"
echo "$wp_sha256  /tmp/wayland-protocols.tar.xz" | sha256sum -c -
tar -C /tmp -xf /tmp/wayland-protocols.tar.xz
install -d /usr/share/wayland-protocols
cp -r "/tmp/wayland-protocols-$wp_version/stable" "/tmp/wayland-protocols-$wp_version/staging" \
      "/tmp/wayland-protocols-$wp_version/unstable" /usr/share/wayland-protocols/
cat > /usr/share/pkgconfig/wayland-protocols.pc <<PC
Name: Wayland Protocols
Description: Wayland protocol files
Version: $wp_version
pkgdatadir=/usr/share/wayland-protocols
PC

# Bullseye ships cmake 3.18, and the CUI 1.3 CMakeLists uses $<CONFIG:Rel,Min>
# with several configurations — an expression that needs 3.19. The submodule
# is pinned and not ours to patch, so build with a current cmake instead; the
# compiler and glibc stay the image version, which is what the baseline
# promise rests on.
timeout --kill-after=10s 120s pip3 install -q --timeout 20 --retries 2 "cmake>=3.28"
echo "    cmake:  $(cmake --version | head -1 | awk "{print \$3}")"
. /etc/os-release
echo "    image:  $PRETTY_NAME"
echo "    glibc:  $(ldd --version | head -1 | awk "{print \$NF}")"
echo "    wayland-protocols: $(pkg-config --modversion wayland-protocols)"
bash native/build-native.sh
# Whatever the build touched is ours inside the container and yours on the host: the
# library, its import file, and the provenance line beside them.
chown -R "$HOST_OWNER" runtimes 2>/dev/null || true
chown "$HOST_OWNER" native/libcui* native/native-provenance.txt 2>/dev/null || true
CONTAINER

# The archive is what a packaged consumer links, so the file it actually got is worth saying.
grep -E 'backends=|requires-glibc|baseline-glibc|built-on' "$here/native-provenance.txt" || true
