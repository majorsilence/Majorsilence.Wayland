#!/usr/bin/env bash
# Fetches the Majorsilence.Forms commit the backend is built against into the given directory (CI), and
# adds the InternalsVisibleTo entries it needs if that commit does not have them yet.
set -eu
target="$1"
commit="90c05308a8b23c49a51fa5ca7329514f3968df83"

git init -q "$target"
git -C "$target" fetch -q --depth 1 https://github.com/majorsilence/Majorsilence.Forms.git "$commit"
git -C "$target" checkout -q FETCH_HEAD

# add_friends <project> <assembly>...
add_friends () {
    project="$target/src/$1/$1.csproj"
    shift
    for name in "$@"; do
        grep -q "InternalsVisibleTo Include=\"$name\"" "$project" && continue
        sed -i "s|^</Project>|  <ItemGroup>\n    <InternalsVisibleTo Include=\"$name\" />\n  </ItemGroup>\n\n</Project>|" "$project"
        grep -q "InternalsVisibleTo Include=\"$name\"" "$project"
    done
}

add_friends Majorsilence.Forms Majorsilence.Forms.Wayland Majorsilence.Forms.Wayland.Tests
add_friends Majorsilence.Forms.Drawing.Common Majorsilence.Forms.Wayland
