#!/bin/bash
# Hace la app de Mac, en un Mac: packaging/mac/empaquetar.sh <versión> [arm64|x64]    Deja dist/mac/<Nombre>.app
# Va firmada solo para que arranque (firma local, «ad hoc»): sin una cuenta de pago de Apple, quien la baja tiene que darle permiso la primera vez.
set -euo pipefail
cd "$(dirname "$0")/../.."; . packaging/marca.sh
V=${1:?falta la versión}; A=${2:-arm64}; D=dist/mac; APP="$D/$APPNAME.app"; P=$D/publicado-$A
rm -rf "./dist/mac/${APPNAME:?}.app" "./dist/mac/publicado-${A:?}"; mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
# A código máquina, como la de Windows: un solo ejecutable, que en Contents/MacOS solo hay programas y la firma vale. Con NATIVA=0, la de siempre.
if [ "${NATIVA:-1}" = 1 ]; then MODO="-p:Nativo=1"; else MODO="-p:PublishSingleFile=true -p:PublishReadyToRunComposite=false"; fi   # Composite es lo de fábrica en Mac, y engorda 160 MB
dotnet publish src/CalioPdf.App -c Release -r "osx-$A" -o "$P" -p:Version="$V" $MODO -nologo -v q
rm -rf "$P/${APPID:?}.dSYM"
[ -x "$P/$APPID" ] || { echo "FALLO: no ha salido el programa"; exit 1; }
mv "$P/idiomas" "$APP/Contents/Resources/idiomas"
SOBRA=$(find "$P" -type f ! -name '*.dylib' ! -name "$APPID" ! -name '*.json'); [ -z "$SOBRA" ] || { echo "FALLO: en la carpeta del programa hay algo que no lo es:"; echo "$SOBRA"; exit 1; }
cp "$P/$APPID" "$P"/*.dylib "$APP/Contents/MacOS/"
NUGET_PACKAGES=${NUGET_PACKAGES:-$HOME/.nuget/packages} packaging/licencias.sh "$APP/Contents/Resources" "osx-$A" "$(find src/CalioPdf.App/obj/Release src/CalioPdf.App/bin/Release -path "*osx-$A*" -name "$APPID.deps.json" | head -1)"
sed "s/@@NOMBRE@@/$APPNAME/g; s/@@PROGRAMA@@/$APPID/g; s/@@VERSION@@/$V/g" packaging/mac/Info.plist > "$APP/Contents/Info.plist"
plutil -lint -s "$APP/Contents/Info.plist"
I=$(mktemp -d)/app.iconset; mkdir "$I"
DOBLE="@2x"
for T in 16 32 128 256 512; do
  sips -z $T $T packaging/mac/icono-1024.png --out "$I/icon_${T}x$T.png" > /dev/null
  sips -z $((T*2)) $((T*2)) packaging/mac/icono-1024.png --out "$I/icon_${T}x$T$DOBLE.png" > /dev/null
done
iconutil -c icns "$I" -o "$APP/Contents/Resources/app.icns"
# Las bibliotecas vienen para los dos chips: se queda el de esta app.
for L in "$APP"/Contents/MacOS/*.dylib; do
  C=$([ "$A" = x64 ] && echo x86_64 || echo arm64)
  case " $(lipo -archs "$L") " in " $C ") ;; *" $C "*) lipo "$L" -thin "$C" -output "$L.uno" && mv "$L.uno" "$L" ;; *) echo "FALLO: $(basename "$L") no es para $C"; exit 1 ;; esac
done
# De dentro afuera: primero las bibliotecas y al final la app.
for L in "$APP"/Contents/MacOS/*.dylib; do codesign --force --sign - "$L" 2> /dev/null; done
codesign --force --sign - "$APP" 2> /dev/null
codesign --verify --deep --strict "$APP" || { echo "FALLO: la firma local no vale, y el Mac diría que la app está dañada"; exit 1; }
echo "bien    $APP $V ($A): $(du -sm "$APP" | cut -f1) MB, firma local correcta"
