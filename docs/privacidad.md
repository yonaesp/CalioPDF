# Política de privacidad de Calio PDF

Última revisión: 31 de diciembre de 2026 · [English](privacy.md)

**Calio PDF no recoge ningún dato tuyo.** No hay cuenta, ni publicidad, ni estadísticas de uso, ni avisos automáticos de errores. Quien lo hace no recibe nada de lo que haces con el programa.

## Tus documentos

Se abren, se cambian y se guardan en tu ordenador. No se envían a ningún servidor, tampoco para reconocer texto (OCR).

## Lo que se guarda en tu ordenador

En la carpeta `%LOCALAPPDATA%\CalioPDF` (en un Mac, `~/Library/Application Support/CalioPDF`; en Linux, `~/.local/share/CalioPDF`), solo para que el programa funcione:

- tus ajustes, los últimos valores de cada herramienta (por ejemplo, tu nombre y tu dirección si haces un presupuesto) y la lista de documentos recientes;
- lo que escribes en los formularios (nombre, dirección, NIF…), para ofrecértelo en el siguiente. Nunca contraseñas, cuentas ni tarjetas. Se apaga en Edición › Preferencias, y al apagarlo se borra;
- por qué página, con qué tamaño y con qué escala dejaste cada documento reciente, y el nombre que quieras poner en tus comentarios;
- las firmas manuscritas que guardes y las fuentes e idiomas que añadas;
- una copia de los cambios sin guardar, para recuperarlos si el programa se cierra de golpe;
- `errores.log`, con los fallos. No se envía nunca solo (mira «Sugerencias y fallos»).

Si pones la impresora virtual, lo que imprimas en ella pasa por `%PROGRAMDATA%\CalioPDF` hasta que el programa lo abre.

Al desinstalar no se borran estas carpetas. Puedes borrarlas tú cuando quieras.

## Si lo instalas desde la Microsoft Store

- Lo anterior se guarda en la carpeta que Windows reserva para el programa, dentro de `%LOCALAPPDATA%\Packages`, y Windows la borra al desinstalarlo. Esa versión no tiene impresora virtual.
- Microsoft enseña a quien publica un programa estadísticas de instalaciones y los informes de fallos que recoge Windows, sin decir quién eres. Los recoge Windows, no Calio PDF: se limitan en Configuración › Privacidad y seguridad › Diagnósticos y comentarios. Se aplica la [declaración de privacidad de Microsoft](https://privacy.microsoft.com/es-es/privacystatement).

## Cuándo se conecta a internet

Una vez al día, para mirar si hay una versión nueva, y cuando pides algo que lo necesita. Como en cualquier conexión, el servidor de destino ve tu dirección IP.

| Cuándo | Con quién | Qué se envía |
|---|---|---|
| Una vez al día, con el programa abierto. Se apaga en Ayuda › Avisar de las versiones nuevas. La versión de la Microsoft Store no lo hace: la actualiza Windows | GitHub | La petición de cuál es la última versión, con el nombre y la versión del programa. Ni tus documentos ni nada que te identifique |
| Pulsas «Actualizar» | GitHub | La petición del instalador nuevo |
| Firmas con sello de tiempo | La autoridad que elijas: ACCV, DigiCert, Sectigo o GlobalSign | Una huella de la firma. De ella no se puede sacar el documento |
| Firmas con validez a largo plazo, o miras las firmas de un PDF | Quien emitió los certificados | La petición de su lista de certificados anulados o el número del certificado |
| Reconoces texto en un idioma que no viene incluido | GitHub | La petición de ese idioma. El documento, no |
| Guardas una página web como PDF | Esa página, con el Edge o el Chrome que tengas | Lo mismo que si la visitaras con el navegador |
| Pulsas un enlace | La página del enlace, en tu navegador | Lo mismo que si la visitaras |

«Enviar por correo» abre tu programa de correo con el PDF adjunto. Lo envías tú.

## Sugerencias y fallos

Nada se manda solo. «Ayuda › Sugerencias y fallos…» te enseña un informe y abre tu programa de correo, o GitHub, con él ya escrito: lo completas y lo envías tú, o no. Lleva la versión del programa, la de tu sistema y, si algo ha fallado esa semana, la fecha, el tipo de error y las funciones del programa por las que pasó. No lleva tus documentos, sus nombres ni sus carpetas.

Si escribes a soporte@caliopdf.com, Cloudflare reenvía el correo al buzón de quien hace el programa, en Gmail. Tu dirección y lo que cuentes se usan solo para contestarte y arreglar el fallo; puedes pedir que se borren. Lo que escribas en GitHub es público.

## La página web y las descargas

[caliopdf.com](https://caliopdf.com) no pone cookies ni lleva analítica. El tráfico pasa por Cloudflare. El programa se descarga de GitHub, que tiene su propia [política de privacidad](https://docs.github.com/es/site-policy/privacy-policies/github-general-privacy-statement).

## Preguntas y cambios

Las preguntas, a soporte@caliopdf.com o en [GitHub](https://github.com/yonaesp/CalioPDF/issues) (es un sitio público: no pongas datos personales). Si esta política cambia, el cambio quedará en el historial de este fichero.
