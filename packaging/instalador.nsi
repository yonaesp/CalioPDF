; Instalador (NSIS, se compila en Linux con makensis: packaging/empaquetar.sh, que le pasa el nombre y la versión).
; Instala por usuario, sin pedir permisos de administrador, en %LOCALAPPDATA%\Programs.
; Se añade a «Abrir con» de los PDF sin quitarle el sitio al programa que ya los abre.
; Los textos, en idiomas.nsh.
; Si ya está instalado, lo dice y ofrece actualizar, reinstalar o volver a esta versión (YaInstalada). Las pantallas se miran con scripts/pantallas-instalador.sh.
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

!include "MUI2.nsh"
!include "FileFunc.nsh"
!include "WordFunc.nsh"
!include "nsDialogs.nsh"
; Una edición con piezas propias se apunta en el registro: así, otra que no las lleve avisa antes de ponerse encima.
!ifndef EDICION
  !define EDICION ""
!endif
Var Actualiza
; La versión que ya hay en esa carpeta; vacía si no hay ninguna.
Var Puesta
Var Titulo
Var Detalle
Var Final
!define MUI_ICON "${SRC}/app.ico"
!define MUI_UNICON "${SRC}/app.ico"
!define MUI_ABORTWARNING
!define MUI_CUSTOMFUNCTION_GUIINIT Titulos
; El programa va en la subcarpeta app (empaquetar.sh comprueba que esta ruta existe).
!define MUI_FINISHPAGE_RUN "$INSTDIR\app\${EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "$(Abrir)"
!define MUI_FINISHPAGE_TITLE "$Final"
; 164 × 314, sin comprimir (BMP3): lo hace scripts/imagen-instalador.sh.
!define MUI_WELCOMEFINISHPAGE_BITMAP "${LADO}"
!define MUI_FINISHPAGE_TEXT "$(DondeEsta)"
Page custom YaInstalada
; Con /ACTUALIZAR (lo pone la app al actualizarse) no pregunta nada: enseña cómo avanza, se cierra y vuelve a abrir el programa.
!define MUI_PAGE_CUSTOMFUNCTION_PRE SaltarCarpeta
!define MUI_PAGE_CUSTOMFUNCTION_SHOW SinAtras
!define MUI_PAGE_CUSTOMFUNCTION_LEAVE CarpetaPropia
!insertmacro MUI_PAGE_DIRECTORY
!define MUI_PAGE_HEADER_TEXT "$Titulo"
!define MUI_PAGE_HEADER_SUBTEXT "$Detalle"
!insertmacro MUI_PAGE_INSTFILES
!define MUI_PAGE_CUSTOMFUNCTION_PRE SaltarSiActualiza
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!include "idiomas.nsh"

Function un.onInit
  !insertmacro ELEGIR_IDIOMA
FunctionEnd

Function .onInit
  !insertmacro ELEGIR_IDIOMA
  StrCpy $Actualiza 0
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/ACTUALIZAR" $1
  IfErrors +2
  StrCpy $Actualiza 1
  StrCpy $Puesta ""
  IfFileExists "$INSTDIR\app\${EXE}" 0 nueva
  ReadRegStr $Puesta HKCU "${UNINST_KEY}" "DisplayVersion"
  StrCmp $Puesta "" 0 +2
  StrCpy $Puesta "0"
  nueva:
FunctionEnd

; Aquí y no en .onInit: hasta que acaba, los textos salen en el idioma de Windows aunque se haya elegido otro.
Function Titulos
  StrCpy $Titulo "$(Instalando)"
  StrCpy $Detalle "$(EsperaInstalar)"
  StrCpy $Final "$(Instalado)"
  StrCmp $Puesta "" fin
  StrCpy $Titulo "$(Actualizando)"
  StrCpy $Detalle "$(EsperaActualizar)"
  StrCpy $Final "$(YaTienes)"
  fin:
FunctionEnd

; La primera pantalla si ya está instalado: qué hay, qué se pone y qué pasa con lo del usuario. El botón dice lo que hace.
Function YaInstalada
  StrCmp $Actualiza 1 0 +2
  Abort
  StrCmp $Puesta "" 0 +2
  Abort
  StrCpy $2 "$(ActualizarApp)"
  StrCpy $3 "$(SeCambia)"
  StrCmp $Puesta "0" 0 +2
  StrCpy $3 "$(SeCambiaSinSaber)"
  StrCpy $4 "$(Actualizar)"
  ${VersionCompare} "${VERSION}" "$Puesta" $1
  StrCmp $1 0 0 distinta
  StrCpy $2 "$(YaLaTienes)"
  StrCpy $3 "$(EsLaMisma)"
  StrCpy $4 "$(Reinstalar)"
  distinta:
  StrCmp $1 2 0 texto
  StrCpy $2 "$(MasNueva)"
  StrCpy $3 "$(VuelvesAtras)"
  StrCpy $4 "$(InstalarEsta)"
  texto:
  StrCpy $5 "$(TusAjustes)"
  ReadRegStr $0 HKCU "Software\${APPID}" "Edicion"
  StrCmp $0 "" pinta
  StrCmp $0 "${EDICION}" pinta
  StrCpy $2 "$(NoEsIgual)"
  StrCpy $3 "$(PierdesCosas)"
  StrCpy $4 "$(Sustituir)"
  pinta:
  !insertmacro MUI_HEADER_TEXT "$2" "$3"
  nsDialogs::Create 1018
  Pop $0
  ${NSD_CreateLabel} 0 0 100% 80u "$5"
  Pop $0
  GetDlgItem $0 $HWNDPARENT 1
  SendMessage $0 ${WM_SETTEXT} 0 "STR:$4"
  nsDialogs::Show
