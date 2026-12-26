#!/usr/bin/env bash
# Builds the desktop and adds it to the login screen as "Majorsilence". Run it as yourself: it asks for
# sudo when it comes to copying. Run it again to update; with --uninstall it takes everything away.
set -euo pipefail
cd "$(dirname "$(readlink -f "$0")")/.."

# DESTDIR installs under another root, without sudo, to see what would be put where.
destination="${DESTDIR:-}"
program="$destination/usr/local/lib/majorsilence"
entry="$destination/usr/share/wayland-sessions/majorsilence.desktop"
root() { if [ -n "$destination" ]; then "$@"; else sudo "$@"; fi; }

if [ "$(id -u)" = 0 ] && [ -z "$destination" ]; then
    echo "Run this without sudo, so that the build is not left owned by root. It asks for sudo itself." >&2
    exit 1
fi

if [ "${1:-}" = "--uninstall" ]; then
    root rm -f "$entry"
    root rm -rf "${program:?}"
    echo "Removed."
    exit 0
fi

dotnet publish src/Majorsilence.Compositor -c Release -r linux-x64 -o publish/compositor

root install -d "$program" "$(dirname "$entry")"
root install -m 755 publish/compositor/Majorsilence.Compositor build/session/majorsilence-session "$program/"
root install -m 644 publish/compositor/*.so "$program/"
root install -m 644 build/session/majorsilence.desktop "$entry"
echo "Installed. Log out, pick your name, then choose \"Majorsilence\" with the gear at the bottom right."
