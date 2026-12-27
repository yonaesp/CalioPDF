# Compila el reconocedor de texto (Tesseract 5.5.6 con Leptonica 1.87.0) para Windows y para Linux, sin nada que instalar en el PC de quien la usa:
# una sola biblioteca, con todo dentro. Se usa solo al subir de versión; el resultado queda en native/ocr/. Se construye con scripts/compilar-ocr.sh.
FROM docker.io/library/debian:trixie-slim
RUN apt-get update -qq && DEBIAN_FRONTEND=noninteractive apt-get upgrade -y -qq && \
    DEBIAN_FRONTEND=noninteractive apt-get install -y -qq --no-install-recommends \
        g++ g++-mingw-w64-x86-64-posix binutils-mingw-w64-x86-64 cmake ninja-build pkg-config && \
    rm -rf /var/lib/apt/lists/*
