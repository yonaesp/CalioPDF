#!/bin/sh
# Compila la solución y enseña solo los errores (tiene que decir «0 Error(s)»). Fuera del contenedor, entra solo en él. Uso: scripts/compilar.sh [proyecto]
cd "$(dirname "$0")/.." || exit 2
[ -f docker/.env ] && . docker/.env
command -v dotnet >/dev/null || exec ${CALIO_DOCKER:-docker} compose -f docker/docker-compose.yml run --rm offline scripts/compilar.sh "$@"
# Un NumericUpDown a secas lee «7.25» como 725 en español: siempre NumberBox (2-ene-2027).
grep -srnE 'new NumericUpDown|NumericUpDown [A-Za-z]+\(.*=> new' src privado --include=*.cs | grep -v 'Views/NumberBox.cs' | sed 's/^/error de la casa (usa NumberBox): /' | cut -c1-200 | grep . && exit 1
dotnet build "${1:-CalioPdf.sln}" -c Release -v q -nologo -p:NuGetAudit=false 2>&1 | grep -E "error |Error\(s\)" | sort -u | sed 's|/workspace/src/||;s| \[/workspace.*||' | head -40
