#!/bin/bash
# Por qué el navegador del Mac no hace el PDF: lo lanza a mano con unas opciones y con otras, y enseña lo que dice. packaging/mac/probar-navegador.sh <página.html>
set -uo pipefail
C="/Applications/Google Chrome.app/Contents/MacOS/Google Chrome"; U="file://$1"; T=$(mktemp -d)
"$C" --version
prueba() {
  local N=$1 A=$SECONDS; shift; mkdir -p "$T/$N"
  perl -e 'alarm 25; exec @ARGV' "$C" --headless=new --user-data-dir="$T/$N/perfil" --print-to-pdf="$T/$N/p.pdf" "$@" "$U" > "$T/$N/dice.txt" 2>&1; local R=$?
  echo "    $N: rc $R, $((SECONDS - A)) s, PDF de $(stat -f %z "$T/$N/p.pdf" 2> /dev/null || echo 0) bytes"; tail -4 "$T/$N/dice.txt" | cut -c1-240 | sed 's/^/        /'
}
APP=(--disable-gpu --no-first-run --disable-extensions --no-pdf-header-footer --virtual-time-budget=10000)
MAC=(--use-mock-keychain --no-default-browser-check --disable-component-update)
DISCO=("--host-resolver-rules=MAP * ~NOTFOUND" --disable-background-networking)
prueba todo "${APP[@]}" "${DISCO[@]}" --blink-settings=scriptEnabled=false "${MAC[@]}"
prueba sin-guiones-ni-tiempo --disable-gpu --no-first-run --disable-extensions --no-pdf-header-footer "${DISCO[@]}" --blink-settings=scriptEnabled=false "${MAC[@]}"
prueba con-javascript "${APP[@]}" "${DISCO[@]}" "${MAC[@]}"
prueba sin-lo-del-disco "${APP[@]}" "${MAC[@]}"
prueba lo-justo --no-first-run "${MAC[@]}"
