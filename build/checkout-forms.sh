#!/usr/bin/env bash
# Fetches the Majorsilence.Forms commit the backend is built against into the given directory (CI), and
# adds the InternalsVisibleTo entries it needs if that commit does not have them yet.
set -eu
target="$1"
commit="aa2ca376f65d98c5ac061e1fd107064f53389fc9"

git init -q "$target"
git -C "$target" fetch -q --depth 1 https://github.com/majorsilence/Majorsilence.Forms.git "$commit"
git -C "$target" checkout -q FETCH_HEAD

project="$target/src/Majorsilence.Forms/Majorsilence.Forms.csproj"
if ! grep -q 'InternalsVisibleTo Include="Majorsilence.Forms.Wayland"' "$project"; then
    sed -i 's|^</Project>|  <ItemGroup>\n    <InternalsVisibleTo Include="Majorsilence.Forms.Wayland" />\n    <InternalsVisibleTo Include="Majorsilence.Forms.Wayland.Tests" />\n  </ItemGroup>\n\n</Project>|' "$project"
    grep -q 'InternalsVisibleTo Include="Majorsilence.Forms.Wayland"' "$project"
fi
