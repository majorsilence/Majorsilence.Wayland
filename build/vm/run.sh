#!/usr/bin/env bash
# Boots a virtual machine made of the host's kernel and programs, runs our compositor and foot in it, and
# drives them from outside with drive.py. The host's screen and input devices are not touched.
#
#   build/vm/run.sh [--logind] [--gpu] COMPOSITOR OUTPUT_DIRECTORY
#
# Without --logind the machine has little more than udev, and the compositor runs as root with --direct. With
# it, systemd, logind and D-Bus run too, and the compositor runs with --hardware as an ordinary user.
#
# With --gpu the virtual machine's card can draw (virgl, on the host's card) and the machine has Mesa, so the
# compositor draws on it. That also needs weston-simple-egl, and a QEMU with virtio-gpu-gl and egl-headless.
#
# COMPOSITOR is the published binary. KERNEL names the kernel to boot, if /boot/vmlinuz-$(uname -r) cannot
# be read; its modules are taken from /lib/modules. Needs qemu-system-x86_64, busybox (static), cpio, zstd,
# foot and a font.
set -eu
mode=direct
gpu=""
while :; do
    case "$1" in
    --logind) mode=logind ;;
    --gpu) gpu=gpu ;;
    *) break ;;
    esac
    shift
done
here="$(cd "$(dirname "$0")" && pwd)"
compositor="$(realpath "$1")"
out="$(mkdir -p "$2" && realpath "$2")"
kernel="${KERNEL:-/boot/vmlinuz-$(uname -r)}"
release="${KERNEL_RELEASE:-$(uname -r)}"
[ -r "$kernel" ] || { echo "Cannot read $kernel; set KERNEL." >&2; exit 1; }

root="$(mktemp -d)"
# It becomes the root directory, which every user must get into.
chmod 755 "$root"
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
cp "$compositor" "$root/opt/"
add "$compositor"
rm -rf "${root:?}$(dirname "$compositor")"
lib=/usr/lib/x86_64-linux-gnu
# Loaded by name while running, so ldd does not show them.
for name in libwayland-server.so.0 libwayland-client.so.0 libxkbcommon.so.0 libinput.so.10 libudev.so.1 libssl.so.3 libcrypto.so.3; do add "$lib/$name"; done
# For the panel's clock and names, in the person's language.
for name in "$lib"/libicu{uc,i18n,data}.so.??; do add "$name"; done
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
# Much of the configuration is links into here.
[ ! -d /usr/share/fontconfig ] || cp -r /usr/share/fontconfig "$root/usr/share/"
mkdir -p "$root/usr/share/fonts"
cp "$(fc-match -f '%{file}' monospace)" "$root/usr/share/fonts/"
add "$lib/gconv/gconv-modules.cache" 2>/dev/null || true
[ -d /usr/lib/locale/C.utf8 ] && { mkdir -p "$root/usr/lib/locale"; cp -r /usr/lib/locale/C.utf8 "$root/usr/lib/locale/"; }
echo 'root:x:0:0:root:/root:/bin/sh' > "$root/etc/passwd"

if [ -n "$gpu" ]; then
    for name in libEGL.so.1 libEGL_mesa.so.0 libGLESv2.so.2 libgbm.so.1 gbm/dri_gbm.so dri/virtio_gpu_dri.so; do
        add "$lib/$name"
    done
    add "$(command -v weston-simple-egl)"
    mkdir -p "$root/usr/share/glvnd"
    cp -r /usr/share/glvnd/egl_vendor.d "$root/usr/share/glvnd/"
    cp -r /usr/share/drirc.d "$root/usr/share/"
    # Short enough to type.
    printf '#!/bin/sh\nweston-simple-egl >/dev/null 2>&1 &\n' > "$root/opt/egl"
    chmod +x "$root/opt/egl"
fi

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

if [ $mode = direct ]; then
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
setsid -c sh -c '/opt/$(basename "$compositor") --direct --no-desktop --socket test --run "foot -f monospace:size=12" < /dev/tty1; echo "compositor exit \$?"; echo "keyboard mode: \$(kbd_mode -C /dev/tty1)"' < /dev/tty1
echo vm-done
poweroff -f
INIT
chmod +x "$root/init"
mkdir -p "$root/usr/lib/systemd"
ln -s /usr/bin/udevadm "$root/usr/lib/systemd/systemd-udevd"

    start=/init
