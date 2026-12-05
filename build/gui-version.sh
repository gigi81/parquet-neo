#!/usr/bin/env bash
# The version of a build from the last tag (git describe), in the forms that packages ask for.
#
#   build/gui-version.sh numeric   0.3.0           (digits and dots: the version of a macOS bundle)
#   build/gui-version.sh deb       0.3.0+2.g784f880 (a build after a tag sorts after it)
#   build/gui-version.sh name      v0.3.0-2-g784f880 (as git describe says it: for file names)
set -euo pipefail

cd "$(dirname "$0")/.."
described="$(git describe --tags --always)"
version="${described#v}"
numeric="$(printf '%s' "$version" | sed -nE 's/^([0-9]+(\.[0-9]+)*).*/\1/p')"
numeric="${numeric:-0.0.0}"

case "${1:-name}" in
  numeric) printf '%s\n' "$numeric" ;;
  deb)
    rest="${version#"$numeric"}"
    [ "$version" = "$rest" ] && rest="+$version" # no tag: only the commit
    rest="$(printf '%s' "$rest" | sed -E 's/^[-+.]+//; s/[^A-Za-z0-9.+~]+/./g')"
    if [ -n "$rest" ]; then printf '%s\n' "$numeric+$rest"; else printf '%s\n' "$numeric"; fi ;;
  *) printf '%s\n' "$described" ;;
esac
