#!/usr/bin/env bash
# Runs a release download on a bare system, so that a package missing from what it says it needs fails the
# build rather than someone's first try. The .tar.gz is run on Ubuntu with what its README lists; the .deb on
# Ubuntu and the .rpm on Fedora with what they pull in themselves. Needs docker.
#     build/clean-check.sh publish/release/majorsilence-desktop-0.2.0-linux-x64.tar.gz
set -euo pipefail
download="$(realpath "${1:?the release download}")"
source_tree="$(cd "$(dirname "$(readlink -f "$0")")/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

packages=""
program=/usr/lib/majorsilence/Majorsilence.Compositor
case "$download" in
    *.deb) cp "$download" "$work/package.deb"; image=ubuntu:26.04 ;;
    *.rpm) cp "$download" "$work/package.rpm"; image=fedora:44 ;;
    *)
        tar -C "$work" -xf "$download"
        mv "$work"/majorsilence-desktop-* "$work/release"
        program=/check/release/Majorsilence.Compositor
        image=ubuntu:26.04
        # The one "apt install" with libraries in it, joined to a line, is what a person is told to run.
        packages="$(sed -e :a -e '/\\$/{N;s/\\\n//;ba' -e '}' "$work/release/README.md" | sed -n 's/^sudo apt install \(libwayland-server0 .*\)$/\1/p')"
        if [ -z "$packages" ]; then
            echo "The README's list of packages was not found." >&2
            exit 1
        fi
        ;;
esac

# Libraries the program only loads when it comes to need them, which starting it would not show. Skia's and
# HarfBuzz's are linked into it.
grep -rhoE '"lib[A-Za-z0-9_+.-]+\.so(\.[0-9]+)*"' "$source_tree/src" --include=*.cs --exclude-dir=obj --exclude-dir=bin \
    --exclude-dir=Majorsilence.Wayland.Generator | tr -d '"' | grep -vE '^lib(HarfBuzz|Skia)Sharp' | sort -u > "$work/libraries"

docker run --rm -v "$work:/check:ro" -e PACKAGES="$packages" -e DESKTOP="$program" "$image" bash -euc '
    if [ -f /check/package.rpm ]; then
        dnf -q -y install --setopt=install_weak_deps=False /check/package.rpm >/dev/null
    else
        apt-get update -qq >/dev/null
        DEBIAN_FRONTEND=noninteractive apt-get install -y -qq --no-install-recommends \
            ${PACKAGES:-/check/package.deb} >/dev/null
    fi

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
    XDG_RUNTIME_DIR=/tmp/runtime timeout 15 "$DESKTOP" --desktop \
        --screenshot /tmp/picture.png > /tmp/log 2>&1 || status=$?
    cat /tmp/log
    # 124: still running when the time was up, as it should be.
    [ "$status" = 124 ] && [ -s /tmp/picture.png ] || { echo "The desktop did not stay up: $status"; failed=1; }
    exit "$failed"
'
echo "$(basename "$download") runs with what it asks for."
