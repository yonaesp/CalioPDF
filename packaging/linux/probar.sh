#!/bin/bash
# Pasa guiones de prueba a la app ya hecha, en un Linux de verdad: packaging/linux/probar.sh <carpeta de salida> <programa> [guion…]    Sin guiones, todos.
# Los comunes son los de packaging/mac/pruebas; los propios, los de packaging/linux/pruebas. «/workspace/bench-out/» es la carpeta de salida.
set -uo pipefail
cd "$(dirname "$0")/../.."
S=${1:?falta la carpeta de salida}; EXE=${2:?falta el programa}; shift 2; mkdir -p "$S/app" "$S/varios" "$S/guia" "$S/firma/pki"; S=$(cd "$S" && pwd); F=0
C=packaging/mac/pruebas; X=packaging/linux/pruebas
for f in "$C"/*; do case $f in *.txt) ;; *) cp "$f" "$S/"; cp "$f" "$S/varios/" ;; esac; done
[ ! -s "$S/foto.heic" ] && command -v heif-enc > /dev/null && heif-enc -q 80 "$C/cuadrantes.png" -o "$S/foto.heic" > "$S/foto.txt" 2>&1
[ -s "$S/foto.heic" ] || { echo "nota    sin foto HEIC para probar: $(tail -1 "$S/foto.txt" 2> /dev/null)"; }
openssl req -x509 -newkey rsa:2048 -nodes -days 30 -subj "/CN=Persona de Prueba" -keyout "$S/firma/k.pem" -out "$S/firma/c.pem" 2> /dev/null
openssl pkcs12 -export -inkey "$S/firma/k.pem" -in "$S/firma/c.pem" -out "$S/firma/pki/firma.p12" -passout pass:prueba || { echo "FALLO: no se ha podido hacer el certificado de prueba"; exit 1; }
export CALIOPDF_FUENTES=$PWD CALIOPDF_IDIOMA=es LANG=es_ES.UTF-8 LC_ALL=es_ES.UTF-8
[ $# -gt 0 ] || set -- $( (cd "$C" && ls guion-1*.txt | grep -v teclas-mac; cd "$OLDPWD/$X" && ls guion-*.txt) | sed 's/\.txt$//')
for G in "$@"; do
  O=$X/$G.txt; [ -f "$O" ] || O=$C/$G.txt; sed "s#/workspace/bench-out/#$S/#g" "$O" > "$S/app/$G.txt"; rm -f "$S/app/$G.log"
  # Cada prueba empieza de cero.
  XDG_DATA_HOME=$(mktemp -d); export XDG_DATA_HOME
  CALIOPDF_PRUEBA="$S/app/$G.txt" timeout 180 xvfb-run -a -s "-screen 0 1440x900x24" "$EXE" > "$S/app/$G.out" 2>&1; R=$?
  [ ! -f "$XDG_DATA_HOME/CalioPDF/errores.log" ] || cp "$XDG_DATA_HOME/CalioPDF/errores.log" "$S/app/$G-errores.log"
  if [ ! -s "$S/app/$G.log" ]; then echo "FALLO $G: no ha llegado a arrancar (rc $R)"; tail -20 "$S/app/$G.out"; F=1
  elif grep -qE 'FALLO |ERROR ' "$S/app/$G.log" || [ $R != 0 ]; then echo "FALLO $G (rc $R)"; grep -E 'FALLO |ERROR ' "$S/app/$G.log" | head -6 | sed 's/^/FALLO     /'; F=1
  else echo "bien    $G $(grep -c '  bien' "$S/app/$G.log") comprobaciones"; fi
done
exit $F
