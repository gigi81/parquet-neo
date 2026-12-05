#!/usr/bin/env bash
# Packages the desktop viewer for Linux, for linux-x64 or linux-arm64 (it can be run on any system that has the .NET SDK and dpkg-deb):
#
#   * <name>.tar.gz   the program, ./install.sh (installs for one person, in ~/.local), the entry of the menu, the icon and the file type;
#   * <name>.deb      the same, as a package for Debian, Ubuntu and what comes from them (installs in /opt/parquetneo).
#
#   build/gui-linux.sh <rid> <output folder>
set -euo pipefail

rid="${1:?linux-x64 or linux-arm64}"
out="$(mkdir -p "${2:?the folder for the packages}" && cd "$2" && pwd)"
here="$(cd "$(dirname "$0")" && pwd)"
root="$(dirname "$here")"

case "$rid" in
  linux-x64) arch=amd64 ;;
  linux-arm64) arch=arm64 ;;
  *) echo "Not a Linux runtime identifier: $rid" >&2; exit 1 ;;
esac

name="ParquetNeo.Gui-$("$here/gui-version.sh" name)-$rid"
debversion="$("$here/gui-version.sh" deb)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

"$here/gui-publish.sh" "$rid" "$work/app"
chmod -R u+rwX,go+rX,go-w "$work/app"

# --- the .tar.gz ---
tarroot="$work/$name"
mkdir -p "$tarroot/share"
cp -a "$work/app" "$tarroot/app"
cp "$here/linux/install.sh" "$tarroot/install.sh"
cp "$here/linux/parquetneo.desktop" "$here/linux/parquetneo-mime.xml" "$tarroot/share/"
cp "$root/src/ParquetNeo.Gui/Assets/app.svg" "$tarroot/share/parquetneo.svg"
cp "$root/src/ParquetNeo.Gui/Assets/app.png" "$tarroot/share/parquetneo.png"
cp "$here/gui-linux-readme.txt" "$tarroot/README.txt"
chmod 755 "$tarroot/install.sh" "$tarroot/app/ParquetNeo.Gui"
(cd "$work" && tar --owner=0 --group=0 --numeric-owner -czf "$out/$name.tar.gz" "$name")

# --- the .deb ---
pkg="$work/deb"
mkdir -p "$pkg/DEBIAN" "$pkg/opt" "$pkg/usr/bin" "$pkg/usr/share/applications" "$pkg/usr/share/mime/packages" \
  "$pkg/usr/share/icons/hicolor/scalable/apps" "$pkg/usr/share/icons/hicolor/256x256/apps"
cp -a "$work/app" "$pkg/opt/parquetneo"
chmod 755 "$pkg/opt/parquetneo/ParquetNeo.Gui"
ln -s /opt/parquetneo/ParquetNeo.Gui "$pkg/usr/bin/parquetneo"
sed 's|@EXEC@|parquetneo|' "$here/linux/parquetneo.desktop" > "$pkg/usr/share/applications/parquetneo.desktop"
cp "$here/linux/parquetneo-mime.xml" "$pkg/usr/share/mime/packages/parquetneo.xml"
cp "$root/src/ParquetNeo.Gui/Assets/app.svg" "$pkg/usr/share/icons/hicolor/scalable/apps/parquetneo.svg"
cp "$root/src/ParquetNeo.Gui/Assets/app.png" "$pkg/usr/share/icons/hicolor/256x256/apps/parquetneo.png"
chmod 644 "$pkg/usr/share/applications/parquetneo.desktop" "$pkg/usr/share/mime/packages/parquetneo.xml" "$pkg"/usr/share/icons/hicolor/*/apps/*
size="$(du -sk "$pkg/opt" "$pkg/usr" | awk '{ total += $1 } END { print total }')"

cat > "$pkg/DEBIAN/control" <<CONTROL
Package: parquetneo
Version: $debversion
Section: utils
Priority: optional
Architecture: $arch
Installed-Size: $size
Depends: libc6, libgcc-s1, libstdc++6, zlib1g, libfontconfig1, libx11-6, libice6, libsm6
Recommends: shared-mime-info, desktop-file-utils
Maintainer: ParquetNeo <https://github.com/gigi81/parquet-neo>
Homepage: https://github.com/gigi81/parquet-neo
Description: Viewer for Apache Parquet files
 Opens a Parquet file at once, shows what the file says about each column
 (nulls, smallest and largest value, size), reads the rows as they are
 scrolled to, filters them by conditions on any column and sorts them.
 .NET is included in the package.
CONTROL

for script in postinst postrm; do
  cat > "$pkg/DEBIAN/$script" <<'SCRIPT'
#!/bin/sh
set -e
if command -v update-desktop-database >/dev/null 2>&1; then update-desktop-database -q /usr/share/applications || true; fi
if command -v update-mime-database >/dev/null 2>&1; then update-mime-database /usr/share/mime >/dev/null 2>&1 || true; fi
if command -v gtk-update-icon-cache >/dev/null 2>&1; then gtk-update-icon-cache -q -t /usr/share/icons/hicolor >/dev/null 2>&1 || true; fi
exit 0
SCRIPT
  chmod 755 "$pkg/DEBIAN/$script"
done

dpkg-deb --root-owner-group -Zxz --build "$pkg" "$out/parquetneo_${debversion}_${arch}.deb" >/dev/null
ls -la "$out/$name.tar.gz" "$out/parquetneo_${debversion}_${arch}.deb"
