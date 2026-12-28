; Instalador (NSIS, se compila en Linux con makensis: packaging/empaquetar.sh, que le pasa el nombre y la versión).
; Instala por usuario, sin pedir permisos de administrador, en %LOCALAPPDATA%\Programs.
; Se añade a «Abrir con» de los PDF sin quitarle el sitio al programa que ya los abre.
Unicode true
SetCompressor /SOLID lzma
SetCompressorDictSize 64
; Un fichero a medio bajar o dañado no se instala.
CRCCheck on
ManifestDPIAware true

!define EXE "${APPID}.exe"
!define UNINST_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APPID}"
!define PROGID "${APPID}.Documento"

Name "${APPNAME}"
OutFile "${OUTFILE}"
InstallDir "$LOCALAPPDATA\Programs\${APPID}"
InstallDirRegKey HKCU "Software\${APPID}" "InstallDir"
RequestExecutionLevel user
BrandingText "${APPNAME} ${VERSION}"
VIProductVersion "${VERSION}.0"
VIAddVersionKey /LANG=1034 "ProductName" "${APPNAME}"
VIAddVersionKey /LANG=1034 "FileDescription" "Instalador de ${APPNAME}"
VIAddVersionKey /LANG=1034 "FileVersion" "${VERSION}"
VIAddVersionKey /LANG=1034 "ProductVersion" "${VERSION}"
VIAddVersionKey /LANG=1034 "LegalCopyright" "© 2026 yonaesp. GPL-3.0"

!include "MUI2.nsh"
!include "FileFunc.nsh"
!define MUI_ICON "${SRC}/app.ico"
!define MUI_UNICON "${SRC}/app.ico"
!define MUI_ABORTWARNING
; El programa va en la subcarpeta app (empaquetar.sh comprueba que esta ruta existe).
!define MUI_FINISHPAGE_RUN "$INSTDIR\app\${EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "Abrir ${APPNAME} ahora"
; Con /ACTUALIZAR (lo pone la app al actualizarse) no pregunta nada: enseña cómo avanza, se cierra y vuelve a abrir el programa.
!define MUI_PAGE_CUSTOMFUNCTION_PRE SaltarSiActualiza
!define MUI_PAGE_CUSTOMFUNCTION_LEAVE CarpetaPropia
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!define MUI_PAGE_CUSTOMFUNCTION_PRE SaltarSiActualiza
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "Spanish"

Var Actualiza

Function .onInit
  StrCpy $Actualiza 0
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/ACTUALIZAR" $1
  IfErrors +2
  StrCpy $Actualiza 1
FunctionEnd

; La carpeta «app» se vacía al instalar y al desinstalar: si la que se ha elegido ya tiene una que no es nuestra, el programa va en una subcarpeta suya.
Function CarpetaPropia
  IfFileExists "$INSTDIR\app\*.*" 0 propia
  IfFileExists "$INSTDIR\app\${EXE}" propia 0
  StrCpy $INSTDIR "$INSTDIR\${APPID}"
  IfFileExists "$INSTDIR\app\*.*" 0 propia
  IfFileExists "$INSTDIR\app\${EXE}" propia 0
  MessageBox MB_OK|MB_ICONEXCLAMATION "En esa carpeta ya hay otras cosas. Elige otra para ${APPNAME}." /SD IDOK
  SetErrorLevel 2
  Abort
  propia:
FunctionEnd

Function SaltarSiActualiza
  StrCmp $Actualiza 1 0 +2
  Abort
FunctionEnd

Function .onInstSuccess
  StrCmp $Actualiza 1 0 +2
  Exec '"$INSTDIR\app\${EXE}"'
FunctionEnd

