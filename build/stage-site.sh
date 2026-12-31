#!/usr/bin/env bash
# Puts the project's site together for Jekyll: site/, with README.md as its guide.
#
#   build/stage-site.sh OUTPUT_DIRECTORY [BASE_PATH]
#
# OUTPUT_DIRECTORY must not exist yet. BASE_PATH is where the site will be served, such as /Majorsilence.Wayland.
set -euo pipefail
here="$(cd "$(dirname "$0")/.." && pwd)"
out="${1:?Say where to put it.}"
[ ! -e "$out" ] || { echo "$out is there already." >&2; exit 1; }

mkdir -p "$out/docs"
cp -R "$here/site/." "$out/"
cp "$here/docs/desktop.png" "$out/docs/"
{
    printf -- '---\ntitle: Guide\n---\n'
    # A list of what is in it, under the title. What it links to in the repository is not on the site.
    sed -E -e '1a\\n* TOC\n{:toc}' \
        -e 's#\]\((src|build|samples|tests|protocols)/#](https://github.com/majorsilence/Majorsilence.Wayland/blob/main/\1/#g' "$here/README.md"
} > "$out/guide.md"
[ -z "${2:-}" ] || printf '\nbaseurl: "%s"\n' "$2" >> "$out/_config.yml"
