# Licencias de lo que entra en la app

| Pieza | Versión | Licencia | Para qué |
|---|---|---|---|
| KillerPdf.Engine | 2.0.1 | MPL-2.0 (nuspec y `engine/LICENSE` del repo) | Motor: leer, editar texto, guardar. Sin modificar |
| OpenJPEG (`openjp2.dll`, viene con KillerPdf.Engine) | 2.5.4 | BSD-2 (`third_party/OpenJPEG` del repo; el texto va en `KillerPdf.Engine-terceros.txt`) | Imágenes JPEG 2000 dentro del motor |
| Microsoft.ML.OnnxRuntime (solo la parte .NET) | 1.32.0 | MIT | La pide el motor para su OCR, que no se usa: su parte nativa no se instala |
| PDFium (bblanchon.PDFium.Win32 / .Linux / .macOS) | 162.0.8230 | BSD-3 y Apache-2.0 (PDFium); MIT (pdfium-binaries) | Dibujar las páginas |
| Avalonia (+ Desktop, Themes.Fluent; en Mac, Avalonia.Native) | 12.2.2 | MIT | Interfaz |
| SkiaSharp / HarfBuzzSharp | 3.119.4 / 8.3.1.3 | MIT | Dibujo y texto de la interfaz (los trae Avalonia); SkiaSharp, además, imágenes en el núcleo |
| ANGLE (Avalonia.Angle.Windows.Natives) | 2.1.27548 | BSD | OpenGL sobre DirectX en Windows |
| .NET 10 (autocontenido) | 10.0.16 | MIT | Entorno de ejecución |
| Markdig | 1.8.0 | BSD-2-Clause (nuspec) | Crear PDF desde Markdown |
| BitMiracle.LibTiff.NET | 2.4.660 | BSD-3-Clause (`license.txt` del repo) | Leer TIFF de varias páginas |
| ZXing.Net | 0.16.11 | Apache-2.0 (nuspec) | Códigos QR y de barras |
| MimeKitLite | 4.18.1 | MIT (nuspec) | Leer correos `.eml`. Los `.msg` los lee código nuestro (`Creation/OutlookMail.cs`), hecho con la norma pública de Microsoft (MS-CFB, MS-OXMSG, MS-OXRTFEX) |
| ACadSharp | 3.8.67 | MIT (`LICENSE` del repo y nuspec, 31-dic-2026) | Leer planos DWG y DXF. Lo dibuja código nuestro (`Creation/Cad`). Sin dependencias |
| Tesseract | 5.5.6 | Apache-2.0 | Reconocer texto. Compilado por nosotros en `caliopdf-ocr.dll` (`scripts/compilar-ocr.sh`) |
| Leptonica | 1.87.0 | BSD-2-Clause (`leptonica-license.txt`) | Imágenes para el OCR, dentro de la misma DLL |
| tessdata_fast (español, valenciano y catalán, e inglés; los demás idiomas se bajan al pedirlos) | 4.1.0 | Apache-2.0 | Modelos del OCR |
| Biblioteca de GCC y MinGW-w64 (enlazada en la DLL del OCR) | la de Debian trixie | GPL-3 con excepción de enlace (GCC Runtime Library Exception); MinGW-w64, ZPL y dominio público | Lo que necesita la DLL para funcionar. La excepción permite usarla en programas con cualquier licencia |
| Fuentes Liberation | dentro del motor | SIL OFL 1.1 | Último recurso al editar |
| System.Drawing.Common y Microsoft.Win32.SystemEvents | 10.0.16 | MIT | Imprimir en Windows |
| NSIS | 3.09 | zlib/libpng | Solo herramienta: arma el instalador; no va dentro de la app |

**Solo para probar, no entran en la app**: veraPDF 1.30.4 (GPL/MPL), Mustang 2.27.0 (Apache-2.0), Wine 10 (LGPL), LibreOffice (MPL), poppler y qpdf.

Los textos de cada licencia los junta `packaging/licencias.sh` en la carpeta `licencias` de la instalación. Al subir una
versión se vuelve a mirar la licencia en su nuspec o en su repo.
