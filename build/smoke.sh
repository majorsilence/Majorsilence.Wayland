#!/usr/bin/env bash
# Runs "<program> -smoke" under headless Weston and headless Sway, whichever are installed.
set -u
program="$(realpath "$1")"
status=0
ran=0

run() { # name, compositor command...
    local name="$1"; shift
    local runtime pid socket="" code
    # /tmp keeps the path short: Unix socket names are limited to 107 bytes.
    runtime="$(mktemp -d /tmp/wl-smoke.XXXXXX)"
    env -u WAYLAND_DISPLAY -u DISPLAY XDG_RUNTIME_DIR="$runtime" "$@" > "$runtime/compositor.log" 2>&1 &
    pid=$!
    for _ in $(seq 100); do
        socket="$(find "$runtime" -maxdepth 1 -type s -name 'wayland-*' -printf '%f\n' -quit)"
        [ -n "$socket" ] && break
        sleep 0.1
    done

    echo "== $name"
    if [ -n "$socket" ]; then
        XDG_RUNTIME_DIR="$runtime" WAYLAND_DISPLAY="$socket" timeout 30 "$program" -smoke
        code=$?
    else
        echo "$name did not create a socket."
        code=1
    fi

    kill "$pid" 2>/dev/null
    wait "$pid" 2>/dev/null
    if [ "$code" -ne 0 ]; then
        cat "$runtime/compositor.log"
        status=1
    fi
    rm -rf "$runtime"
    ran=1
}

if command -v weston >/dev/null; then
    run weston weston --backend=headless
fi
if command -v sway >/dev/null; then
    run sway env WLR_BACKENDS=headless WLR_RENDERER=pixman WLR_LIBINPUT_NO_DEVICES=1 sway -c /dev/null
fi

if [ "$ran" -eq 0 ]; then
    echo "Neither weston nor sway is installed."
    exit 1
fi
exit "$status"
