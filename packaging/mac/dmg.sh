#!/bin/bash
# Hace el .dmg que se reparte, en un Mac y con la app ya hecha: packaging/mac/dmg.sh <versión> [arm64|x64]    Deja dist/mac/<Id>-<versión>-mac-<chip>.dmg
set -euo pipefail
cd "$(dirname "$0")/../.."; . packaging/marca.sh
V=${1:?falta la versión}; A=${2:-arm64}; APP="dist/mac/$APPNAME.app"; O="dist/mac/$APPID-$V-mac-$A.dmg"
[ -d "$APP" ] || { echo "FALLO: falta $APP"; exit 1; }
T=$(mktemp -d); mkdir "$T/caja"
ditto "$APP" "$T/caja/$APPNAME.app"; ln -s /Applications "$T/caja/Aplicaciones"
sed "s/@@NOMBRE@@/$APPNAME/g" packaging/mac/primera-vez.txt > "$T/caja/Cómo abrirla la primera vez.txt"
[ ! -f "$O" ] || mv "$O" "$T/anterior.dmg"
hdiutil create -quiet -volname "$APPNAME" -srcfolder "$T/caja" -fs HFS+ -format ULMO "$O"
# Se comprueba lo que se reparte, no lo que había antes de empaquetar.
P="$T/montado"; mkdir "$P"; hdiutil attach -quiet -nobrowse -readonly -mountpoint "$P" "$O"
codesign --verify --deep --strict "$P/$APPNAME.app" && [ -s "$P/Cómo abrirla la primera vez.txt" ] && B=1 || B=0
hdiutil detach -quiet "$P" || true
[ $B = 1 ] || { echo "FALLO: lo que va dentro del .dmg no está bien"; exit 1; }
echo "bien    $O: $(($(stat -f %z "$O") / 1000000)) MB"
