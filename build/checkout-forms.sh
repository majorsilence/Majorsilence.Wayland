#!/usr/bin/env bash
# Fetches the Majorsilence.Forms commit the backend is built against into the given directory (CI).
set -eu
target="$1"
commit="0d172e8462926571b7b1e8eb478cd53d6974122e"

git init -q "$target"
git -C "$target" fetch -q --depth 1 https://github.com/majorsilence/Majorsilence.Forms.git "$commit"
git -C "$target" checkout -q FETCH_HEAD