; Con el programa abierto no se puede sustituir: se borraría la mitad. Windows no deja escribir en un .exe en marcha, y así se sabe.
Function EsperarCierre
  StrCpy $1 0
  otra:
  IfFileExists "$INSTDIR\app\${EXE}" 0 libre
  ClearErrors
  FileOpen $0 "$INSTDIR\app\${EXE}" a
  IfErrors ocupado
  FileClose $0
  Goto libre
  ocupado:
  IntOp $1 $1 + 1
  ; Al actualizarse, la app se está cerrando: hasta 20 s sin preguntar.
  StrCpy $2 4
  StrCmp $Actualiza 1 0 +2
  StrCpy $2 40
  IntCmp $1 $2 preguntar 0 preguntar
  Sleep 500
  Goto otra
  preguntar:
  StrCpy $1 0
  MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "${APPNAME} está abierto. Guarda lo que tengas a medias, ciérralo y pulsa «Reintentar»." /SD IDCANCEL IDRETRY otra
  SetErrorLevel 2
  Abort "No se ha cambiado nada: ${APPNAME} seguía abierto."
  libre:
FunctionEnd

Section "Instalar"
  SetShellVarContext current
  StrCmp $Actualiza 1 0 +2
  SetAutoClose true
  ; Sin páginas (/S), la carpeta no se ha mirado aún.
  Call CarpetaPropia
  Call EsperarCierre
  ; Una versión anterior se sustituye entera (sin dejar ficheros viejos).
  RMDir /r "$INSTDIR\app"
  SetOutPath "$INSTDIR\app"
  File /r "${SRC}/app/*.*"
  SetOutPath "$INSTDIR"
  File "${SRC}/app.ico"
  WriteUninstaller "$INSTDIR\Desinstalar.exe"

  CreateShortCut "$SMPROGRAMS\${APPNAME}.lnk" "$INSTDIR\app\${EXE}" "" "$INSTDIR\app.ico"
  CreateShortCut "$DESKTOP\${APPNAME}.lnk" "$INSTDIR\app\${EXE}" "" "$INSTDIR\app.ico"

  WriteRegStr HKCU "Software\${APPID}" "InstallDir" "$INSTDIR"
  ; «Abrir con» para los PDF
  WriteRegStr HKCU "Software\Classes\${PROGID}" "" "Documento PDF"
  WriteRegStr HKCU "Software\Classes\${PROGID}\DefaultIcon" "" "$INSTDIR\app.ico"
  WriteRegStr HKCU "Software\Classes\${PROGID}\shell\open\command" "" '"$INSTDIR\app\${EXE}" "%1"'
  WriteRegStr HKCU "Software\Classes\.pdf\OpenWithProgids" "${PROGID}" ""
  WriteRegStr HKCU "Software\Classes\Applications\${EXE}" "FriendlyAppName" "${APPNAME}"
  WriteRegStr HKCU "Software\Classes\Applications\${EXE}\shell\open\command" "" '"$INSTDIR\app\${EXE}" "%1"'
  WriteRegStr HKCU "Software\Classes\Applications\${EXE}\SupportedTypes" ".pdf" ""
  ; El menú del botón derecho en el Explorador. En Windows 11 sale en «Mostrar más opciones».
  !macro MENU KEY
    DeleteRegKey HKCU "${KEY}"
    WriteRegStr HKCU "${KEY}" "MUIVerb" "${APPNAME}"
    WriteRegStr HKCU "${KEY}" "Icon" "$INSTDIR\app.ico"
    WriteRegStr HKCU "${KEY}" "SubCommands" ""
  !macroend
  !macro ITEM KEY ID TEXT ARGS
    WriteRegStr HKCU "${KEY}\shell\${ID}" "MUIVerb" "${TEXT}"
    WriteRegStr HKCU "${KEY}\shell\${ID}\command" "" '"$INSTDIR\app\${EXE}" ${ARGS} "%1"'
  !macroend
  !define PDFMENU "Software\Classes\SystemFileAssociations\.pdf\shell\${APPID}"
  !insertmacro MENU "${PDFMENU}"
  !insertmacro ITEM "${PDFMENU}" "1juntar" "Combinar los elegidos" "--juntar"
  !insertmacro ITEM "${PDFMENU}" "2comprimir" "Comprimir…" "--con comprimir"
  !insertmacro ITEM "${PDFMENU}" "3word" "Convertir a Word…" "--con a-word"
  !insertmacro ITEM "${PDFMENU}" "4proteger" "Proteger con contraseña…" "--con proteger"
  !insertmacro ITEM "${PDFMENU}" "5firmar" "Firmar con certificado…" "--firmar"
  !macro CONVERT EXT
    WriteRegStr HKCU "Software\Classes\SystemFileAssociations\${EXT}\shell\${APPID}" "" "Convertir en PDF con ${APPNAME}"
    WriteRegStr HKCU "Software\Classes\SystemFileAssociations\${EXT}\shell\${APPID}" "Icon" "$INSTDIR\app.ico"
    WriteRegStr HKCU "Software\Classes\SystemFileAssociations\${EXT}\shell\${APPID}\command" "" '"$INSTDIR\app\${EXE}" --juntar "%1"'
  !macroend
  !macro ALLTYPES WHAT
    !insertmacro ${WHAT} ".jpg"
    !insertmacro ${WHAT} ".jpeg"
    !insertmacro ${WHAT} ".png"
    !insertmacro ${WHAT} ".tif"
    !insertmacro ${WHAT} ".tiff"
    !insertmacro ${WHAT} ".docx"
    !insertmacro ${WHAT} ".xlsx"
    !insertmacro ${WHAT} ".pptx"
  !macroend
  !insertmacro ALLTYPES CONVERT
  ; Programas y características
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayName" "${APPNAME}"
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINST_KEY}" "Publisher" "yonaesp"
  WriteRegStr HKCU "${UNINST_KEY}" "URLInfoAbout" "${APPSITE}"
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayIcon" "$INSTDIR\app.ico"
  WriteRegStr HKCU "${UNINST_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINST_KEY}" "UninstallString" '"$INSTDIR\Desinstalar.exe"'
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoRepair" 1
  WriteRegDWORD HKCU "${UNINST_KEY}" "EstimatedSize" ${SIZE_KB}
  System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'
