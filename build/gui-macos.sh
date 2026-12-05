#!/usr/bin/env bash
# Packages the desktop viewer for macOS, for osx-arm64 or osx-x64: ParquetNeo.app (an application bundle, with its icon) in a zip, with a README.
# It can be run on macOS or on Linux; on macOS the bundle is also signed ad hoc (without a certificate) and the zip is made with ditto, which
# keeps what macOS wants kept; elsewhere the signature is not made and the zip is made with zip.
#
#   build/gui-macos.sh <rid> <output folder>
set -euo pipefail

rid="${1:?osx-arm64 or osx-x64}"
out="$(mkdir -p "${2:?the folder for the package}" && cd "$2" && pwd)"
here="$(cd "$(dirname "$0")" && pwd)"
root="$(dirname "$here")"

case "$rid" in
  osx-arm64 | osx-x64) ;;
  *) echo "Not a macOS runtime identifier: $rid" >&2; exit 1 ;;
esac

name="ParquetNeo.Gui-$("$here/gui-version.sh" name)-$rid"
version="$("$here/gui-version.sh" numeric)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

stage="$work/$name"
app="$stage/ParquetNeo.app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"

"$here/gui-publish.sh" "$rid" "$app/Contents/MacOS"
sed "s|@VERSION@|$version|g" "$here/macos/Info.plist" > "$app/Contents/Info.plist"
cp "$root/src/ParquetNeo.Gui/Assets/app.icns" "$app/Contents/Resources/app.icns"
chmod -R u+rwX,go+rX,go-w "$app"
chmod 755 "$app/Contents/MacOS/ParquetNeo.Gui"
cp "$here/gui-macos-readme.txt" "$stage/README.txt"

if command -v codesign >/dev/null 2>&1; then
  # Without a certificate, an ad hoc signature: the Macs with Apple silicon do not run code that has none.
  find "$app/Contents/MacOS" -type f \( -name '*.dylib' -o -perm -u+x \) -exec codesign --force --sign - {} \;
  codesign --force --deep --sign - "$app"
  codesign --verify --deep "$app"
fi

rm -f "$out/$name.zip"
if command -v ditto >/dev/null 2>&1; then
  (cd "$work" && ditto -c -k --keepParent "$name" "$out/$name.zip")
else
  (cd "$work" && zip -qry -9 "$out/$name.zip" "$name")
fi
ls -la "$out/$name.zip"
