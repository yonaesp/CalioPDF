#!/bin/bash
# El reconocedor de texto para Mac, compilado en un Mac: docker/ocr/compilar-mac.sh [arm64|x86_64…]    Deja native/ocr/libcaliopdf-ocr.dylib, con los chips que se pidan.
# Baja Tesseract y Leptonica en las versiones de scripts/compilar-ocr.sh y les pone lo mismo que docker/ocr/compilar.sh: el puente, y fuera solo las funciones que usa la app.
set -euo pipefail
cd "$(dirname "$0")/../.."; RAIZ=$PWD; T=$(mktemp -d); export MACOSX_DEPLOYMENT_TARGET=14.0
git clone -q --depth 1 -b 5.5.6 https://github.com/tesseract-ocr/tesseract "$T/tesseract"
git clone -q --depth 1 -b 1.87.0 https://github.com/DanBloomberg/leptonica "$T/leptonica"
# Una etiqueta se puede mover: se comprueba que sigue siendo el mismo código.
[ "$(git -C "$T/tesseract" rev-parse HEAD) $(git -C "$T/leptonica" rev-parse HEAD)" = "fd17c671c51d6f752f5497345b8cd789297042a6 13275a278eb55b5746e33f95fbf5a2c8f604b3ab" ] || { echo "Tesseract o Leptonica no son los de siempre"; exit 1; }
cat docker/ocr/puente.cpp >> "$T/tesseract/src/api/capi.cpp"
# Las mismas funciones que en Windows, con la raya que les pone el Mac delante.
sed -n 's/^  \([A-Za-z0-9]*\)\r*$/_\1/p' docker/ocr/funciones.def > "$T/funciones.txt"; [ "$(wc -l < "$T/funciones.txt")" -gt 20 ]
HECHAS=()
for A in ${*:-arm64}; do
  B=$T/$A; I=$B/i; mkdir -p "$B"
  P=(-G Ninja -DCMAKE_BUILD_TYPE=Release -DCMAKE_POLICY_DEFAULT_CMP0077=NEW -DCMAKE_INSTALL_PREFIX="$I" -DCMAKE_PREFIX_PATH="$I" -DCMAKE_OSX_ARCHITECTURES="$A")
  # Para el otro chip se dice el sistema a mano: si no, Tesseract busca las instrucciones del chip en el que se compila.
  [ "$A" = "$(uname -m)" ] || P+=(-DCMAKE_SYSTEM_NAME=Darwin -DCMAKE_SYSTEM_PROCESSOR="$A")
  cmake -S "$T/leptonica" -B "$B/l" "${P[@]}" -DBUILD_SHARED_LIBS=OFF -DBUILD_PROG=OFF -DSW_BUILD=OFF -DENABLE_ZLIB=OFF -DENABLE_PNG=OFF -DENABLE_GIF=OFF \
    -DENABLE_JPEG=OFF -DENABLE_TIFF=OFF -DENABLE_WEBP=OFF -DENABLE_OPENJPEG=OFF > "$B/l.log" 2>&1 || { tail -30 "$B/l.log"; exit 1; }
  ninja -C "$B/l" install >> "$B/l.log" 2>&1 || { tail -30 "$B/l.log"; exit 1; }
  cmake -S "$T/tesseract" -B "$B/t" "${P[@]}" -DCMAKE_CXX_FLAGS="-O2 -DTESS_API= -ffunction-sections -fdata-sections" -DBUILD_SHARED_LIBS=OFF -DBUILD_TRAINING_TOOLS=OFF -DSW_BUILD=OFF -DGRAPHICS_DISABLED=ON \
    -DDISABLED_LEGACY_ENGINE=ON -DDISABLE_TIFF=ON -DDISABLE_ARCHIVE=ON -DDISABLE_CURL=ON -DOPENMP_BUILD=OFF -DENABLE_NATIVE=OFF -DINSTALL_CONFIGS=OFF -DENABLE_CCACHE=OFF -DLEPT_TIFF_RESULT=1 -DLEPT_TIFF_RESULT__TRYRUN_OUTPUT= > "$B/t.log" 2>&1 || { grep -A12 "CMake Error" "$B/t.log"; tail -8 "$B/t.log"; exit 1; }
  grep -iE 'neon|avx|sse|fma|Legacy' "$B/t.log" | head -12 || true
  ninja -C "$B/t" libtesseract >> "$B/t.log" 2>&1 || { grep -m12 -iE 'error|undefined' "$B/t.log"; tail -15 "$B/t.log"; exit 1; }
  TES=$(find "$B/t" -name '*tesseract*.a' | head -1); LEP=$(find "$I" -name '*lept*.a' | head -1); CAPI=$(find "$B/t" -name 'capi.cpp.o' | head -1)
  [ -n "$TES" ] && [ -n "$LEP" ] && [ -n "$CAPI" ] || { echo "FALLO: falta algo: «$TES» «$LEP» «$CAPI»"; exit 1; }
  clang++ -arch "$A" -dynamiclib -O2 -o "$B/libcaliopdf-ocr.dylib" "$CAPI" "$TES" "$LEP" -Wl,-dead_strip -Wl,-exported_symbols_list,"$T/funciones.txt" -install_name @rpath/libcaliopdf-ocr.dylib
  strip -x "$B/libcaliopdf-ocr.dylib"; HECHAS+=("$B/libcaliopdf-ocr.dylib")
done
mkdir -p native/ocr; lipo -create "${HECHAS[@]}" -output native/ocr/libcaliopdf-ocr.dylib; codesign --force --sign - native/ocr/libcaliopdf-ocr.dylib
# Tienen que estar todas: una que falte no se nota hasta que alguien reconoce un texto.
for A in $(lipo -archs native/ocr/libcaliopdf-ocr.dylib); do
  nm -gU -arch "$A" native/ocr/libcaliopdf-ocr.dylib | awk '{print $NF}' | sort > "$T/estan.txt"
  FALTAN=$(grep -oE '^  [A-Za-z0-9]+' docker/ocr/funciones.def | sed 's/^  /_/' | sort | comm -23 - "$T/estan.txt")
  [ -z "$FALTAN" ] || { echo "FALLO: a la biblioteca ($A) le faltan funciones: $FALTAN"; exit 1; }
done
# Solo puede pedir lo que trae cualquier Mac.
otool -L native/ocr/libcaliopdf-ocr.dylib | grep '^	' | grep -vE '@rpath/libcaliopdf-ocr|/usr/lib/(libc\+\+|libSystem)' && { echo "FALLO: pide una biblioteca que un Mac normal no trae"; exit 1; }
echo "bien    libcaliopdf-ocr.dylib: $(lipo -archs native/ocr/libcaliopdf-ocr.dylib), $(du -k native/ocr/libcaliopdf-ocr.dylib | cut -f1) KB, $(nm -gU native/ocr/libcaliopdf-ocr.dylib | wc -l | tr -d ' ') funciones"
