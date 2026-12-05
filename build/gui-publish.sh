#!/usr/bin/env bash
# Publishes the desktop viewer as a self-contained program (.NET is in it, so there is nothing to install) for a runtime identifier, and
# takes out what is not for someone who runs it.
#
#   build/gui-publish.sh <rid> <output folder>        e.g. linux-x64, linux-arm64, osx-arm64, osx-x64, win-x64
set -euo pipefail

rid="${1:?the runtime identifier (linux-x64, osx-arm64, ...)}"
out="${2:?the folder to publish to}"

cd "$(dirname "$0")/.."
dotnet publish src/ParquetNeo.Gui -c Release -f net10.0 -r "$rid" --self-contained true -p:PublishReadyToRun=true -o "$out"

# Debug symbols (the native ones of Skia are over 100 MB), the XML documentation of the libraries and the tool that makes dumps.
rm -f "$out"/*.pdb "$out"/*.xml "$out/createdump" "$out/createdump.exe"
