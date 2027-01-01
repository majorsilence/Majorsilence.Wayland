#!/usr/bin/env bash
# Builds the desktop and adds it to the login screen as "Majorsilence". Run it as yourself: it asks for
# sudo when it comes to copying. Run it again to update; with --uninstall it takes everything away.
# In a release download there is nothing to build: the program is beside this script.
set -euo pipefail
here="$(dirname "$(readlink -f "$0")")"

# DESTDIR installs under another root, without sudo, to see what would be put where.
destination="${DESTDIR:-}"
# The packages put it under /usr.
prefix="${PREFIX:-/usr/local}"
program="$destination$prefix/lib/majorsilence"
entry="$destination/usr/share/wayland-sessions/majorsilence.desktop"
target="$destination/usr/lib/systemd/user/majorsilence-session.target"
portals="$destination/usr/share/xdg-desktop-portal/majorsilence-portals.conf"
files="$destination$prefix/share/applications/majorsilence-files.desktop"
defaults="$destination$prefix/share/applications/majorsilence-mimeapps.list"
sharing="$destination/etc/xdg/xdg-desktop-portal-wlr/Majorsilence"
root() { if [ -n "$destination" ]; then "$@"; else sudo "$@"; fi; }

if [ "$(id -u)" = 0 ] && [ -z "$destination" ]; then
    echo "Run this without sudo, so that the build is not left owned by root. It asks for sudo itself." >&2
    exit 1
fi

if [ "${1:-}" = "--uninstall" ]; then
    root rm -f "$entry" "$target" "$portals" "$sharing" "$files" "$defaults"
    root rm -rf "${program:?}"
    echo "Removed."
    exit 0
fi

if [ -x "$here/Majorsilence.Compositor" ]; then
    binary="$here/Majorsilence.Compositor"
    session="$here/session"
else
    cd "$here/.."
    missing=""
    for package in libfontconfig-dev libfreetype-dev; do
        dpkg -s "$package" >/dev/null 2>&1 || missing="$missing $package"
    done
    if command -v dpkg >/dev/null && [ -n "$missing" ]; then
        echo "Building needs:$missing. Install with: sudo apt install$missing" >&2
        exit 1
    fi

    case "$(uname -m)" in aarch64) arch=arm64 ;; *) arch=x64 ;; esac
    dotnet publish src/Majorsilence.Compositor -c Release -r "linux-$arch" -o publish/compositor
    binary=publish/compositor/Majorsilence.Compositor
    session=build/session
fi

root install -d "$program" "$(dirname "$entry")"
root install -m 755 "$binary" "$session/majorsilence-session" "$program/"
# Skia and HarfBuzz are inside the program now; earlier installs had them beside it.
root rm -f "$program/libSkiaSharp.so" "$program/libHarfBuzzSharp.so"
sed "s|/usr/local/|$prefix/|g" "$session"/majorsilence.desktop | root tee "$entry" >/dev/null
root chmod 644 "$entry"
# The file manager, which is the same program, and which opens folders in this session unless another is chosen.
sed "s|/usr/local/|$prefix/|g" "$session"/majorsilence-files.desktop | root install -D -m 644 /dev/stdin "$files"
root install -D -m 644 "$session"/majorsilence-mimeapps.list "$defaults"
root install -D -m 644 "$session"/majorsilence-session.target "$target"
root install -D -m 644 "$session"/majorsilence-portals.conf "$portals"
root install -D -m 644 "$session"/xdg-desktop-portal-wlr.conf "$sharing"
if [ ! -x /usr/libexec/xdg-desktop-portal-wlr ]; then
    echo "For screen sharing in browsers and calls, also: sudo apt install xdg-desktop-portal-wlr pipewire"
fi
echo "Installed. Log out, pick your name, then choose \"Majorsilence\" with the gear at the bottom right."
