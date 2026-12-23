#!/usr/bin/env bash
# Builds release zips from a compiled Crew.dll.
# Usage: installer/make-package.sh <version> <path/to/Crew.dll> <out-dir>
set -euo pipefail
VER="$1"
DLL="$(cd "$(dirname "$2")" && pwd)/$(basename "$2")"
mkdir -p "$3"
OUT="$(cd "$3" && pwd)"
BEPINEX_VER="5.4.23.6"
HERE="$(cd "$(dirname "$0")" && pwd)"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

curl -sSLf -o "$WORK/bep.zip" "https://github.com/BepInEx/BepInEx/releases/download/v$BEPINEX_VER/BepInEx_win_x64_$BEPINEX_VER.zip"

# Installer zip: double-click "Install Crew.bat".
PKG="$WORK/Crew-$VER"
mkdir -p "$PKG/installer/payload/BepInEx/plugins/Crew"
unzip -q "$WORK/bep.zip" -d "$PKG/installer/payload"
cp "$DLL" "$PKG/installer/payload/BepInEx/plugins/Crew/Crew.dll"
cp "$HERE/install.ps1" "$PKG/installer/"
cp "$HERE/Install Crew.bat" "$HERE/Uninstall Crew.bat" "$HERE/README.txt" "$PKG/"
cp "$HERE/../LICENSE.txt" "$HERE/../THIRD-PARTY-NOTICES.txt" "$PKG/"
sed -i "s/{VERSION}/$VER/g" "$PKG/README.txt"
(cd "$WORK" && zip -qr "$OUT/Crew-$VER-installer.zip" "Crew-$VER")

# Mod-only zip for people who manage BepInEx themselves.
mkdir -p "$WORK/modonly/BepInEx/plugins/Crew"
cp "$DLL" "$WORK/modonly/BepInEx/plugins/Crew/Crew.dll"
cp "$HERE/../LICENSE.txt" "$WORK/modonly/BepInEx/plugins/Crew/"
(cd "$WORK/modonly" && zip -qr "$OUT/Crew-$VER-mod-only.zip" BepInEx)
ls -la "$OUT"
