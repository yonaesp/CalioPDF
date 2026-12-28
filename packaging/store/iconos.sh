#!/bin/sh
# Los iconos del paquete de la Store, en todos los tamaños que pide Windows, desde app.svg: packaging/store/iconos.sh (necesita ImageMagick con SVG).
# Solo hace falta repetirlo si cambia el icono: los PNG van en el repositorio.
set -eu
cd "$(dirname "$0")/../.."
SVG=src/CalioPdf.App/Assets/app.svg; D=packaging/store/iconos
mkdir -p $D; rm -f $D/*.png
# pinta <lado del dibujo> <lado del lienzo> <fichero>: se dibuja a 4 veces el tamaño y se reduce, que sale más limpio.
pinta() { magick -background none -density $(( $1 * 4 * 96 / 256 )) "$SVG" -resize "$1x$1" -gravity center -extent "$2x$2" -strip -define png:exclude-chunks=date "PNG32:$D/$3"; }
for E in 100 125 150 200 400; do
  pinta $(( 44 * E / 100 )) $(( 44 * E / 100 )) "Icono44.scale-$E.png"
  pinta $(( 100 * E / 100 )) $(( 150 * E / 100 )) "Icono150.scale-$E.png"
  pinta $(( 50 * E / 100 )) $(( 50 * E / 100 )) "Tienda.scale-$E.png"
done
# Los de la barra de tareas y el Explorador, sin placa de fondo: en tema oscuro y en claro.
for T in 16 20 24 30 32 36 40 48 60 64 72 80 96 256; do
  pinta $T $T "Icono44.targetsize-$T.png"
  cp "$D/Icono44.targetsize-$T.png" "$D/Icono44.targetsize-${T}_altform-unplated.png"
  cp "$D/Icono44.targetsize-$T.png" "$D/Icono44.targetsize-${T}_altform-lightunplated.png"
done
ls $D | wc -l
