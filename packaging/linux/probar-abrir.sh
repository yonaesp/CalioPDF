#!/bin/bash
# La app como la abre una persona: el idioma del equipo, un PDF y después otro, que va a la misma ventana. packaging/linux/probar-abrir.sh <carpeta de salida> <programa>    Dentro de xvfb-run.
set -uo pipefail
S=${1:?falta la carpeta de salida}; EXE=${2:?falta el programa}; mkdir -p "$S"; S=$(cd "$S" && pwd); P=$(cd "$(dirname "$0")/../mac/pruebas" && pwd); F=0; unset CALIOPDF_IDIOMA CALIOPDF_PRUEBA LC_ALL
printf 'quit\n' > "$S/idioma.txt"
for L in es_ES:es en_US:en fr_CA:fr de_AT:de it_IT:it pt_BR:pt ca_ES:es ja_JP:en; do
  rm -f "$S/idioma.log"; XDG_DATA_HOME=$(mktemp -d) LANG=${L%:*}.UTF-8 CALIOPDF_PRUEBA="$S/idioma.txt" timeout 60 "$EXE" > "$S/idioma.out" 2>&1
  grep -q "idioma ${L#*:}\$" "$S/idioma.log" 2> /dev/null && echo "bien    con el equipo en ${L%:*}, la app en ${L#*:}" || { echo "FALLO en ${L%:*}: $(head -1 "$S/idioma.log" 2> /dev/null) $(head -3 "$S/idioma.out")"; F=1; }; done
[ "${SOLO_IDIOMA:-}" != 1 ] || exit $F
XDG_DATA_HOME=$(mktemp -d); export XDG_DATA_HOME LANG=es_ES.UTF-8; D=$XDG_DATA_HOME/CalioPDF
cp "$P/programa-otono.pdf" "$S/uno.pdf"; cp "$P/cuadrantes.pdf" "$S/con acentós y espacios.pdf"
foto() { import -window root "$S/$1.png" 2> /dev/null; }
mira() { for i in $(seq 30); do grep -rqsF -- "$1" "$D"/*.json && break; sleep 1; done; sleep 2; foto "$2"; grep -rqsF -- "$1" "$D"/*.json && echo "bien    abierto: $1" || { echo "FALLO no se ha abierto: $1"; F=1; }; }
T=$(date +%s%N); "$EXE" "$S/uno.pdf" > "$S/uno.out" 2>&1 & A=$!
timeout 30 xdotool search --sync --onlyvisible --name 'Calio PDF' > /dev/null 2>&1 && echo "RESULTADO la ventana tarda $(( ($(date +%s%N) - T) / 1000000 )) ms"
xdotool search --onlyvisible --class CalioPDF > /dev/null 2>&1 && echo "bien    la ventana lleva el nombre que espera el menú (StartupWMClass)" || { echo "FALLO la ventana se llama de otra manera, y el panel no la junta con su icono"; F=1; }
mira uno.pdf abrir-1
timeout 20 "$EXE" "$S/con acentós y espacios.pdf" > "$S/dos.out" 2>&1 && echo "bien    el segundo se lo pasa a la ventana abierta y acaba" || { echo "FALLO el segundo no se cierra solo"; F=1; }
mira 'y espacios.pdf' abrir-2
kill -0 $A 2> /dev/null && echo "bien    la primera ventana sigue" || { echo "FALLO la primera ventana se ha cerrado"; F=1; }
kill $A; sleep 1; [ ! -f "$D/errores.log" ] || { echo "FALLO hay errores apuntados"; head -5 "$D/errores.log"; F=1; }
exit $F
