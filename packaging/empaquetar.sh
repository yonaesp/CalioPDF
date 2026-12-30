#!/bin/sh
# Publica la app para Windows y arma el instalador. Se ejecuta DENTRO del contenedor (servicio offline):
#   docker compose -f docker/docker-compose.yml run --rm offline packaging/empaquetar.sh 1.0.0
# Con -e NATIVA=<carpeta>, empaqueta la que haya ahí, compilada en Windows con «dotnet publish src/CalioPdf.App -c Release -r win-x64 -p:Nativo=1».
# Antes, con red: docker compose -f docker/docker-compose.yml run --rm build dotnet restore CalioPdf.sln
set -eu
cd "$(dirname "$0")/.."
. packaging/marca.sh
VERSION="${1:?falta la versión, por ejemplo 1.0.0}"
OUT=dist
STAGE="$OUT/instalador"
rm -rf "$OUT/win-x64" "$STAGE"
if [ -n "${NATIVA:-}" ]; then
  # Ya compilada a código máquina en un Windows (desde Linux no se puede): arranca en la cuarta parte y el instalador ocupa un tercio menos.
  test -f "$NATIVA/$APPID.exe" && test ! -e "$NATIVA/$APPID.dll" || { echo "ERROR: en $NATIVA no está la app a código máquina"; exit 1; }
  mkdir -p "$OUT/win-x64"; cp -r "$NATIVA/." "$OUT/win-x64/"
else
  dotnet publish src/CalioPdf.App -c Release -r win-x64 --no-restore -o "$OUT/win-x64" -p:Version="$VERSION" 2>&1 \
    | grep -E "error|->" || true
  test -f "$OUT/win-x64/$APPID.exe"
  # Las bibliotecas grandes de .NET que la app no usa (unos 3 MB menos de instalador).
  dotnet build tools/Cierre -c Release --no-restore -v q -nologo 2>&1 | grep -E " error " && exit 1
  dotnet tools/Cierre/bin/Release/net10.0/Cierre.dll "$OUT/win-x64" quitar | tail -1
fi
mkdir -p "$STAGE/app"
cp -r "$OUT/win-x64/." "$STAGE/app/"
# A código máquina no queda la lista de piezas al lado del programa: va aparte.
packaging/licencias.sh "$STAGE/app" win-x64 "${NATIVA:-$STAGE/app/$APPID}.deps.json"
cp src/CalioPdf.App/Assets/app.ico "$STAGE/app.ico"
# Toda ruta $INSTDIR\…\${EXE} del instalador tiene que existir en lo que se instala: NSIS no avisa si apunta a un sitio donde no está el programa.
RUTAS=$(grep -v '^ *;' packaging/instalador.nsi | grep -o '\$INSTDIR\\[^"'"'"' ]*\${EXE}' | sort -u)
test -n "$RUTAS" || { echo "ERROR: no encuentro las rutas del programa en instalador.nsi"; exit 1; }
for RUTA in $RUTAS; do
  RUTA=$(printf '%s' "$RUTA" | sed 's#^$INSTDIR\\##; s#\\#/#g; s#${EXE}#'"$APPID"'.exe#')
  test -f "$STAGE/$RUTA" || { echo "ERROR: el instalador apunta a $RUTA, que no se instala"; exit 1; }
done
# Para la Store no hace falta el instalador: sigue packaging/store/preparar.sh.
[ "${SIN_INSTALADOR:-}" != 1 ] || { echo "bien    $STAGE/app, sin hacer el instalador"; exit 0; }
SIZE_KB=$(du -sk "$STAGE/app" | cut -f1)
# Directory.Build.targets es lo que añade piezas propias, y no está en la copia pública: con él, la edición se apunta para que otra no se ponga encima sin avisar.
EDICION=""; [ ! -f Directory.Build.targets ] || [ -n "${NATIVA:-}" ] || EDICION=particular
makensis -V2 -DVERSION="$VERSION" -DAPPNAME="$APPNAME" -DAPPID="$APPID" -DAPPSITE="$APPSITE" -DSRC="$PWD/$STAGE" -DSIZE_KB="$SIZE_KB" -DEDICION="$EDICION" -DLADO="$PWD/packaging/instalador.bmp" \
  -DOUTFILE="$PWD/$OUT/$APPID-$VERSION-instalador.exe" packaging/instalador.nsi
ls -la "$OUT/$APPID-$VERSION-instalador.exe"
sha256sum "$OUT/$APPID-$VERSION-instalador.exe"
