#!/bin/sh
# Pasa «qpdf --check» a todos los PDF de una carpeta, dos a la vez, y escribe solo los que dan error (rc 3 son avisos y vale). Se ejecuta DENTRO del contenedor.
# Uso: scripts/qpdf-todos.sh <carpeta>    Al final dice cuántos ha mirado: si son 0, falla.
cd "$1" || exit 2
N=$(find . -maxdepth 1 -name '*.pdf' | wc -l)
[ "$N" -gt 0 ] || { echo "  QPDF  no hay ningún PDF en $1"; exit 1; }
find . -maxdepth 1 -name '*.pdf' -print0 | sort -z | xargs -0 -P 2 -n 1 sh -c '
  f=${1#./}; case "$f" in *--proteger.pdf) c="--password=prueba";; *) c="";; esac
  S=$(qpdf $c --check "$f" 2>&1); R=$?
  [ $R -eq 0 ] || [ $R -eq 3 ] || printf "  QPDF  %s\n%s\n" "$f" "$(printf "%s\n" "$S" | grep -v "^checking\|^PDF Version" | head -2)"' sh
echo "mirados $N"
