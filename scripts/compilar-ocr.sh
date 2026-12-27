#!/bin/sh
# Compila el reconocedor de texto en native/ocr/ (Windows y Linux). Solo hace falta al cambiar de versión de Tesseract o Leptonica: ya va compilado.
# Uso: scripts/compilar-ocr.sh [linux|win]    Antes, su código en la carpeta de CALIO_REPOS (si no se dice, repos/):
#   git clone --depth 1 -b 5.5.6 https://github.com/tesseract-ocr/tesseract repos/tesseract
#   git clone --depth 1 -b 1.87.0 https://github.com/DanBloomberg/leptonica repos/leptonica
set -eu
cd "$(dirname "$0")/.."
[ -f docker/.env ] && . docker/.env
D=${CALIO_DOCKER:-docker}; I=${CALIO_IMAGEN_OCR:-localhost/caliopdf/ocr-build:trixie}; R=$(cd "${CALIO_REPOS:-repos}" && pwd)
flock -w 1800 "${CALIO_LOCK:-/tmp/caliopdf-build.lock}" $D build -q -t "$I" docker/ocr
mkdir -p native/ocr
for T in ${*:-linux win}; do
  $D run --rm --network none --memory 4g --cpus "${CALIO_NUCLEOS:-2}" ${CALIO_CPUSET:+--cpuset-cpus "$CALIO_CPUSET"} --cpu-shares 128 --user "${CALIO_USUARIO:-1000:1000}" --tmpfs /tmp:rw,exec,size=2g \
    -v "$R:/repos:ro" -v "$PWD/docker/ocr:/guion:ro" -v "$PWD/native/ocr:/salida" "$I" sh /guion/compilar.sh "$T"
done