FunctionEnd

; Con una ya puesta, va en su misma carpeta: no se pregunta.
Function SaltarCarpeta
  StrCmp $Actualiza 1 salta
  StrCmp $Puesta "" sigue
  salta:
  Abort
  sigue:
FunctionEnd

; Es la primera pantalla que se ve: «Atrás» no lleva a ningún sitio.
Function SinAtras
  GetDlgItem $0 $HWNDPARENT 3
  ShowWindow $0 ${SW_HIDE}
FunctionEnd

; La carpeta «app» se vacía al instalar y al desinstalar: si la que se ha elegido ya tiene una que no es nuestra, el programa va en una subcarpeta suya.
Function CarpetaPropia
  IfFileExists "$INSTDIR\app\*.*" 0 propia
  IfFileExists "$INSTDIR\app\${EXE}" propia 0
  StrCpy $INSTDIR "$INSTDIR\${APPID}"
  IfFileExists "$INSTDIR\app\*.*" 0 propia
  IfFileExists "$INSTDIR\app\${EXE}" propia 0
  MessageBox MB_OK|MB_ICONEXCLAMATION "$(OtraCarpeta)" /SD IDOK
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
  MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "$(EstaAbierto)" /SD IDCANCEL IDRETRY otra
  SetErrorLevel 2
  Abort "$(SeguiaAbierto)"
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
  WriteRegStr HKCU "Software\${APPID}" "Edicion" "${EDICION}"
  ; «Abrir con» para los PDF
  WriteRegStr HKCU "Software\Classes\${PROGID}" "" "$(DocumentoPdf)"
  WriteRegStr HKCU "Software\Classes\${PROGID}\DefaultIcon" "" "$INSTDIR\app.ico"
  WriteRegStr HKCU "Software\Classes\${PROGID}\shell\open\command" "" '"$INSTDIR\app\${EXE}" "%1"'
  WriteRegStr HKCU "Software\Classes\.pdf\OpenWithProgids" "${PROGID}" ""
  WriteRegStr HKCU "Software\Classes\Applications\${EXE}" "FriendlyAppName" "${APPNAME}"
  WriteRegStr HKCU "Software\Classes\Applications\${EXE}\shell\open\command" "" '"$INSTDIR\app\${EXE}" "%1"'
  WriteRegStr HKCU "Software\Classes\Applications\${EXE}\SupportedTypes" ".pdf" ""
  ; Para salir en «Aplicaciones predeterminadas» de Windows, con su propia página.
  WriteRegStr HKCU "Software\${APPID}\Capabilities" "ApplicationName" "${APPNAME}"
  WriteRegStr HKCU "Software\${APPID}\Capabilities" "ApplicationDescription" "$(DocumentoPdf)"
  WriteRegStr HKCU "Software\${APPID}\Capabilities" "ApplicationIcon" "$INSTDIR\app.ico"
  WriteRegStr HKCU "Software\${APPID}\Capabilities\FileAssociations" ".pdf" "${PROGID}"
  WriteRegStr HKCU "Software\RegisteredApplications" "${APPNAME}" "Software\${APPID}\Capabilities"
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
  !insertmacro ITEM "${PDFMENU}" "1juntar" "$(MenuJuntar)" "--juntar"
  !insertmacro ITEM "${PDFMENU}" "2aimprimir" "$(MenuImprimir)" "--imprimir"
  !insertmacro ITEM "${PDFMENU}" "2comprimir" "$(MenuComprimir)" "--con comprimir"
  !insertmacro ITEM "${PDFMENU}" "3word" "$(MenuWord)" "--con a-word"
  !insertmacro ITEM "${PDFMENU}" "4proteger" "$(MenuProteger)" "--con proteger"
  !insertmacro ITEM "${PDFMENU}" "5firmar" "$(MenuFirmar)" "--firmar"
  !macro CONVERT EXT
    WriteRegStr HKCU "Software\Classes\SystemFileAssociations\${EXT}\shell\${APPID}" "" "$(MenuConvertir)"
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
  MessageBox MB_YESNO|MB_ICONQUESTION "$(QuitarImpresora)" /SD IDNO IDNO sinimpresora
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
  DeleteRegValue HKCU "Software\RegisteredApplications" "${APPNAME}"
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
