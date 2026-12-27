#!/usr/bin/env bash
# Fetches the Majorsilence.Forms commit the backend is built against into the given directory (CI).
set -eu
target="$1"
commit="c05ae09b7a15e2b6585314b491f697f60d07a9bf"

git init -q "$target"
git -C "$target" fetch -q --depth 1 https://github.com/majorsilence/Majorsilence.Forms.git "$commit"
git -C "$target" checkout -q FETCH_HEAD
