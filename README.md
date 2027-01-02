<p align="center"><img src="docs/icono.svg" width="88" alt=""></p>
<h1 align="center">Calio PDF</h1>
<p align="center">Editor de PDF para Windows, Mac y Linux, gratis y de código abierto.<br>
Pinchas en una palabra, la cambias y sigue con la letra del original.</p>
<p align="center"><b><a href="https://github.com/yonaesp/CalioPDF/releases/latest">Descargar para Windows 10 y 11 (64 bits), Mac con chip de Apple o Linux</a></b> · <a href="https://caliopdf.com">caliopdf.com</a> · <a href="README.en.md">English</a></p>

![Calio PDF con un programa de cursos abierto: cada texto tiene un recuadro que se puede editar](docs/capturas/editar.png)

## Qué hace

- **Edita el texto** que ya está en la página con su misma fuente o, si falta, con la más parecida. También mueve, cambia y borra imágenes, recuadros y líneas, de uno en uno o varios a la vez.
- **Comenta**: resalta, subraya, dibuja, pone notas, sellos y marcas numeradas, y exporta los comentarios. Repite una marca en muchas páginas y guarda las tuyas en «Mis herramientas».
- **Tacha datos de verdad**: el texto se borra del fichero, no se tapa. Encuentra por su cuenta los DNI, IBAN, teléfonos, tarjetas y correos.
- **Formularios**: los rellena, los crea y reconoce las casillas de los que no las tenían. Las casillas comprueban lo que se escribe (un NIF, un IBAN, un número entre dos) y calculan con fórmulas. Rellena uno por cada fila de un CSV, y junta muchos rellenos en una hoja de cálculo. Y en un impreso sin casillas, marca cada cuadrito con un clic.
- **Firma** a mano o con un certificado digital instalado en Windows o en el Mac, o en un fichero `.p12` (PAdES), con sello de tiempo y validez a largo plazo. Comprueba las firmas de otros.
- **Reconoce el texto escaneado** (OCR) en 17 idiomas, sin enviar nada a ningún sitio.
- **Organiza páginas**: juntar, dividir, girar, extraer, numerar, recortar, varias por hoja, folleto y póster.
- **Convierte** a Word, Excel, PowerPoint, imágenes, HTML, EPUB, Markdown y PDF/A, y crea PDF desde imágenes (también las HEIC del iPhone), texto, documentos, planos de AutoCAD (`.dwg` y `.dxf`) y correos guardados (`.eml` y `.msg`), con sus adjuntos.
- **Mide planos** a su escala, con un imán que busca los extremos y los cruces. Cuenta elementos, agrupa las medidas por partidas con su precio y lo pasa todo a Excel.
- **Juegos de planos**: superpone dos revisiones en rojo y azul, nombra las páginas desde el cajetín y cambia las hojas revisadas sin perder las marcas.
- **Imprime** cada página en su papel (un plano A3, en A3), a tamaño real, en folleto o en póster, con vista previa de lo que va a salir.
- **Compara** dos PDF, **comprime**, **protege** con contraseña, comprueba la accesibilidad y quita datos ocultos.
- **Dos PDF a la vez**, con el desplazamiento unido, y ventana clara u oscura.
- **Se maneja como Acrobat**: los mismos atajos de teclado y una guía breve con un PDF de prácticas (F1, o [en la web](https://caliopdf.com/guia/)).
- **Muchos ficheros de golpe**: acciones encadenadas sobre muchos ficheros, desde la ventana, una carpeta vigilada, el menú del Explorador o la línea de órdenes.

![Todas las herramientas, por grupos y con buscador](docs/capturas/herramientas.png)

## Tus documentos no salen de tu ordenador

No hay cuenta, ni publicidad, ni estadísticas de uso. El programa solo se conecta para lo que se explica en la [política de privacidad](docs/privacidad.md): mirar una vez al día si hay una versión nueva (se puede apagar), firmar y comprobar firmas, bajar un idioma del OCR y guardar una página web como PDF.

## Instalar

### En Windows

1. Baja `CalioPDF-…-instalador.exe` de la [última versión](https://github.com/yonaesp/CalioPDF/releases/latest).
2. Ábrelo. Se instala solo para tu usuario y no pide permisos de administrador.

**Windows avisará de que no conoce el programa** («Windows protegió su PC»). Sale porque el instalador no lleva una firma digital de pago, no porque haya encontrado nada. Para seguir: *Más información* › *Ejecutar de todas formas*. Si quieres comprobar antes que el fichero es el que se publicó aquí, su huella SHA-256 está en la página de la versión:

```powershell
Get-FileHash .\CalioPDF-1.6.0-instalador.exe
```

### En un Mac

Hace falta un Mac con chip de Apple y macOS 14 o posterior.

1. Baja `CalioPDF-…-mac-arm64.dmg` de la [última versión](https://github.com/yonaesp/CalioPDF/releases/latest), ábrelo y arrastra Calio PDF a Aplicaciones.
2. Ábrelo. El Mac lo parará, porque no lleva firma de pago de Apple.
3. Ve a *Ajustes del Sistema* › *Privacidad y seguridad*, baja hasta «Seguridad» y pulsa *Abrir igualmente*. Solo hace falta una vez.

### En Linux

Hace falta un Linux de 64 bits (x64) con escritorio, de 2022 o posterior. Está probado en Ubuntu 22.04, 24.04 y 26.04, Debian 12 y 13, Fedora, openSUSE y Arch.

- **Ubuntu, Debian, Mint**: baja `CalioPDF-…-linux-x64.deb` de la [última versión](https://github.com/yonaesp/CalioPDF/releases/latest) y ábrelo, o instálalo desde el terminal:

  ```bash
  sudo apt install ./CalioPDF-1.6.0-linux-x64.deb
  ```

- **Las demás**: baja el `.AppImage`, dale permiso para ejecutarse y ábrelo. No hay que instalar nada.

  ```bash
  chmod +x CalioPDF-1.6.0-linux-x64.AppImage && ./CalioPDF-1.6.0-linux-x64.AppImage
  ```

Para firmar se usa el certificado en un fichero `.p12` o `.pfx`; el DNI electrónico no se puede usar todavía. Imprimir necesita `cups-client`; escanear, `sane-utils`; y leer en voz alta, `speech-dispatcher` o `espeak-ng`. Casi todos los escritorios los traen, y si falta uno el programa te dice cuál.

## Lo que conviene saber

- Es un programa nuevo. Guarda una copia de los documentos importantes antes de editarlos.
- La interfaz está en español, inglés, francés, alemán, italiano y portugués. Se elige sola según el idioma del equipo y se cambia en *Edición › Preferencias*.
- Si algo falla o echas algo de menos, *Ayuda › Sugerencias y fallos…* prepara un correo o un aviso en GitHub, y lo envías tú. También puedes escribir a soporte@caliopdf.com.
- Las firmas se han comprobado con herramientas libres (`pdfsig`, `qpdf`). Si Adobe Reader te da por no válida una firma hecha con tu certificado, [cuéntalo](https://github.com/yonaesp/CalioPDF/issues).
- Para pasar un Word, un Excel o un PowerPoint a PDF usa el Office o el LibreOffice que tengas instalado.
- La impresora virtual es solo de Windows, y el escáner, de Windows y Linux. La impresora pide permiso de administrador una vez, al ponerla. Lo impreso se abre en el programa o se guarda solo en una carpeta.
- Hace presupuestos, albaranes y recibos. No hace facturas: en España, para facturar hace falta un programa adaptado a Veri\*factu.

## Línea de órdenes

```
CalioPDF.exe --lista
CalioPDF.exe --ayuda comprimir
CalioPDF.exe --herramienta comprimir --salida C:\hechos *.pdf
```

Los originales no se tocan. Devuelve 0 si todo ha ido bien.

## Compilar

Está hecho con .NET 10 y Avalonia. Se compila en Linux o en Windows; el instalador se arma en un contenedor, sin tener Windows:

```sh
mkdir -p cache/nuget cache/dotnet-home
docker compose -f docker/docker-compose.yml build
docker compose -f docker/docker-compose.yml run --rm build dotnet restore CalioPdf.sln
docker compose -f docker/docker-compose.yml run --rm offline packaging/empaquetar.sh 1.6.0
```

Deja `dist/CalioPDF-1.6.0-instalador.exe`. Para compilar sin empaquetar: `scripts/compilar.sh`. Para probar la ventana en Linux, sin pantalla, con un guion que hace clics y saca capturas:

```sh
docker compose -f docker/docker-compose.yml run --rm offline scripts/probar-app.sh docs/ejemplo/guion.txt
```

| Carpeta | Qué hay |
|---|---|
| `src/CalioPdf.Core` | Todo lo que se hace con un PDF, sin ventana |
| `src/CalioPdf.App` | La aplicación |
| `tools` | Programas de prueba: pasan las funciones por una carpeta de PDF y miran que no se estropee nada |
| `native` | Tesseract ya compilado y tres idiomas |
| `packaging` | Instalador y licencias |

## Por qué se llama así

Se lee «Calío-pe-de-efe». Dentro está Calíope, la musa griega de la poesía épica, a la que se representa con una tablilla y un punzón para escribir.

## Licencia

Calio PDF es software libre con licencia [GPL-3.0](LICENSE), © 2026 yonaesp. Se ofrece sin ninguna garantía.

Existe gracias a [KillerPdf.Engine](https://github.com/SteveTheKiller/KillerPDF) (MPL-2.0), [PDFium](https://pdfium.googlesource.com/pdfium/), [Avalonia](https://avaloniaui.net), [Tesseract](https://github.com/tesseract-ocr/tesseract) y las demás piezas de [docs/licencias.md](docs/licencias.md). No tiene relación con Adobe ni con ningún otro fabricante.

Si te ahorra trabajo, puedes [invitar a un café](https://ko-fi.com/jonatanpn). No cambia nada: el programa es el mismo para todos.
