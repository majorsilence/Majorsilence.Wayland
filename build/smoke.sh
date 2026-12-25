#!/usr/bin/env bash
# Runs "<program> -smoke" under headless Weston and headless Sway, whichever are installed, and under our own
# compositor if MAJORSILENCE_COMPOSITOR names its binary. The program gets a
# message bus of its own, with no services, in place of the session's: nothing can appear on a real desktop.
set -u
program="$(realpath "$1")"
status=0
ran=0

run() { # name, compositor command...
    local name="$1"; shift
    local runtime pid socket="" code bus="" bus_pid="" dialog=0
    # /tmp keeps the path short: Unix socket names are limited to 107 bytes.
    runtime="$(mktemp -d /tmp/wl-smoke.XXXXXX)"
    env -u WAYLAND_DISPLAY -u DISPLAY XDG_RUNTIME_DIR="$runtime" "$@" > "$runtime/compositor.log" 2>&1 &
    pid=$!
    for _ in $(seq 100); do
        socket="$(find "$runtime" -maxdepth 1 -type s -name 'wayland-*' -printf '%f\n' -quit)"
        [ -n "$socket" ] && break
        sleep 0.1
    done

    if command -v dbus-daemon >/dev/null; then
        cat > "$runtime/bus.conf" <<-'BUS'
			<busconfig>
			  <type>session</type>
			  <listen>unix:tmpdir=/tmp</listen>
			  <auth>EXTERNAL</auth>
			  <policy context="default">
			    <allow send_destination="*" eavesdrop="true"/>
			    <allow eavesdrop="true"/>
			    <allow own="*"/>
			  </policy>
			</busconfig>
		BUS
        dbus-daemon --config-file="$runtime/bus.conf" --nofork --print-address=1 > "$runtime/bus.address" &
        bus_pid=$!
        for _ in $(seq 50); do
            bus="$(head -n 1 "$runtime/bus.address")"
            [ -n "$bus" ] && break
            sleep 0.1
        done
        [ -n "$bus" ] && dialog=1
    fi

    echo "== $name"
    if [ -n "$socket" ]; then
        XDG_RUNTIME_DIR="$runtime" WAYLAND_DISPLAY="$socket" DBUS_SESSION_BUS_ADDRESS="$bus" \
            MAJORSILENCE_SMOKE_DIALOG="$dialog" timeout 30 "$program" -smoke
        code=$?
    else
        echo "$name did not create a socket."
        code=1
    fi

    [ -n "$bus_pid" ] && kill "$bus_pid" 2>/dev/null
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

if [ -n "${MAJORSILENCE_COMPOSITOR:-}" ]; then
    run majorsilence "$(realpath "$MAJORSILENCE_COMPOSITOR")"
fi

if [ "$ran" -eq 0 ]; then
    echo "Neither weston nor sway is installed."
    exit 1
fi
exit "$status"
