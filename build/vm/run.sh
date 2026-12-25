#!/usr/bin/env bash
# Boots a virtual machine that has nothing but a kernel, udev, our compositor and foot, and drives the
# compositor from outside with drive.py. The host's screen and input devices are not touched.
#
#   build/vm/run.sh COMPOSITOR OUTPUT_DIRECTORY
#
# COMPOSITOR is the published binary. KERNEL names the kernel to boot, if /boot/vmlinuz-$(uname -r) cannot
# be read; its modules are taken from /lib/modules. Needs qemu-system-x86_64, busybox (static), cpio, zstd,
# foot and a font.
set -eu
here="$(cd "$(dirname "$0")" && pwd)"
compositor="$(realpath "$1")"
out="$(mkdir -p "$2" && realpath "$2")"
kernel="${KERNEL:-/boot/vmlinuz-$(uname -r)}"
release="${KERNEL_RELEASE:-$(uname -r)}"
[ -r "$kernel" ] || { echo "Cannot read $kernel; set KERNEL." >&2; exit 1; }

root="$(mktemp -d)"
trap 'rm -rf "$root"' EXIT
mkdir -p "$root"/{bin,proc,sys,dev,run,tmp,root,etc,modules,usr/lib/udev,usr/share}
# As on the host, where these are one directory.
for d in lib lib64; do ln -s "usr/$d" "$root/$d"; done
mkdir -p "$root/usr/lib64"

add() { # a file and, if it is a program or library, what it links to
    mkdir -p "$root$(dirname "$1")"
    cp -L "$1" "$root$1"
    ldd "$1" 2>/dev/null | grep -o '/[^ ]*' | while read -r lib; do
        [ -e "$root$lib" ] || { mkdir -p "$root$(dirname "$lib")"; cp -L "$lib" "$root$lib"; }
    done
}

cp -L "$(command -v busybox)" "$root/bin/busybox"
for tool in sh mount insmod setsid sleep cat poweroff mkdir; do ln -s busybox "$root/bin/$tool"; done

mkdir -p "$root/opt"
cp "$compositor" "$(dirname "$compositor")/libSkiaSharp.so" "$root/opt/"
add "$compositor"; add "$(dirname "$compositor")/libSkiaSharp.so"
rm -rf "${root:?}$(dirname "$compositor")"
lib=/usr/lib/x86_64-linux-gnu
# Loaded by name while running, so ldd does not show them.
for name in libwayland-server.so.0 libwayland-client.so.0 libxkbcommon.so.0 libinput.so.10 libudev.so.1; do add "$lib/$name"; done
add "$(command -v foot)"
add "$(command -v kbd_mode)"
add /usr/bin/udevadm
cp -r /usr/lib/udev/rules.d "$root/usr/lib/udev/"
mkdir -p "$root/usr/share/X11"
# Followed, being a link on some systems.
cp -rL /usr/share/X11/xkb "$root/usr/share/X11/"
cp -r /usr/share/X11/locale "$root/usr/share/X11/"
cp -r /usr/share/libinput "$root/usr/share/"
[ -d /usr/share/terminfo ] && cp -r /usr/share/terminfo "$root/usr/share/"
cp -r /etc/fonts "$root/etc/"
mkdir -p "$root/usr/share/fonts"
cp "$(fc-match -f '%{file}' monospace)" "$root/usr/share/fonts/"
add "$lib/gconv/gconv-modules.cache" 2>/dev/null || true
[ -d /usr/lib/locale/C.utf8 ] && { mkdir -p "$root/usr/lib/locale"; cp -r /usr/lib/locale/C.utf8 "$root/usr/lib/locale/"; }
echo 'root:x:0:0:root:/root:/bin/sh' > "$root/etc/passwd"

modules=/lib/modules/$release
order=""
for name in virtio_dma_buf virtio-gpu virtio_input; do
    # modules.dep lists what each needs, nearest first.
    line="$(grep "/$name\.ko[^:]*:" "$modules/modules.dep")"
    for file in $(echo "${line#*:}" | tr ' ' '\n' | tac) ${line%%:*}; do
        base="$(basename "${file%.zst}")"
        case " $order " in *" $base "*) continue ;; esac
        zstd -qdf "$modules/$file" -o "$root/modules/$base" 2>/dev/null || cp "$modules/$file" "$root/modules/$base"
        order="$order $base"
    done
done

cat > "$root/init" <<INIT
#!/bin/sh
export PATH=/bin:/usr/bin HOME=/root XDG_RUNTIME_DIR=/run/user LC_ALL=C.UTF-8
mount -t proc proc /proc
mount -t sysfs sysfs /sys
mount -t devtmpfs devtmpfs /dev
mkdir -p /dev/pts /dev/shm /run/user
mount -t devpts devpts /dev/pts
mount -t tmpfs tmpfs /dev/shm
for module in $order; do insmod /modules/\$module; done
udevadm --version >/dev/null
/usr/bin/udevadm control --version 2>/dev/null
SYSTEMD_LOG_TARGET=null /usr/lib/systemd/systemd-udevd --daemon
udevadm trigger --action=add
udevadm settle
exec > /dev/ttyS0 2>&1
setsid -c sh -c '/opt/$(basename "$compositor") --direct --socket test --run "foot -f monospace:size=12" < /dev/tty1; echo "compositor exit \$?"; echo "keyboard mode: \$(kbd_mode -C /dev/tty1)"' < /dev/tty1
echo vm-done
poweroff -f
INIT
chmod +x "$root/init"
mkdir -p "$root/usr/lib/systemd"
ln -s /usr/bin/udevadm "$root/usr/lib/systemd/systemd-udevd"

(cd "$root" && find . | cpio -o -H newc --quiet | zstd -q -3) > "$out/initramfs"

rm -f "$out/qmp" "$out/serial.log"
qemu-system-x86_64 -enable-kvm -cpu host -m 1024 -nodefaults -display none -no-reboot \
    -kernel "$kernel" -initrd "$out/initramfs" -append "console=ttyS0 quiet rdinit=/init" \
    -device virtio-gpu-pci,xres=1024,yres=768 \
    -device virtio-keyboard-pci -device virtio-tablet-pci -device virtio-mouse-pci \
    -serial "file:$out/serial.log" -qmp "unix:$out/qmp,server=on,wait=off" &
qemu=$!
status=0
timeout 90 python3 -I "$here/drive.py" "$out" || status=$?
kill "$qemu" 2>/dev/null || true
wait "$qemu" 2>/dev/null || true
exit $status
