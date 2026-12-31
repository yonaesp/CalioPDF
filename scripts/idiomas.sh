#!/bin/sh
# Los textos de la app: scripts/idiomas.sh sacar|mirar|envolver …    (tools/Idiomas; dentro del contenedor, sin red)
cd "$(dirname "$0")/.." || exit 2
[ -f docker/.env ] && . docker/.env
command -v dotnet >/dev/null || exec ${CALIO_DOCKER:-docker} compose -f docker/docker-compose.yml run --rm offline scripts/idiomas.sh "$@"
P=tools/Idiomas/bin/Release/net10.0/Idiomas.dll
[ -f $P ] && [ -z "$(find tools/Idiomas -maxdepth 1 -newer $P)" ] || dotnet build tools/Idiomas/Idiomas.csproj -c Release -v q -nologo -p:NuGetAudit=false 2>&1 | grep -E "error " | sort -u
O=$1; shift; exec dotnet $P "$O" /workspace "$@"
