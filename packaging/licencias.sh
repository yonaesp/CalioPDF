#!/bin/sh
# Junta los textos de licencia de cada pieza que va dentro de la app en <destino>/licencias.
# Uso: packaging/licencias.sh <destino>   (lo llama packaging/empaquetar.sh dentro del contenedor)
set -eu
cd "$(dirname "$0")/.."
DEST="$1/licencias"
N=/nuget
mkdir -p "$DEST"
cp LICENSE "$DEST/$APPID-GPL-3.0.txt"
cp packaging/textos/*.txt "$DEST/"
# Las que vienen dentro de su paquete se copian de él, para que sean siempre las de la versión que se instala.
v() { sed -n "s/.*Include=\"$1\" Version=\"\([^\"]*\)\".*/\1/p" Directory.Packages.props; }
SKIA=$(v SkiaSharp); MOTOR=$(v KillerPdf.Engine); DRAWING=$(v System.Drawing.Common); ONNX=$(v Microsoft.ML.OnnxRuntime); PDFIUM=$(v bblanchon.PDFium.Win32); AVALONIA=$(v Avalonia)
uno() { set -- "$@"; [ $# -eq 1 ] && [ -f "$1" ] || { echo "ERROR: no sé cuál de estos es el que se instala: $*" >&2; exit 1; }; echo "$1"; }
# Las que no están fijadas a mano: se mira en lo publicado qué versión ha entrado.
d() { sed -n "s#.*\"$1/\([0-9][^\"]*\)\": {.*#\1#pI" "$DEST/../$APPID.deps.json" | sort -u; }
HARF=$(d HarfBuzzSharp); NET=$(d runtimepack.Microsoft.NETCore.App.Runtime.win-x64)
cp "$N/killerpdf.engine/$MOTOR/THIRD-PARTY-NOTICES.txt" "$DEST/KillerPdf.Engine-terceros.txt"
cp "$N/skiasharp/$SKIA/LICENSE.txt" "$DEST/SkiaSharp-MIT.txt"
cp "$N/skiasharp.nativeassets.win32/$SKIA/THIRD-PARTY-NOTICES.txt" "$DEST/SkiaSharp-terceros.txt"
cp "$N/harfbuzzsharp/$HARF/LICENSE.txt" "$DEST/HarfBuzzSharp-MIT.txt"
cp "$N/harfbuzzsharp.nativeassets.win32/$HARF/THIRD-PARTY-NOTICES.txt" "$DEST/HarfBuzzSharp-terceros.txt"
cp "$(uno "$N"/avalonia.angle.windows.natives/*/LICENSE)" "$DEST/ANGLE-BSD.txt"
cp "$N/microsoft.netcore.app.runtime.win-x64/$NET/LICENSE.TXT" "$DEST/dotnet-MIT.txt"
cp "$N/microsoft.netcore.app.runtime.win-x64/$NET/THIRD-PARTY-NOTICES.TXT" "$DEST/dotnet-terceros.txt"
cp "$N/system.drawing.common/$DRAWING/LICENSE.TXT" "$DEST/System.Drawing.Common-MIT.txt"
cp "$N/system.drawing.common/$DRAWING/THIRD-PARTY-NOTICES.TXT" "$DEST/System.Drawing.Common-terceros.txt"
cp "$N/microsoft.ml.onnxruntime.managed/$ONNX/LICENSE.txt" "$DEST/OnnxRuntime-MIT.txt"
cat > "$DEST/LEEME.txt" <<TXT
$APPNAME es un programa libre con licencia GPL-3.0 ($APPID-GPL-3.0.txt). Su código fuente: $APPSOURCE

Usa estas piezas de terceros, cada una con su licencia (los ficheros de esta carpeta):

- KillerPdf.Engine $MOTOR (MPL-2.0): motor de edición. Código fuente:
  https://github.com/SteveTheKiller/KillerPDF/tree/c5ce01ee7f70c359ef527652435b54f48b5179b0/engine — no se ha modificado.
- PDFium $PDFIUM (BSD-3 y Apache-2.0), compilado por bblanchon/pdfium-binaries (MIT): dibujo de las páginas.
- Tesseract 5.5.6 (Apache-2.0) con Leptonica 1.87.0 (BSD-2) y los idiomas de tessdata_fast 4.1.0 (Apache-2.0): reconocer texto.
  Se compila con scripts/compilar-ocr.sh; a Tesseract se le añade docker/ocr/puente.cpp.
- Avalonia $AVALONIA (MIT), SkiaSharp $SKIA y HarfBuzzSharp $HARF (MIT), ANGLE (BSD): la interfaz y las imágenes.
- .NET $NET (MIT): el entorno de ejecución. System.Drawing.Common $DRAWING (MIT): imprimir. OnnxRuntime $ONNX (MIT), solo su parte .NET.
- Markdig $(v Markdig) (BSD-2): Markdown. LibTiff.NET $(v BitMiracle.LibTiff.NET) (BSD-3): TIFF. ZXing.Net $(v ZXing.Net) (Apache-2.0): códigos QR y de barras.
- Fuentes Liberation (SIL OFL 1.1), dentro del motor: fuente de último recurso.
TXT
