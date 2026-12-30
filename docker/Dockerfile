# Imagen de compilación de Calio PDF.
#
# .NET 10 SDK (Ubuntu 24.04) más lo que hace falta para:
#  - arrancar la app Avalonia en Xvfb y sacar capturas (X11, fontconfig, xvfb, xdotool, imagemagick);
#  - fuentes libres con las métricas de las de Office (Liberation = Arial/Times/Courier,
#    Carlito = Calibri, Caladea = Cambria), para probar la sustitución de fuentes;
#  - comprobar los PDF que salen (qpdf; poppler-utils solo como herramienta: pdffonts, pdftoppm);
#  - armar el instalador de Windows desde Linux (nsis: makensis);
#  - compilar a código máquina para Linux (clang, zlib1g-dev), que es lo que pasa las pruebas antes de publicar.
# Nada de esto va dentro de la app.
FROM mcr.microsoft.com/dotnet/sdk:10.0-noble

# apt-get upgrade en el mismo RUN: sin él, recompilar no trae los parches de Ubuntu que la base de Microsoft aún no lleva.
RUN apt-get update -qq && \
    DEBIAN_FRONTEND=noninteractive apt-get upgrade -y -qq && \
    DEBIAN_FRONTEND=noninteractive apt-get install -y -qq --no-install-recommends \
        libx11-6 libice6 libsm6 libxrandr2 libxi6 libxcursor1 libxext6 libxrender1 \
        libfontconfig1 libgl1 \
        xvfb xauth x11-utils xdotool imagemagick \
        fonts-dejavu-core fonts-liberation2 fonts-crosextra-carlito fonts-crosextra-caladea \
        qpdf poppler-utils nsis python3 clang zlib1g-dev && \
    rm -rf /var/lib/apt/lists/* && \
    # Una herramienta del SDK que no se usa y que trae una biblioteca con un aviso de seguridad (Microsoft.Bcl.Cryptography 10.0.2).
    rm -rf /usr/share/dotnet/sdk/*/DotnetTools/dotnet-user-jwts

ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1 \
    DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 \
    NUGET_PACKAGES=/nuget
USER 1000
WORKDIR /workspace
