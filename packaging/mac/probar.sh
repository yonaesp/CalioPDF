#!/bin/bash
# Pasa guiones de prueba a la app ya hecha, en un Mac: packaging/mac/probar.sh <carpeta de salida> [guion…]    Sin guiones, todos los de packaging/mac/pruebas.
# En los guiones, «/workspace/bench-out/» es la carpeta de salida, donde antes se copian los PDF de prueba.
set -uo pipefail
cd "$(dirname "$0")/../.."; . packaging/marca.sh
S=${1:?falta la carpeta de salida}; shift; mkdir -p "$S/app"; S=$(cd "$S" && pwd); P=$PWD/packaging/mac/pruebas; EXE="$PWD/dist/mac/$APPNAME.app/Contents/MacOS/$APPID"; F=0
DATOS="${HOME:?}/Library/Application Support/${APPID:?}"
mkdir -p "$S/varios"; find "$P" -type f ! -name '*.txt' -exec cp {} "$S/" \; -exec cp {} "$S/varios/" \;
# Una foto como las de un iPhone.
sips -s format heic "$P/cuadrantes.png" --out "$S/foto.heic" > /dev/null || echo "FALLO: no se ha podido hacer la foto HEIC"
mkdir -p "$S/guia" "$S/firma/pki"; export CALIOPDF_FUENTES=$PWD CALIOPDF_IDIOMA=es
# Un certificado de mentira para firmar, hecho aquí mismo. Con el openssl del propio Mac: lo que hace el de Homebrew no lo lee su llavero.
/usr/bin/openssl req -x509 -newkey rsa:2048 -nodes -days 30 -subj "/CN=Persona de Prueba" -keyout "$S/firma/k.pem" -out "$S/firma/c.pem" 2> /dev/null
/usr/bin/openssl pkcs12 -export -inkey "$S/firma/k.pem" -in "$S/firma/c.pem" -out "$S/firma/pki/firma.p12" -passout pass:prueba || { echo "FALLO: no se ha podido hacer el certificado de prueba"; exit 1; }
# Y el mismo, en un llavero aparte, como si fuera el de la FNMT. Solo en las máquinas de GitHub: en el Mac de alguien no se toca su lista de llaveros.
if [ "${GITHUB_ACTIONS:-}" = true ]; then
  K="$S/firma/prueba.keychain-db"; security create-keychain -p prueba "$K" && security unlock-keychain -p prueba "$K" && security set-keychain-settings "$K"
  security import "$S/firma/pki/firma.p12" -k "$K" -P prueba -A > /dev/null && security set-key-partition-list -S "apple-tool:,apple:,unsigned:,cdhash:$(codesign -dvvv "$EXE" 2>&1 | sed -n 's/^CDHash=//p')" -s -k prueba "$K" > /dev/null
  security list-keychains -d user -s "$K" $(security list-keychains -d user | tr -d '"')
  # .NET solo mira el predeterminado, que en un Mac normal es «Inicio de sesión»: ahí va el de la FNMT al abrirlo con doble clic.
  security default-keychain -d user -s "$K"; security find-identity "$K" | sed 's/^/    /'
fi
[ $# -gt 0 ] || set -- $(cd "$P" && ls *.txt | sed 's/\.txt$//')
for G in "$@"; do
  sed "s#/workspace/bench-out/#$S/#g" "$P/$G.txt" > "$S/app/$G.txt"; : > "$S/app/$G.log"
  # Cada prueba empieza de cero: lo que dejó la anterior se aparta.
  [ ! -d "$DATOS" ] || mv "$DATOS" "$(mktemp -d)/"
  # Si se queda colgada, se corta a los 3 minutos y se saca una foto de cómo estaba.
  CALIOPDF_PRUEBA="$S/app/$G.txt" LC_ALL=es_ES.UTF-8 LANG=es_ES.UTF-8 "$EXE" -AppleLanguages '(es)' -AppleLocale es_ES > "$S/app/$G.out" 2>&1 & N=$!
  for i in $(seq 180); do kill -0 $N 2> /dev/null || break; sleep 1; done
  if kill -0 $N 2> /dev/null; then screencapture -x "$S/app/$G-colgado.png"; sample $N 2 -file "$S/app/$G-colgado.txt" > /dev/null 2>&1; kill -9 $N; echo "FALLO $G: no acaba"; F=1; fi
  wait $N 2> /dev/null; C=$?
  [ ! -f "$DATOS/errores.log" ] || cp "$DATOS/errores.log" "$S/app/$G-errores.log"
  if [ ! -s "$S/app/$G.log" ]; then echo "FALLO $G: no ha llegado a arrancar (rc $C)"; tail -20 "$S/app/$G.out"; F=1
  elif grep -qE 'FALLO |ERROR ' "$S/app/$G.log" || [ $C != 0 ]; then echo "FALLO $G (rc $C)"; grep -E 'FALLO |ERROR ' "$S/app/$G.log" | head -6 | sed 's/^/FALLO     /'; echo "--- $G, entero:"; cut -c1-300 "$S/app/$G.log"; F=1; [ "$G" != guion-mac-convertir ] || packaging/mac/probar-navegador.sh "$S/pagina.html"
  else echo "bien    $G $(grep -c '  bien' "$S/app/$G.log") comprobaciones"; fi
done
exit $F