SectionEnd

Section "Uninstall"
  SetShellVarContext current
  ; Nuestra impresora solo está si se puso desde la app, y quitarla pide permiso de administrador.
  ReadRegStr $0 HKLM "SYSTEM\CurrentControlSet\Control\Print\Printers\${APPNAME}" "Name"
  StrCmp $0 "" sinimpresora
  MessageBox MB_YESNO|MB_ICONQUESTION "También se quita la impresora «${APPNAME}» de Windows. Hace falta permiso de administrador. ¿Quitarla ahora?" /SD IDNO IDNO sinimpresora
  ExecShellWait "runas" "$INSTDIR\app\${EXE}" "--quitar-impresora"
  sinimpresora:
  Delete "$SMPROGRAMS\${APPNAME}.lnk"
  Delete "$DESKTOP\${APPNAME}.lnk"
  ; Solo si es la nuestra: el desinstalador puede haberse copiado a otra carpeta.
  IfFileExists "$INSTDIR\app\${EXE}" 0 +2
  RMDir /r "$INSTDIR\app"
  Delete "$INSTDIR\app.ico"
  Delete "$INSTDIR\Desinstalar.exe"
  RMDir "$INSTDIR"
  DeleteRegValue HKCU "Software\Classes\.pdf\OpenWithProgids" "${PROGID}"
  DeleteRegKey HKCU "${PDFMENU}"
  !macro UNCONVERT EXT
    DeleteRegKey HKCU "Software\Classes\SystemFileAssociations\${EXT}\shell\${APPID}"
  !macroend
  !insertmacro ALLTYPES UNCONVERT
  DeleteRegKey HKCU "Software\Classes\${PROGID}"
  DeleteRegKey HKCU "Software\Classes\Applications\${EXE}"
  DeleteRegKey HKCU "Software\${APPID}"
  DeleteRegKey HKCU "${UNINST_KEY}"
  System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'
SectionEnd
