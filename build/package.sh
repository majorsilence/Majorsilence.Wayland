#!/usr/bin/env bash
# Builds the release downloads, a .tar.gz, a .deb and an .rpm: build/package.sh 0.2.0 [output directory]
# They are for the kind of processor this runs on, x86-64 or ARM64.
set -euo pipefail
version="${1:?the version, such as 0.1.0}"
output="$(realpath -m "${2:-publish/release}")"
cd "$(dirname "$(readlink -f "$0")")/.."

case "$(uname -m)" in aarch64) arch=arm64 ;; *) arch=x64 ;; esac
name="majorsilence-desktop-$version-linux-$arch"
mkdir -p "$output/$name/session"
dotnet publish src/Majorsilence.Compositor -c Release -r "linux-$arch" -p:Version="$version" -o "$output/build"
install -m 755 "$output/build/Majorsilence.Compositor" build/install-session.sh "$output/$name/"
cp build/session/* "$output/$name/session/"
cp LICENSE README.md "$output/$name/"
tar -C "$output" -czf "$output/$name.tar.gz" "$name"
build/make-packages.sh "$output/$name" "$version" "$output"
(cd "$output" && for file in "$name.tar.gz" *.deb *.rpm; do sha256sum "$file" > "$file.sha256"; done)
rm -rf "${output:?}/$name" "${output:?}/build"
ls "$output"
