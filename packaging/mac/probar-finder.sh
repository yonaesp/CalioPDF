#!/bin/bash
# La app abierta como la abre una persona, en un Mac: desde el Finder con un PDF, y otro después con ella ya abierta. packaging/mac/probar-finder.sh <carpeta de salida>
set -uo pipefail
cd "$(dirname "$0")/../.."; . packaging/marca.sh
S=${1:?falta la carpeta de salida}; mkdir -p "$S/sueltos"; S=$(cd "$S" && pwd); APP="$PWD/dist/mac/$APPNAME.app"; DATOS="${HOME:?}/Library/Application Support/${APPID:?}"; F=0
[ ! -d "$DATOS" ] || mv "$DATOS" "$(mktemp -d)/"
cp packaging/mac/pruebas/programa-otono.pdf "$S/sueltos/uno.pdf"; cp packaging/mac/pruebas/cuadrantes.pdf "$S/sueltos/con acentós y espacios.pdf"
mira() { # mira <fichero> <captura>: abierto quiere decir que está en los recientes
  for i in $(seq 30); do grep -rqsF -- "$1" "$DATOS"/*.json && break; sleep 1; done; sleep 3; screencapture -x "$S/$2.png"
  if grep -rqsF -- "$1" "$DATOS"/*.json; then echo "bien    abierto desde el Finder: $1"; else echo "FALLO no se ha abierto desde el Finder: $1"; F=1; fi; }
# Desde el Finder no llega el idioma por el entorno, como en un terminal: tiene que salir del propio Mac.
printf 'quit\n' > "$S/idioma.txt"; open -W --env "CALIOPDF_PRUEBA=$S/idioma.txt" "$APP"
L=$(defaults read -g AppleLocale 2>/dev/null | sed 's/@.*//; s/_/-/'); grep -q "cultura $L," "$S/idioma.log" && echo "bien    con el idioma y los números del Mac: $L" || { echo "FALLO el Mac está en $L y la app dice: $(head -1 "$S/idioma.log")"; F=1; }
[ ! -d "$DATOS" ] || mv "$DATOS" "$(mktemp -d)/"
open -a "$APP" "$S/sueltos/uno.pdf"; mira uno.pdf finder-1
open -a "$APP" "$S/sueltos/con acentós y espacios.pdf"; mira "y espacios.pdf" finder-2
N=$(pgrep -x "$APPID" | wc -l | tr -d ' '); [ "$N" = 1 ] && echo "bien    una sola copia abierta" || { echo "FALLO hay $N copias abiertas"; F=1; }
osascript -e "tell application \"$APPNAME\" to quit" 2>/dev/null; sleep 3
if pgrep -x "$APPID" > /dev/null; then echo "FALLO no se cierra con Salir"; screencapture -x "$S/finder-salir.png"; pkill -x "$APPID"; F=1; else echo "bien    se cierra con Salir"; fi
[ ! -f "$DATOS/errores.log" ] || { echo "FALLO hay errores apuntados"; cp "$DATOS/errores.log" "$S/finder-errores.log"; head -5 "$DATOS/errores.log"; F=1; }
cp "$DATOS"/*.json "$S/" 2>/dev/null
exit $F
