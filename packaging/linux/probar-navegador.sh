#!/bin/bash
# Qué hace cada navegador del equipo al pasar un HTML a PDF con las mismas opciones que la app (Programs.Page): cuánto tarda y qué dice. Solo informa: nunca falla.
set -uo pipefail
T=$(mktemp -d); printf '<!DOCTYPE html><html><body><h1>Hola</h1><p>Un correo de prueba</p></body></html>' > "$T/a.html"
for B in /usr/bin/chromium /usr/bin/google-chrome /usr/bin/microsoft-edge /usr/bin/brave-browser; do
  [ -e "$B" ] || { echo "nota    navegador: no está $B"; continue; }
  echo "nota    navegador: $B → $(readlink -f "$B") · $(timeout 20 "$B" --version 2> /dev/null | head -1)"
  for V in "" "--disable-dev-shm-usage" "--no-sandbox"; do
    P=$T/perfil$RANDOM; mkdir -p "$P/Default"; rm -f "$T/a.pdf"; echo '{"profile":{"default_content_setting_values":{"javascript":2}}}' > "$P/Default/Preferences"; I=$(date +%s%N)
    # shellcheck disable=SC2086
    timeout 60 "$B" --headless=new --disable-gpu --no-first-run --disable-extensions "--user-data-dir=$P" --no-pdf-header-footer --virtual-time-budget=10000 "--print-to-pdf=$T/a.pdf" "--host-resolver-rules=MAP * ~NOTFOUND" --disable-background-networking $V "file://$T/a.html" > "$T/sale" 2>&1 < /dev/null; R=$?
    echo "nota    navegador: ${V:-como la app}: rc $R en $((($(date +%s%N) - I) / 1000000)) ms, PDF de $(stat -c %s "$T/a.pdf" 2> /dev/null || echo 0) bytes"
    grep -v '^$' "$T/sale" | tail -6 | cut -c1-240 | sed 's/^/nota      /'
  done
done
exit 0
