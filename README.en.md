<p align="center"><img src="docs/icono.svg" width="88" alt=""></p>
<h1 align="center">Calio PDF</h1>
<p align="center">A free, open source PDF editor for Windows, Mac and Linux.<br>
Click a word, change it, and it keeps the original typeface.</p>
<p align="center"><b><a href="https://github.com/yonaesp/CalioPDF/releases/latest">Download for Windows 10 and 11 (64-bit), Macs with Apple silicon or Linux</a></b> · <a href="https://caliopdf.com/en/">caliopdf.com</a> · <a href="README.md">Español</a></p>

![Calio PDF with a course programme open: every piece of text has a box you can edit](docs/capturas/editar.png)

In English, Spanish, French, German, Italian and Portuguese. It follows the language of your computer, and you can change it in *Edit › Preferences*.

## What it does

- **Edits the text** already on the page with its own font or, if that is missing, the closest match. It also moves, replaces and deletes images, boxes and lines, one by one or several at once.
- **Comments**: highlight, underline, draw, add notes, stamps and numbered markers, and export the comments. Repeat a markup on many pages and keep your own in “My tools”.
- **Redacts for real**: the text is removed from the file, not covered. It finds Spanish ID numbers, IBANs, phone numbers, cards and email addresses for you.
- **Forms**: fill them in, create them, and detect the fields of forms that had none. Fields check what is typed (an IBAN, an email address, a number between two) and calculate with formulas. Fill one per row of a CSV file, and collect many filled forms into one spreadsheet. On a printed form without fields, tick each box with one click.
- **Signs** by hand or with a digital certificate installed in Windows or on your Mac, or in a `.p12` file (PAdES), with a timestamp and long-term validation. It also checks other people's signatures.
- **Recognizes scanned text** (OCR) in 17 languages, without sending anything anywhere.
- **Organises pages**: merge, split, rotate, extract, number, crop, several per sheet, booklet and poster.
- **Converts** to Word, Excel, PowerPoint, images, HTML, EPUB, Markdown and PDF/A, and creates PDFs from images (iPhone HEIC photos too), text, documents, AutoCAD drawings (`.dwg` and `.dxf`) and saved emails (`.eml` and `.msg`) with their attachments.
- **Measures drawings** to scale, snapping to line ends and crossings. Count items, group measurements by item with their price, and export everything to Excel.
- **Drawing sets**: overlay two revisions in red and blue, name pages from their title block and replace revised sheets without losing your markups.
- **Prints** each page on its own paper size (an A3 drawing on A3), at actual size, as a booklet or as a poster, with a preview of what will come out.
- **Compares** two PDFs, **compresses**, **protects** with a password, checks accessibility and removes hidden data.
- **Two PDFs side by side**, with linked scrolling, and a light or dark window.
- **Feels like Acrobat**: the same keyboard shortcuts and a short guide with a practice PDF (F1, or [on the web](https://caliopdf.com/en/guide/)).
- **Works in bulk**: chained actions on many files, from the window, a watched folder, the Explorer menu or the command line.

![All the tools, grouped and searchable](docs/capturas/herramientas.png)

## Your documents stay on your computer

No account, no ads, no usage statistics. The program only goes online for what the [privacy policy](docs/privacy.md) explains: checking once a day for a new version (you can turn it off), signing and checking signatures, downloading an OCR language, and saving a web page as a PDF.

## Install

### On Windows

1. Download `CalioPDF-…-instalador.exe` from the [latest release](https://github.com/yonaesp/CalioPDF/releases/latest).
2. Open it. It installs for your user only and does not ask for administrator rights.

**Windows will say it does not recognise the program** ("Windows protected your PC"). That is because the installer has no paid code-signing certificate, not because it found anything. To continue: *More info* › *Run anyway*. To check first that the file is the one published here, its SHA-256 hash is on the release page:

```powershell
Get-FileHash .\CalioPDF-1.6.0-instalador.exe
```

### On a Mac

You need a Mac with Apple silicon and macOS 14 or later.

1. Download `CalioPDF-…-mac-arm64.dmg` from the [latest release](https://github.com/yonaesp/CalioPDF/releases/latest), open it and drag Calio PDF to Applications.
2. Open it. macOS will stop it, because it has no paid Apple signature.
3. Go to *System Settings* › *Privacy & Security*, scroll down to “Security” and click *Open Anyway*. You only need to do this once.

### On Linux

You need 64-bit Linux (x64) with a desktop, from 2022 or later. It is tested on Ubuntu 22.04, 24.04 and 26.04, Debian 12 and 13, Fedora, openSUSE and Arch.

- **Ubuntu, Debian, Mint**: download `CalioPDF-…-linux-x64.deb` from the [latest release](https://github.com/yonaesp/CalioPDF/releases/latest) and open it, or install it from the terminal:

  ```bash
  sudo apt install ./CalioPDF-1.6.0-linux-x64.deb
  ```

- **Others**: download the `.AppImage`, allow it to run and open it. There is nothing to install.

  ```bash
  chmod +x CalioPDF-1.6.0-linux-x64.AppImage && ./CalioPDF-1.6.0-linux-x64.AppImage
  ```

To sign, use your certificate as a `.p12` or `.pfx` file; smart cards are not supported yet. Printing needs `cups-client`; scanning, `sane-utils`; and reading aloud, `speech-dispatcher` or `espeak-ng`. Most desktops include them, and if one is missing the program tells you which.

## Good to know

- This is a new program. Keep a copy of important documents before editing them.
- If something breaks or you miss something, *Help › Suggestions and problems…* prepares an email or a GitHub issue for you to send. You can also write to soporte@caliopdf.com.
- Signatures have been checked with free tools (`pdfsig`, `qpdf`). If Adobe Reader rejects a signature made with your certificate, [please report it](https://github.com/yonaesp/CalioPDF/issues).
- Turning Word, Excel or PowerPoint files into PDF uses the Office or LibreOffice you have installed.
- The virtual printer is Windows only. The scanner works on Windows and Linux. The printer asks for administrator rights once, when you add it.
- It makes quotes, delivery notes and receipts. It does not make invoices: in Spain, invoicing needs a program certified for Veri\*factu.

## Build

It is written with .NET 10 and Avalonia. It builds on Linux or Windows; the installer is made in a container, with no Windows needed:

```sh
mkdir -p cache/nuget cache/dotnet-home
docker compose -f docker/docker-compose.yml build
docker compose -f docker/docker-compose.yml run --rm build dotnet restore CalioPdf.sln
docker compose -f docker/docker-compose.yml run --rm offline packaging/empaquetar.sh 1.6.0
```

The result is `dist/CalioPDF-1.6.0-instalador.exe`. Code comments are in Spanish.

## The name

Calio comes from Calliope, the Greek muse of epic poetry, usually shown with a writing tablet and a stylus. In Spanish, "Calio PDF" read aloud contains her name: *Calío-pe-de-efe*.

## Licence

Calio PDF is free software under the [GPL-3.0](LICENSE), © 2026 yonaesp. It comes with no warranty.

It exists thanks to [KillerPdf.Engine](https://github.com/SteveTheKiller/KillerPDF) (MPL-2.0), [PDFium](https://pdfium.googlesource.com/pdfium/), [Avalonia](https://avaloniaui.net), [Tesseract](https://github.com/tesseract-ocr/tesseract) and the other components in [docs/licencias.md](docs/licencias.md). It is not related to Adobe or any other vendor.

If it saves you work, you can [buy me a coffee](https://ko-fi.com/jonatanpn). It changes nothing: the program is the same for everyone.
