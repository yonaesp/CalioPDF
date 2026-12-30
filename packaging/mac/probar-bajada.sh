#!/bin/bash
# Lo que ve quien se baja el .dmg de internet, en un Mac: packaging/mac/probar-bajada.sh <carpeta de salida>
# Sin firma de Apple, el Mac tiene que decir que no ha podido comprobarla, y eso se salta en Ajustes. Si dijera que está dañada, no habría forma de abrirla.
set -uo pipefail
cd "$(dirname "$0")/../.."; . packaging/marca.sh
S=${1:?falta la carpeta de salida}; mkdir -p "$S"; S=$(cd "$S" && pwd); T=$(mktemp -d); F=0
D=$(ls dist/mac/*.dmg | head -1); cp "$D" "$T/bajada.dmg"
M="0081;$(printf %x "$(date +%s)");Safari;"; xattr -w com.apple.quarantine "$M" "$T/bajada.dmg"
mkdir "$T/m"; hdiutil attach -quiet -nobrowse -mountpoint "$T/m" "$T/bajada.dmg" || { echo "FALLO: el .dmg no se abre"; exit 1; }
mkdir -p "$T/Aplicaciones"; ditto "$T/m/$APPNAME.app" "$T/Aplicaciones/$APPNAME.app"; hdiutil detach -quiet "$T/m"
A="$T/Aplicaciones/$APPNAME.app"; xattr -r -w com.apple.quarantine "$M" "$A"
codesign --verify --deep --strict "$A" && echo "bien    la firma local sigue valiendo después de copiarla" || { echo "FALLO: la firma se rompe al copiarla"; F=1; }
spctl --assess --type execute -vv "$A" 2>&1 | sed 's/^/    /' | tee "$S/spctl.txt"
# «open» no vuelve hasta que alguien contesta al aviso: por eso va aparte.
open "$A" > "$S/open.txt" 2>&1 & O=$!; sleep 10; screencapture -x "$S/bajada.png"
# El proceso ya existe mientras el Mac pregunta: lo que dice si se ha abierto es que tenga ventana.
swift packaging/mac/ventanas.swift "$S" | tee "$S/ventanas.txt"
if grep -q "ventana de «${APPNAME}»" "$S/ventanas.txt"; then echo "bien    se abre sin pedir permiso (en esta máquina)"; else echo "bien    el Mac la para y pide permiso: mirar ventana-*.png"; fi
pkill -x "$APPID"
pkill -x CoreServicesUIAgent; kill $O 2> /dev/null; cat "$S/open.txt"; exit $F
