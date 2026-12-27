#!/bin/sh
# Dentro del contenedor: /repos (solo lectura), /salida. Uso: compilar.sh linux|win
set -eu
# Solo se exportan las funciones que usa la app (funciones.def y funciones.map): lo demás se queda fuera y la biblioteca ocupa la mitad.
cd /tmp; rm -rf l t i s; I=/tmp/i
case $1 in
  win) cat > c.cmake <<'C'
set(CMAKE_SYSTEM_NAME Windows)
set(CMAKE_SYSTEM_PROCESSOR AMD64)
set(CMAKE_C_COMPILER x86_64-w64-mingw32-gcc-posix)
set(CMAKE_CXX_COMPILER x86_64-w64-mingw32-g++-posix)
set(CMAKE_RC_COMPILER x86_64-w64-mingw32-windres)
set(CMAKE_FIND_ROOT_PATH /usr/x86_64-w64-mingw32 /tmp/i)
set(CMAKE_FIND_ROOT_PATH_MODE_PROGRAM NEVER)
set(CMAKE_FIND_ROOT_PATH_MODE_LIBRARY ONLY)
set(CMAKE_FIND_ROOT_PATH_MODE_INCLUDE ONLY)
set(CMAKE_FIND_ROOT_PATH_MODE_PACKAGE ONLY)
C
     # Tesseract pide «Ws2_32», y aquí los nombres distinguen mayúsculas.
     mkdir -p /tmp/lib; ln -sf /usr/x86_64-w64-mingw32/lib/libws2_32.a /tmp/lib/libWs2_32.a
     X="-DCMAKE_TOOLCHAIN_FILE=/tmp/c.cmake"
     # GCC no alinea la pila a 32 bytes en Windows, y una orden AVX que lo dé por hecho revienta (GCC 54412): el ensamblador las cambia por las que no lo piden.
     F="-O2 -DTESS_API= -ffunction-sections -fdata-sections -Wa,-muse-unaligned-vector-move"; L="-L/tmp/lib -static -static-libgcc -static-libstdc++ -Wl,--gc-sections -s /guion/funciones.def -lws2_32"; S=x86_64-w64-mingw32-strip; G=x86_64-w64-mingw32-g++-posix; O=caliopdf-ocr.dll;;
  linux) X=""; F="-O2 -DTESS_API= -fPIC -ffunction-sections -fdata-sections"; L="-static-libgcc -static-libstdc++ -Wl,--gc-sections -Wl,--version-script=/guion/funciones.map -s"; S=strip; G=g++; O=libcaliopdf-ocr.so;;
esac
P="-G Ninja -DCMAKE_BUILD_TYPE=Release -DCMAKE_POLICY_DEFAULT_CMP0077=NEW -DCMAKE_INSTALL_PREFIX=$I -DCMAKE_PREFIX_PATH=$I"
cmake -S /repos/leptonica -B l $P $X -DCMAKE_C_FLAGS="$F" -DBUILD_SHARED_LIBS=OFF -DBUILD_PROG=OFF -DSW_BUILD=OFF -DENABLE_ZLIB=OFF -DENABLE_PNG=OFF -DENABLE_GIF=OFF \
  -DENABLE_JPEG=OFF -DENABLE_TIFF=OFF -DENABLE_WEBP=OFF -DENABLE_OPENJPEG=OFF > l.log 2>&1 || { tail -30 l.log; exit 1; }
{ ninja -C l -j2 install; } >> l.log 2>&1 || { tail -30 l.log; exit 1; }
mkdir s; cp -r /repos/tesseract s/t; cat /guion/puente.cpp >> s/t/src/api/capi.cpp
cmake -S s/t -B t $P $X -DCMAKE_CXX_FLAGS="$F" -DBUILD_SHARED_LIBS=OFF -DBUILD_TRAINING_TOOLS=OFF -DSW_BUILD=OFF -DGRAPHICS_DISABLED=ON \
  -DDISABLED_LEGACY_ENGINE=ON -DDISABLE_TIFF=ON -DDISABLE_ARCHIVE=ON -DDISABLE_CURL=ON -DOPENMP_BUILD=OFF -DENABLE_NATIVE=OFF -DINSTALL_CONFIGS=OFF -DENABLE_CCACHE=OFF -DLEPT_TIFF_RESULT=1 -DLEPT_TIFF_RESULT__TRYRUN_OUTPUT= > t.log 2>&1 || { grep -A12 "CMake Error" t.log; tail -8 t.log; exit 1; }
grep -iE 'avx|sse|fma|Leptonica|Legacy' t.log | head -20
ninja -C t -j2 libtesseract >> t.log 2>&1 || { grep -m12 -iE 'error|undefined' t.log; tail -15 t.log; exit 1; }
# Se enlaza a mano desde las funciones exportadas (capi.cpp): solo entran los trozos de Tesseract y Leptonica que hacen falta.
A=$(find t -name '*tesseract*.a' | head -1); C=$(find t -name 'capi.cpp.o*' | head -1); E=/tmp/leptonica.a
# Para Windows, Leptonica llama «.dll» también a su biblioteca estática.
cp "$(find $I l -name '*leptonica*.a' -o -name '*leptonica*.dll' | head -1)" $E
[ -n "$A" ] && [ -n "$C" ] && [ -n "$E" ] || { echo "falta algo: «$A» «$C» «$E»"; exit 1; }
$G -shared $F -o "/salida/$O" "$C" "$A" "$E" $L
$S "/salida/$O"
ls -l "/salida/$O"
case $1 in win) x86_64-w64-mingw32-objdump -p "/salida/$O" | grep 'DLL Name';; *) ldd "/salida/$O";; esac
