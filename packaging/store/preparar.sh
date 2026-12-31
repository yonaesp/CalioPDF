#!/bin/sh
# Prepara la carpeta del paquete de la Microsoft Store en dist/store, con lo que deja packaging/empaquetar.sh en dist/instalador/app:
#   packaging/store/preparar.sh <versión> <fichero con la identidad>
# El fichero lleva STORE_NAME, STORE_PUBLISHER, STORE_PUBLISHER_NAME y STORE_DISPLAY_NAME, tal como salen en Partner Center, «Identidad del producto».
# Después, con el SDK de Windows, desde dist/store:
#   makepri createconfig /cf ..\pri.xml /dq en /o   ·   makepri new /pr . /cf ..\pri.xml /of resources.pri /o   (con solo las carpetas iconos y textos dentro; textos no va en el paquete)
#   makeappx pack /d . /p ..\CalioPDF.msix /o
set -eu
cd "$(dirname "$0")/../.."
. packaging/marca.sh
VERSION="${1:?falta la versión, por ejemplo 1.0.0}"; ID="${2:?falta el fichero con la identidad}"
APP=dist/instalador/app; D=dist/store
test -f "$APP/$APPID.exe" || { echo "ERROR: antes, packaging/empaquetar.sh $VERSION"; exit 1; }
valor() { sed -n "s/^$1=//p" "$ID" | tr -d '\r' | sed "s/^[\"']//; s/[\"']$//"; }
# Para meterlo en el XML y en la orden de sed.
seguro() { printf '%s' "$1" | sed 's/&/\&amp;/g; s/</\&lt;/g; s/"/\&quot;/g; s/[\\&|]/\\&/g'; }
rm -rf "$D"; mkdir -p "$D/app"
cp -r "$APP/." "$D/app/"
cp -r packaging/store/iconos "$D/iconos"; cp -r packaging/store/textos "$D/textos"
cp packaging/store/AppxManifest.xml "$D/AppxManifest.xml"
for CLAVE in NAME PUBLISHER PUBLISHER_NAME DISPLAY_NAME; do
  V=$(valor "STORE_$CLAVE"); [ -n "$V" ] || { echo "ERROR: falta STORE_$CLAVE"; exit 1; }
  sed -i "s|@@$CLAVE@@|$(seguro "$V")|g" "$D/AppxManifest.xml"
done
sed -i "s|@@VERSION@@|$VERSION|; s|@@EXE@@|$APPID.exe|g" "$D/AppxManifest.xml"
! grep -n '@@' "$D/AppxManifest.xml" | grep -v '<!--' || { echo "ERROR: queda algo sin rellenar"; exit 1; }
echo "bien    $D: $(find "$D" -type f | wc -l) ficheros, $(du -sm "$D" | cut -f1) MB"