else
    # Where this merges with the host's, /bin is /usr/bin.
    mkdir -p "$root/usr/lib/systemd" "$root/etc/pam.d" "$root/etc/systemd/system" "$root/usr/lib/sysusers.d" "$root/var/lib"
    cp -a /usr/lib/systemd/. "$root/usr/lib/systemd/"
    for program in /usr/lib/systemd/systemd /usr/lib/systemd/systemd-{executor,logind,journald,user-runtime-dir} \
        /usr/lib/systemd/systemd-{shutdown,sleep} /usr/bin/{dbus-daemon,loginctl,systemctl,chmod,udevadm,mount,umount}; do
        add "$program"
    done
    for module in permit systemd; do add "$lib/security/pam_$module.so"; done
    # systemd loads these only when it wants them.
    for name in libmount.so.1 libblkid.so.1 libpam.so.0 libkmod.so.2 libacl.so.1 libcap.so.2; do
        [ ! -e "$lib/$name" ] || add "$lib/$name"
    done
    cp -r /usr/share/dbus-1 "$root/usr/share/"
    # logind asks polkit whether the user may switch consoles, as on any desktop.
    add /usr/lib/polkit-1/polkitd
    mkdir -p "$root/usr/share/polkit-1" "$root/etc/polkit-1/rules.d"
    cp -r /usr/share/polkit-1/. "$root/usr/share/polkit-1/"
    cat > "$root/etc/passwd" <<-'USERS'
	root:x:0:0:root:/root:/bin/sh
	messagebus:x:101:101::/nonexistent:/bin/false
	tester:x:1000:1000::/tmp:/bin/sh
	polkitd:x:979:979::/nonexistent:/bin/false
	USERS
    printf 'root:x:0:\ntty:x:5:\nvideo:x:44:\ninput:x:994:\nmessagebus:x:101:\npolkitd:x:979:\ntester:x:1000:\n' > "$root/etc/group"
    printf 'passwd: files\ngroup: files\n' > "$root/etc/nsswitch.conf"
    echo 'ID=vmtest' > "$root/etc/os-release"
    : > "$root/etc/machine-id"
    printf '%s\n' 'auth required pam_permit.so' 'account required pam_permit.so' \
        'session required pam_systemd.so class=user type=wayland' > "$root/etc/pam.d/vmtest"
    printf '%s\n' 'account required pam_permit.so' 'session required pam_permit.so' > "$root/etc/pam.d/systemd-user"
    # The lock screen asks as logging in does: here any password will do.
    printf '%s\n' 'auth required pam_permit.so' > "$root/etc/pam.d/login"

    name="$(basename "$compositor")"
    cat > "$root/opt/session.sh" <<SESSION
#!/bin/sh
run() { exec /opt/$name --hardware --no-desktop --socket test --run "foot -f monospace:size=12"; }
(run)
echo "compositor exit \$?"
sleep 1
# Again, and this time it is killed where it stands.
run &
sleep 4
kill -9 \$!
sleep 2
# Once more, to sleep and wake; drive.py says when it has finished, and the machine goes off with it running.
run &
until [ -e /tmp/finished ]; do sleep 1; done
echo vm-done
SESSION
    cat > "$root/opt/root.sh" <<ROOT
#!/bin/sh
for module in $order; do insmod /modules/\$module; done
# Two monitors from the start.
echo on > /sys/class/drm/card0-Virtual-2/status
udevadm trigger --action=add
udevadm settle
chmod 666 /dev/ttyS0
# As distributions have it: anyone may draw on the card, whoever has the screen.
for node in /dev/dri/renderD*; do chmod 666 "\$node"; done
ROOT
    cat > "$root/opt/consoles.sh" <<'CONSOLES'
