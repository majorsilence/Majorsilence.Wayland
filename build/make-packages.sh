#!/usr/bin/env bash
# Makes the .deb and the .rpm of an unpacked release download: build/make-packages.sh FOLDER VERSION OUTPUT
# Both hold what install-session.sh puts in place, under /usr. The .deb is made with dpkg-deb; the .rpm with
# rpmbuild in a Fedora container, which needs docker. They are for the kind of processor this runs on.
set -euo pipefail
download="$(realpath "${1:?the unpacked download}")"
# Neither format takes a hyphen here, and "~" sorts a trial version before the real one.
version="${2:?the version}"
version="${version//-/\~}"
output="$(realpath "${3:?where to put them}")"
machine="$(uname -m)"
case "$machine" in aarch64) debian=arm64 ;; *) debian=amd64 ;; esac
work="$(mktemp -d "$output/packaging.XXXXXX")"
trap 'rm -rf "${work:?}"' EXIT

root="$work/root"
DESTDIR="$root" PREFIX=/usr "$download/install-session.sh" >/dev/null
install -D -m 644 -t "$root/usr/share/doc/majorsilence-desktop" "$download/README.md" "$download/LICENSE"
# Whatever the umask of whoever builds it.
chmod -R u=rwX,go=rX "$root"

summary="The Majorsilence Wayland desktop"
description="A compositor, panel, launcher and lock screen in one program. Choose Majorsilence at the login screen."

cp -a "$root" "$work/deb"
mkdir "$work/deb/DEBIAN"
# The libraries the program is linked to or loads, and the programs it runs. OpenSSL is for SkiaSharp, which stops
# the program without it.
cat > "$work/deb/DEBIAN/control" <<CONTROL
Package: majorsilence-desktop
Version: $version
Architecture: $debian
Maintainer: Majorsilence <https://github.com/majorsilence/Majorsilence.Wayland>
Installed-Size: $(du -sk "$root" | cut -f1)
Section: x11
Priority: optional
Depends: libc6 (>= 2.43), libstdc++6, libwayland-server0, libwayland-client0, libxkbcommon0, xkb-data, libinput10,
 libgbm1, libegl1, libgles2, libpam0g, libfontconfig1, libfreetype6, libcairo2, librsvg2-2, libxcb1,
 libxcb-composite0, libxcb-xfixes0, libicu78, libssl3t64, xwayland, xdg-utils, dbus, dbus-user-session
Recommends: foot, xdg-desktop-portal-gtk, xdg-desktop-portal-wlr, pipewire, wireplumber, network-manager, bluez,
 libnotify-bin, libgl1-mesa-dri
Description: $summary
 $description
CONTROL
dpkg-deb --root-owner-group --build "$work/deb" "$output/majorsilence-desktop_${version}_$debian.deb" >/dev/null

cat > "$work/majorsilence-desktop.spec" <<SPEC
# The program is built already: nothing is to be stripped, split out or rewritten.
%global debug_package %{nil}
%global __os_install_post %{nil}
AutoProv: no
Name: majorsilence-desktop
Version: $version
Release: 1
Summary: $summary
License: MIT
URL: https://github.com/majorsilence/Majorsilence.Wayland
ExclusiveArch: $machine
Requires: libwayland-server, libwayland-client, libxkbcommon, xkeyboard-config, libinput, mesa-libgbm,
Requires: libglvnd-egl, libglvnd-gles, mesa-libEGL, pam, systemd-libs, fontconfig, freetype, cairo, librsvg2, glib2,
Requires: libxcb, libicu, openssl-libs, xorg-x11-server-Xwayland, xkbcomp, xdg-utils, dbus-daemon, dbus-tools, systemd, default-fonts-core-sans
Recommends: foot, xdg-desktop-portal-gtk, xdg-desktop-portal-wlr, pipewire, wireplumber, NetworkManager, bluez,
Recommends: libnotify, mesa-dri-drivers

%description
$description

%install
cp -a /work/root/. %{buildroot}/

%files
/usr/lib/majorsilence
/usr/lib/systemd/user/majorsilence-session.target
/usr/share/wayland-sessions/majorsilence.desktop
/usr/share/xdg-desktop-portal/majorsilence-portals.conf
/usr/share/applications/majorsilence-files.desktop
/usr/share/applications/majorsilence-mimeapps.list
/etc/xdg/xdg-desktop-portal-wlr/Majorsilence
/usr/share/doc/majorsilence-desktop
SPEC

# Left owned by whoever runs this, not by the container's root.
docker run --rm -v "$work:/work" -e OWNER="$(id -u):$(id -g)" fedora:44 bash -euc '
    dnf -q -y install rpm-build >/dev/null
    rpmbuild -bb --define "_topdir /tmp/rpm" /work/majorsilence-desktop.spec >/dev/null
    cp /tmp/rpm/RPMS/*/*.rpm /work/
    chown "$OWNER" /work/*.rpm
'
cp "$work"/*.rpm "$output/"
