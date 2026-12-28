#!/usr/bin/env bash
# Runs a release download on a bare Ubuntu, with nothing installed but what its README lists, so that a
# package missing from that list fails the build rather than someone's first try. Needs docker.
#     build/clean-check.sh publish/release/majorsilence-desktop-0.1.0-linux-x64.tar.gz
set -euo pipefail
download="$(realpath "${1:?the release download}")"
source_tree="$(cd "$(dirname "$(readlink -f "$0")")/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

tar -C "$work" -xf "$download"
mv "$work"/majorsilence-desktop-* "$work/release"
# The one "apt install" with libraries in it, joined to a line, is what a person is told to run.
packages="$(sed -e :a -e '/\\$/{N;s/\\\n//;ba' -e '}' "$work/release/README.md" | sed -n 's/^sudo apt install \(libwayland-server0 .*\)$/\1/p')"
if [ -z "$packages" ]; then
    echo "The README's list of packages was not found." >&2
    exit 1
fi

# Libraries the program only loads when it comes to need them, which starting it would not show. Skia's and
# HarfBuzz's are linked into it.
grep -rhoE '"lib[A-Za-z0-9_+.-]+\.so(\.[0-9]+)*"' "$source_tree/src" --include=*.cs --exclude-dir=obj --exclude-dir=bin \
    --exclude-dir=Majorsilence.Wayland.Generator | tr -d '"' | grep -vE '^lib(HarfBuzz|Skia)Sharp' | sort -u > "$work/libraries"

docker run --rm -v "$work:/check:ro" -e PACKAGES="$packages" ubuntu:26.04 bash -euc '
    apt-get update -qq >/dev/null
    DEBIAN_FRONTEND=noninteractive apt-get install -y -qq --no-install-recommends $PACKAGES >/dev/null

    failed=0
    while read -r library; do
        ldconfig -p | grep -qF "$library " || { echo "No $library"; failed=1; }
    done < /check/libraries
    # What it, and the session script, run.
    for program in Xwayland xkbcomp dbus-daemon dbus-update-activation-environment systemctl; do
        command -v "$program" >/dev/null || { echo "No $program"; failed=1; }
    done

    mkdir -m 700 /tmp/runtime
    status=0
    XDG_RUNTIME_DIR=/tmp/runtime timeout 15 /check/release/Majorsilence.Compositor --desktop \
        --screenshot /tmp/picture.png > /tmp/log 2>&1 || status=$?
    cat /tmp/log
    # 124: still running when the time was up, as it should be.
    [ "$status" = 124 ] && [ -s /tmp/picture.png ] || { echo "The desktop did not stay up: $status"; failed=1; }
    exit "$failed"
'
echo "The release runs with the listed packages."