#!/bin/sh
# Tells the driver which console is in front, and whether the first one's keyboard is on. Only root may look
# once logind has given the console back.
last="" mode=""
while :; do
    # Asked for by drive.py: the second monitor goes and comes back, which only root can pretend.
    if [ -e /tmp/replug ]; then
        rm /tmp/replug
        sleep 4
        for state in off on; do
            echo $state > /sys/class/drm/card0-Virtual-2/status
            udevadm trigger /sys/class/drm/card0
            sleep 3
        done
        echo replugged > /dev/ttyS0
    fi
    now="$(cat /sys/class/tty/tty0/active)"
    [ "$now" = "$last" ] || echo "console $now" > /dev/ttyS0
    last="$now"
    case "$(kbd_mode -C /dev/tty1)" in *UTF-8*) keys=on ;; *) keys=off ;; esac
    [ "$keys" = "$mode" ] || echo "keyboard $keys" > /dev/ttyS0
    mode="$keys"
    sleep 0.2
done
CONSOLES
    chmod +x "$root"/opt/*.sh
    units="$root/etc/systemd/system"
    # There is no journal to read afterwards, so what the bus says goes to the serial line.
    mkdir -p "$units/dbus.service.d"
    printf '%s\n' '[Service]' 'StandardOutput=file:/dev/ttyS0' 'StandardError=file:/dev/ttyS0' > "$units/dbus.service.d/serial.conf"
    cat > "$units/vm.target" <<-'UNIT'
	[Unit]
	Requires=basic.target
	Wants=systemd-udevd.service systemd-logind.service dbus.service vm-root.service vm-consoles.service vm-session.service
	UNIT
    cat > "$units/vm-root.service" <<-'UNIT'
	[Unit]
	After=systemd-udevd.service
	[Service]
	Type=oneshot
	RemainAfterExit=yes
	ExecStart=/opt/root.sh
	UNIT
    cat > "$units/vm-consoles.service" <<-'UNIT'
	[Unit]
	After=vm-root.service
	[Service]
	ExecStart=/opt/consoles.sh
	UNIT
    cat > "$units/vm-session.service" <<-'UNIT'
	[Unit]
	After=vm-root.service systemd-logind.service dbus.service systemd-user-sessions.service
	SuccessAction=poweroff-force
	FailureAction=poweroff-force
	[Service]
	User=tester
	PAMName=vmtest
	TTYPath=/dev/tty1
	StandardInput=tty
	StandardOutput=file:/dev/ttyS0
	StandardError=file:/dev/ttyS0
	UtmpIdentifier=tty1
	Environment=XDG_SEAT=seat0 XDG_VTNR=1 LC_ALL=C.UTF-8 SHELL=/bin/sh
	ExecStart=/opt/session.sh
	UNIT
    ln -s /etc/systemd/system/vm.target "$units/default.target"
    ln -s ../run "$root/var/run"
    start=/usr/lib/systemd/systemd
    logging="systemd.log_target=console systemd.log_level=warning systemd.show_status=0"
fi

(cd "$root" && find . | cpio -o -H newc --quiet | zstd -q -3) > "$out/initramfs"

rm -f "$out/qmp" "$out/serial.log"
card=virtio-gpu-pci
display=(-display none)
memory=2048
if [ -n "$gpu" ]; then
    card=virtio-gpu-gl-pci
    # Pictures of a screen drawn by the card need a viewer attached, if only a socket nobody opens.
    display=(-display egl-headless -vnc "unix:$out/vnc0,id=first,display=gpu,head=0"
        -vnc "unix:$out/vnc1,id=second,display=gpu,head=1")
    memory=2048
fi

# The second monitor comes up at 1024x768, so moving between the two changes the size of everything.
qemu-system-x86_64 -enable-kvm -cpu host -m "$memory" -nodefaults "${display[@]}" -no-reboot \
    -kernel "$kernel" -initrd "$out/initramfs" -append "console=ttyS0 quiet rdinit=$start ${logging:-}" \
    -device "$card",id=gpu,max_outputs=2,xres=1280,yres=800 \
    -device virtio-keyboard-pci -device virtio-tablet-pci -device virtio-mouse-pci \
    -serial "file:$out/serial.log" -qmp "unix:$out/qmp,server=on,wait=off" &
qemu=$!
status=0
timeout 180 python3 -I "$here/drive.py" "$out" $mode $gpu || status=$?
kill "$qemu" 2>/dev/null || true
wait "$qemu" 2>/dev/null || true
exit $status
