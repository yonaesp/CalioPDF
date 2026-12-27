#!/bin/sh
# Prueba la app en Linux con Xvfb y un guion (órdenes en src/CalioPdf.App/Views/MainWindow.Autotest.cs).
# Se ejecuta DENTRO del contenedor y sin red:
#   docker compose -f docker/docker-compose.yml run --rm offline \
#     scripts/probar-app.sh docs/ejemplo/guion.txt [ancho x alto]
# ESCALA=1.25 imita el escalado de pantalla de Windows al 125 %.
# Deja <guion>.log y las capturas que pida el guion.
set -eu
GUION="$1"
PANTALLA="${2:-1280x720}"
# APP=<ejecutable publicado> prueba esa publicación en vez de compilar.
APP="${APP:-}"
if [ -z "$APP" ]; then
  dotnet build src/CalioPdf.App -c Release -v q -nologo 2>&1 | grep -E " error |rror\(s\)" || true
  APP="dotnet src/CalioPdf.App/bin/Release/net10.0/CalioPDF.dll"
fi
rm -f "${GUION%.txt}.log"
ESCALA="${ESCALA:-1}"
# Cada prueba empieza de cero, sin recientes ni firmas de otra; y con la coma decimal, como un Windows en español.
XDG_DATA_HOME="$(mktemp -d)"; export XDG_DATA_HOME
export LANG="${CULTURA:-es_ES.UTF-8}"
AVALONIA_GLOBAL_SCALE_FACTOR="$ESCALA" CALIOPDF_PRUEBA="$PWD/$GUION" CALIOPDF_BANDEJA=/tmp/bandeja.pdf timeout 300 xvfb-run -a -s "-screen 0 ${PANTALLA}x24" \
  $APP
# Sale con error si la prueba apuntó algún fallo.
! grep -qE "FALLO |ERROR " "${GUION%.txt}.log"
