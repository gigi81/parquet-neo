#!/usr/bin/env bash
# Installs the viewer for the person who runs this, with no administrator rights: the program in ~/.local/opt/parquetneo, the command
# `parquetneo` in ~/.local/bin, and the entry of the menu, the icon and the Parquet file type that make it show in the launcher and in the
# task bar (the desktops of Linux find the icon of a window in the launcher entry).
#
#   ./install.sh            install (or update)
#   ./install.sh --remove   remove
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
data="${XDG_DATA_HOME:-$HOME/.local/share}"
app="$HOME/.local/opt/parquetneo"
bin="$HOME/.local/bin"

refresh() {
  if command -v update-desktop-database >/dev/null; then update-desktop-database "$data/applications" || true; fi
  if command -v update-mime-database >/dev/null; then update-mime-database "$data/mime" || true; fi
  if command -v gtk-update-icon-cache >/dev/null; then gtk-update-icon-cache -q -t "$data/icons/hicolor" || true; fi
}

if [ "${1:-}" = "--remove" ]; then
  rm -rf "$app" "$bin/parquetneo" "$data/applications/parquetneo.desktop" "$data/mime/packages/parquetneo.xml" \
    "$data/icons/hicolor/scalable/apps/parquetneo.svg" "$data/icons/hicolor/256x256/apps/parquetneo.png"
  refresh
  echo "ParquetNeo is removed."
  exit 0
fi

rm -rf "$app"
mkdir -p "$app" "$bin" "$data/applications" "$data/mime/packages" "$data/icons/hicolor/scalable/apps" "$data/icons/hicolor/256x256/apps"
cp -a "$here/app/." "$app/"
ln -sf "$app/ParquetNeo.Gui" "$bin/parquetneo"
sed "s|@EXEC@|\"$app/ParquetNeo.Gui\"|" "$here/share/parquetneo.desktop" > "$data/applications/parquetneo.desktop"
cp "$here/share/parquetneo-mime.xml" "$data/mime/packages/parquetneo.xml"
cp "$here/share/parquetneo.svg" "$data/icons/hicolor/scalable/apps/parquetneo.svg"
cp "$here/share/parquetneo.png" "$data/icons/hicolor/256x256/apps/parquetneo.png"
refresh

echo "ParquetNeo is installed: find it in the menu of applications, or run parquetneo."
case ":$PATH:" in *":$bin:"*) ;; *) echo "(add $bin to PATH to run it by name from a terminal)" ;; esac
