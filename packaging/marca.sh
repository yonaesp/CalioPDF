# El nombre del programa, leído de su único sitio. Se carga desde la raíz del proyecto: . packaging/marca.sh
marca() { sed -n "s/.*const string $1 = \"\(.*\)\";.*/\1/p" src/CalioPdf.Core/Brand.cs; }
APPNAME=$(marca Name); APPID=$(marca Id); APPSITE=$(marca Site); APPSOURCE=$(marca Source)
[ -n "$APPNAME" ] && [ -n "$APPID" ] && [ -n "$APPSITE" ] && [ -n "$APPSOURCE" ] || { echo "ERROR: no encuentro el nombre en Brand.cs" >&2; exit 1; }
export APPNAME APPID APPSITE APPSOURCE
