#!/bin/sh
# Todos los iconos, desde el dibujo: el de la app y el instalador (app.ico, app-128.png) y los del paquete de la Store, en los tamaños que pide Windows.
# packaging/store/iconos.sh (necesita ImageMagick con SVG). Solo hace falta repetirlo si cambia el dibujo: los PNG van en el repositorio.
# De 16 a 24 px se usa app-mini.svg, otro dibujo con lo justo (pelo, cinta y perfil): con el entero, a ese tamaño parece un puño.
set -eu
cd "$(dirname "$0")/../.."
A=src/CalioPdf.App/Assets; D=packaging/store/iconos
mkdir -p $D; rm -f $D/*.png
# pinta <lado del dibujo> <lado del lienzo> <fichero>: se dibuja a 4 veces el tamaño y se reduce, que sale más limpio.
pinta() { [ "$1" -le 24 ] && SVG=$A/app-mini.svg || SVG=$A/app.svg; magick -background none -density $(( $1 * 4 * 96 / 256 )) "$SVG" -resize "$1x$1" -gravity center -extent "$2x$2" -strip -define png:exclude-chunks=date "PNG32:$D/$3"; }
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
# El de la app: los mismos dibujos, juntos en un .ico.
L=""; for T in 256 128 64 48 40 32 24 20 16; do [ -f "$D/Icono44.targetsize-$T.png" ] || pinta $T $T "paso-$T.png"; F="$D/paso-$T.png"; [ -f "$F" ] || F="$D/Icono44.targetsize-$T.png"; L="$L $F"; done
magick $L $A/app.ico; cp $D/paso-128.png $A/app-128.png; rm -f $D/paso-*.png
ls $D | wc -l
