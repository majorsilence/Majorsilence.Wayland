#!/usr/bin/env bash
# Builds the desktop and adds it to the login screen as "Majorsilence". Run it as yourself: it asks for
# sudo when it comes to copying. Run it again to update; with --uninstall it takes everything away.
set -euo pipefail
cd "$(dirname "$(readlink -f "$0")")/.."

# DESTDIR installs under another root, without sudo, to see what would be put where.
destination="${DESTDIR:-}"
program="$destination/usr/local/lib/majorsilence"
entry="$destination/usr/share/wayland-sessions/majorsilence.desktop"
target="$destination/usr/lib/systemd/user/majorsilence-session.target"
portals="$destination/usr/share/xdg-desktop-portal/majorsilence-portals.conf"
sharing="$destination/etc/xdg/xdg-desktop-portal-wlr/Majorsilence"
root() { if [ -n "$destination" ]; then "$@"; else sudo "$@"; fi; }

if [ "$(id -u)" = 0 ] && [ -z "$destination" ]; then
    echo "Run this without sudo, so that the build is not left owned by root. It asks for sudo itself." >&2
    exit 1
fi

if [ "${1:-}" = "--uninstall" ]; then
    root rm -f "$entry" "$target" "$portals" "$sharing"
    root rm -rf "${program:?}"
    echo "Removed."
    exit 0
fi

missing=""
for package in libfontconfig-dev libfreetype-dev; do
    dpkg -s "$package" >/dev/null 2>&1 || missing="$missing $package"
done
if command -v dpkg >/dev/null && [ -n "$missing" ]; then
    echo "Building needs:$missing. Install with: sudo apt install$missing" >&2
    exit 1
fi

dotnet publish src/Majorsilence.Compositor -c Release -r linux-x64 -o publish/compositor

root install -d "$program" "$(dirname "$entry")"
root install -m 755 publish/compositor/Majorsilence.Compositor build/session/majorsilence-session "$program/"
# Skia and HarfBuzz are inside the program now; earlier installs had them beside it.
root rm -f "$program/libSkiaSharp.so" "$program/libHarfBuzzSharp.so"
root install -m 644 build/session/majorsilence.desktop "$entry"
root install -D -m 644 build/session/majorsilence-session.target "$target"
root install -D -m 644 build/session/majorsilence-portals.conf "$portals"
root install -D -m 644 build/session/xdg-desktop-portal-wlr.conf "$sharing"
if [ ! -x /usr/libexec/xdg-desktop-portal-wlr ]; then
    echo "For screen sharing in browsers and calls, also: sudo apt install xdg-desktop-portal-wlr pipewire"
fi
echo "Installed. Log out, pick your name, then choose \"Majorsilence\" with the gear at the bottom right."
