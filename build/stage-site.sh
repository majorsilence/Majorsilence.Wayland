#!/usr/bin/env bash
# Puts the project's site together for Jekyll: site/, with README.md as its guide and pages from docs/.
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
# A page of the site from one of the repository's, with a list of what is in it under its title. They link to one
# another as files there and as pages here; what else they link to in the repository is not on the site.
page() { # TITLE FILE
    printf -- '---\ntitle: %s\n---\n' "$1"
    sed -E -e '1a\\n* TOC\n{:toc}' \
        -e 's#\]\((docs/)?(desktop|benchmarks)\.md#](\2.html#g' \
        -e 's#\]\(\.\./README\.md#](guide.html#g' \
        -e 's#\]\(backlog\.md#](https://github.com/majorsilence/Majorsilence.Wayland/blob/main/docs/backlog.md#g' \
        -e 's#\]\((src|build|samples|tests|protocols)/#](https://github.com/majorsilence/Majorsilence.Wayland/blob/main/\1/#g' "$2"
}
page Guide "$here/README.md" > "$out/guide.md"
page About "$here/docs/desktop.md" > "$out/desktop.md"
page Benchmarks "$here/docs/benchmarks.md" > "$out/benchmarks.md"
[ -z "${2:-}" ] || printf '\nbaseurl: "%s"\n' "$2" >> "$out/_config.yml"
