# Política de privacidad de Calio PDF

Última revisión: 27 de diciembre de 2026 · [English](privacy.md)

**Calio PDF no recoge ningún dato tuyo.** No hay cuenta, ni publicidad, ni estadísticas de uso, ni avisos automáticos de errores. Quien lo hace no recibe nada de lo que haces con el programa.

## Tus documentos

Se abren, se cambian y se guardan en tu ordenador. No se envían a ningún servidor, tampoco para reconocer texto (OCR).

## Lo que se guarda en tu ordenador

En la carpeta `%LOCALAPPDATA%\CalioPDF`, solo para que el programa funcione:

- tus ajustes, los últimos valores de cada herramienta (por ejemplo, tu nombre y tu dirección si haces un presupuesto) y la lista de documentos recientes;
- las firmas manuscritas que guardes y las fuentes e idiomas que añadas;
- una copia de los cambios sin guardar, para recuperarlos si el programa se cierra de golpe;
- `errores.log`, con los fallos. No se envía: tú decides si lo compartes.

Si pones la impresora virtual, lo que imprimas en ella pasa por `%PROGRAMDATA%\CalioPDF` hasta que el programa lo abre.

Al desinstalar no se borran estas carpetas. Puedes borrarlas tú cuando quieras.

## Cuándo se conecta a internet

Solo cuando pides algo que lo necesita. Como en cualquier conexión, el servidor de destino ve tu dirección IP.

| Cuándo | Con quién | Qué se envía |
|---|---|---|
| Firmas con sello de tiempo | La autoridad que elijas: ACCV, DigiCert, Sectigo o GlobalSign | Una huella de la firma. De ella no se puede sacar el documento |
| Firmas con validez a largo plazo, o miras las firmas de un PDF | Quien emitió los certificados | La petición de su lista de certificados anulados o el número del certificado |
| Reconoces texto en un idioma que no viene incluido | GitHub | La petición de ese idioma. El documento, no |
| Guardas una página web como PDF | Esa página, con el Edge o el Chrome que tengas | Lo mismo que si la visitaras con el navegador |
| Pulsas un enlace | La página del enlace, en tu navegador | Lo mismo que si la visitaras |

«Enviar por correo» abre tu programa de correo con el PDF adjunto. Lo envías tú.

## La página web y las descargas

[caliopdf.com](https://caliopdf.com) no pone cookies ni lleva analítica. El tráfico pasa por Cloudflare. El programa se descarga de GitHub, que tiene su propia [política de privacidad](https://docs.github.com/es/site-policy/privacy-policies/github-general-privacy-statement).

## Preguntas y cambios

Las preguntas, en [GitHub](https://github.com/yonaesp/CalioPDF/issues) (es un sitio público: no pongas datos personales). Si esta política cambia, el cambio quedará en el historial de este fichero.
