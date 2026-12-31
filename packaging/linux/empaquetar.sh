#!/bin/bash
# La versión para Linux (x64), en dos formas: packaging/linux/empaquetar.sh <versión>    Deja dist/linux/<Id>-<v>-linux-x64.AppImage y .deb
# Se hace en Ubuntu 22.04 a propósito: lo que se compila en uno más nuevo no abre en las distribuciones de hace unos años. Hace falta clang, zlib1g-dev, squashfs-tools, dpkg y rsvg-convert o imagemagick.
# PUBLICADO=<carpeta>: lo ya publicado, para ensayar solo el empaquetado.
# RUNTIME=<fichero>: el arranque de AppImage, ya bajado y comprobado (github.com/AppImage/type2-runtime). Sin él, solo sale el .deb.
set -euo pipefail
cd "$(dirname "$0")/../.."; . packaging/marca.sh
V=${1:?falta la versión}; D=dist/linux; P=$D/publicado; A=$D/caja; L=$A/usr/lib/${APPID,,}; ID=com.caliopdf.$APPID; N=${APPID,,}
rm -rf ./dist/linux/publicado ./dist/linux/caja ./dist/linux/deb; mkdir -p "$P" "$L" "$A/usr/bin" "$A/usr/share/applications" "$A/usr/share/metainfo"
if [ -n "${PUBLICADO:-}" ]; then cp -r "$PUBLICADO/." "$P/"; else dotnet publish src/CalioPdf.App -c Release -r linux-x64 -o "$P" -p:Version="$V" -p:Nativo=1 -nologo -v q; fi
[ -x "$P/$APPID" ] && [ ! -e "$P/$APPID.dll" ] || { echo "FALLO: no ha salido el programa a código máquina"; exit 1; }
cp "$P/$APPID" "$P"/*.so "$L/"; cp -r "$P/idiomas" "$L/idiomas"; chmod 755 "$L/$APPID"; chmod 644 "$L"/*.so
# Lo más nuevo que se pide a la distribución: con 2.35, desde Ubuntu 22.04, Debian 12 y Fedora 36.
for F in "$L/$APPID" "$L"/*.so; do
  G=$(objdump -T "$F" | grep -o 'GLIBC_2\.[0-9]*' | sort -Vu | tail -1); [ "$(printf '%s\nGLIBC_%s\n' "$G" "${GLIBC:-2.35}" | sort -V | tail -1)" = "GLIBC_${GLIBC:-2.35}" ] || { echo "FALLO: $(basename "$F") pide $G"; exit 1; }; done
NUGET_PACKAGES=${NUGET_PACKAGES:-$HOME/.nuget/packages} packaging/licencias.sh "$L" linux-x64 "${DEPS:-$(find src/CalioPdf.App/obj/Release src/CalioPdf.App/bin/Release -path '*linux-x64*' -name "$APPID.deps.json" | head -1)}"
ln -s "../lib/$N/$APPID" "$A/usr/bin/$N"
for T in 64 128 256 512; do I=$A/usr/share/icons/hicolor/${T}x$T/apps; mkdir -p "$I"; convert packaging/mac/icono-1024.png -resize ${T}x$T "PNG32:$I/$ID.png"; done
sed "s/@@NOMBRE@@/$APPNAME/g; s/@@PROGRAMA@@/$APPID/g; s/@@ORDEN@@/$N/g; s/@@ID@@/$ID/g" packaging/linux/app.desktop > "$A/usr/share/applications/$ID.desktop"
sed "s/@@NOMBRE@@/$APPNAME/g; s/@@ID@@/$ID/g; s/@@VERSION@@/$V/g; s/@@FECHA@@/$(date +%F)/g; s#@@WEB@@#$APPSITE#g; s#@@CODIGO@@#$APPSOURCE#g" packaging/linux/metainfo.xml > "$A/usr/share/metainfo/$ID.metainfo.xml"
desktop-file-validate "$A/usr/share/applications/$ID.desktop"
appstreamcli validate --no-net "$A/usr/share/metainfo/$ID.metainfo.xml" || { echo "FALLO: metainfo"; exit 1; }

# El .deb: Debian, Ubuntu, Mint…
B=$D/deb; mkdir -p "$B/DEBIAN"; cp -r "$A/usr" "$B/usr"; mkdir -p "$B/usr/share/doc/$N"; cp packaging/linux/copyright "$B/usr/share/doc/$N/copyright"
sed "s/@@ORDEN@@/$N/g; s/@@VERSION@@/$V/g; s#@@WEB@@#$APPSITE#g; s/@@TAMANO@@/$(du -sk "$B/usr" | cut -f1)/g" packaging/linux/control > "$B/DEBIAN/control"
find "$B" -type d -exec chmod 755 {} +; find "$B/usr/share" "$B/usr/lib/$N/idiomas" "$B/usr/lib/$N/licencias" -type f -exec chmod 644 {} +
(cd "$B" && find usr -type f -print0 | sort -z | xargs -0 md5sum > DEBIAN/md5sums)
dpkg-deb --root-owner-group -Zxz --build "$B" "$D/$APPID-$V-linux-x64.deb" > /dev/null
echo "bien    $D/$APPID-$V-linux-x64.deb: $(du -m "$D/$APPID-$V-linux-x64.deb" | cut -f1) MB"

# El AppImage: un solo fichero, para cualquier distribución y sin instalar nada. Es el arranque y, detrás, la carpeta comprimida.
[ -n "${RUNTIME:-}" ] || { echo "nota    sin RUNTIME no se hace el AppImage"; exit 0; }
cp packaging/linux/AppRun "$A/AppRun"; sed -i "s/@@ORDEN@@/$N/g; s/@@PROGRAMA@@/$APPID/g" "$A/AppRun"; chmod 755 "$A/AppRun"
cp "$A/usr/share/applications/$ID.desktop" "$A/"; cp "$A/usr/share/icons/hicolor/256x256/apps/$ID.png" "$A/$ID.png"; ln -s "$ID.png" "$A/.DirIcon"
cp packaging/linux/AppImage-arranque.txt "$L/licencias/"
mksquashfs "$A" "$D/caja.squashfs" -root-owned -noappend -comp zstd -Xcompression-level 19 -b 1M -quiet -no-progress
cat "$RUNTIME" "$D/caja.squashfs" > "$D/$APPID-$V-linux-x64.AppImage"; chmod 755 "$D/$APPID-$V-linux-x64.AppImage"; rm "$D/caja.squashfs"
echo "bien    $D/$APPID-$V-linux-x64.AppImage: $(du -m "$D/$APPID-$V-linux-x64.AppImage" | cut -f1) MB"
