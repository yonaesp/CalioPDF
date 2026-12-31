; Los textos del instalador, del desinstalador y del menú del Explorador, en los idiomas de la app. Elige Windows; si no es ninguno de los seis, inglés.
; Se compila con packaging/instalador.nsi. Los nombres de las herramientas, como en src/CalioPdf.Core/idiomas.
!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "Spanish"
!insertmacro MUI_LANGUAGE "French"
!insertmacro MUI_LANGUAGE "German"
!insertmacro MUI_LANGUAGE "Italian"
!insertmacro MUI_LANGUAGE "PortugueseBR"

!macro TEXTO ID ES EN FR DE IT PT
  LangString ${ID} ${LANG_SPANISH} "${ES}"
  LangString ${ID} ${LANG_ENGLISH} "${EN}"
  LangString ${ID} ${LANG_FRENCH} "${FR}"
  LangString ${ID} ${LANG_GERMAN} "${DE}"
  LangString ${ID} ${LANG_ITALIAN} "${IT}"
  LangString ${ID} ${LANG_PORTUGUESEBR} "${PT}"
!macroend
!define TEXTO "!insertmacro TEXTO"

; El catalán, el gallego y el euskera, en castellano, igual que la app. Con /IDIOMA=de lo dice ella al actualizarse.
!macro ELEGIR_IDIOMA
  StrCmp $LANGUAGE 1027 castellano
  StrCmp $LANGUAGE 1110 castellano
  StrCmp $LANGUAGE 1069 castellano
  System::Call 'kernel32::GetUserDefaultUILanguage() i .r0'
  StrCmp $0 1027 castellano
  StrCmp $0 1110 castellano
  StrCmp $0 1069 castellano pedido
  castellano:
  StrCpy $LANGUAGE ${LANG_SPANISH}
  pedido:
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/IDIOMA=" $1
  IfErrors elegido
  StrCmp $1 "es" 0 +2
  StrCpy $LANGUAGE ${LANG_SPANISH}
  StrCmp $1 "en" 0 +2
  StrCpy $LANGUAGE ${LANG_ENGLISH}
  StrCmp $1 "fr" 0 +2
  StrCpy $LANGUAGE ${LANG_FRENCH}
  StrCmp $1 "de" 0 +2
  StrCpy $LANGUAGE ${LANG_GERMAN}
  StrCmp $1 "it" 0 +2
  StrCpy $LANGUAGE ${LANG_ITALIAN}
  StrCmp $1 "pt" 0 +2
  StrCpy $LANGUAGE ${LANG_PORTUGUESEBR}
  elegido:
!macroend

!macro FICHA LANG TEXT
  VIAddVersionKey /LANG=${LANG} "ProductName" "${APPNAME}"
  VIAddVersionKey /LANG=${LANG} "FileDescription" "${TEXT}"
  VIAddVersionKey /LANG=${LANG} "FileVersion" "${VERSION}"
  VIAddVersionKey /LANG=${LANG} "ProductVersion" "${VERSION}"
  VIAddVersionKey /LANG=${LANG} "LegalCopyright" "© 2026 yonaesp. GPL-3.0"
!macroend
!insertmacro FICHA ${LANG_SPANISH} "Instalador de ${APPNAME}"
!insertmacro FICHA ${LANG_ENGLISH} "${APPNAME} installer"
!insertmacro FICHA ${LANG_FRENCH} "Programme d’installation de ${APPNAME}"
!insertmacro FICHA ${LANG_GERMAN} "Installationsprogramm von ${APPNAME}"
!insertmacro FICHA ${LANG_ITALIAN} "Programma di installazione di ${APPNAME}"
!insertmacro FICHA ${LANG_PORTUGUESEBR} "Instalador do ${APPNAME}"

${TEXTO} Abrir "Abrir ${APPNAME} ahora" "Open ${APPNAME} now" "Ouvrir ${APPNAME} maintenant" "${APPNAME} jetzt öffnen" "Apri ${APPNAME} adesso" "Abrir o ${APPNAME} agora"
${TEXTO} DondeEsta "Lo tienes en el escritorio y en el menú Inicio." "You will find it on the desktop and in the Start menu." "Vous le trouverez sur le bureau et dans le menu Démarrer." "Sie finden es auf dem Desktop und im Startmenü." "Lo trovi sul desktop e nel menu Start." "Ele está na área de trabalho e no menu Iniciar."

${TEXTO} Instalando "Instalando" "Installing" "Installation" "Installation" "Installazione" "Instalando"
${TEXTO} EsperaInstalar "Espera mientras se instala ${APPNAME}." "Please wait while ${APPNAME} is installed." "Patientez pendant l’installation de ${APPNAME}." "Bitte warten Sie, während ${APPNAME} installiert wird." "Attendi mentre si installa ${APPNAME}." "Aguarde enquanto o ${APPNAME} é instalado."
${TEXTO} Instalado "${APPNAME} está instalado" "${APPNAME} is installed" "${APPNAME} est installé" "${APPNAME} ist installiert" "${APPNAME} è installato" "O ${APPNAME} está instalado"
${TEXTO} Actualizando "Actualizando" "Updating" "Mise à jour" "Aktualisierung" "Aggiornamento" "Atualizando"
${TEXTO} EsperaActualizar "Espera mientras se pone la versión ${VERSION}." "Please wait while version ${VERSION} is installed." "Patientez pendant l’installation de la version ${VERSION}." "Bitte warten Sie, während Version ${VERSION} installiert wird." "Attendi mentre si installa la versione ${VERSION}." "Aguarde enquanto a versão ${VERSION} é instalada."
${TEXTO} YaTienes "Ya tienes ${APPNAME} ${VERSION}" "You now have ${APPNAME} ${VERSION}" "Vous avez ${APPNAME} ${VERSION}" "Sie haben jetzt ${APPNAME} ${VERSION}" "Ora hai ${APPNAME} ${VERSION}" "Você já tem o ${APPNAME} ${VERSION}"

${TEXTO} ActualizarApp "Actualizar ${APPNAME}" "Update ${APPNAME}" "Mettre à jour ${APPNAME}" "${APPNAME} aktualisieren" "Aggiorna ${APPNAME}" "Atualizar o ${APPNAME}"
${TEXTO} SeCambia "Tienes la versión $Puesta. Se cambia por la ${VERSION}." "You have version $Puesta. It will be replaced with ${VERSION}." "Vous avez la version $Puesta. Elle est remplacée par la ${VERSION}." "Sie haben Version $Puesta. Sie wird durch ${VERSION} ersetzt." "Hai la versione $Puesta. Si sostituisce con la ${VERSION}." "Você tem a versão $Puesta. Ela será trocada pela ${VERSION}."
${TEXTO} SeCambiaSinSaber "Se cambia la que tienes por la ${VERSION}." "The one you have will be replaced with ${VERSION}." "Celle que vous avez est remplacée par la ${VERSION}." "Ihre Version wird durch ${VERSION} ersetzt." "Quella che hai si sostituisce con la ${VERSION}." "A que você tem será trocada pela ${VERSION}."
${TEXTO} Actualizar "Actualizar" "Update" "Mettre à jour" "Aktualisieren" "Aggiorna" "Atualizar"
${TEXTO} YaLaTienes "Ya tienes ${APPNAME} ${VERSION}" "You already have ${APPNAME} ${VERSION}" "Vous avez déjà ${APPNAME} ${VERSION}" "Sie haben ${APPNAME} ${VERSION} bereits" "Hai già ${APPNAME} ${VERSION}" "Você já tem o ${APPNAME} ${VERSION}"
${TEXTO} EsLaMisma "Es esta misma versión. Reinstálala solo si algo no va bien." "It is this same version. Reinstall it only if something is wrong." "C’est la même version. Réinstallez-la seulement si quelque chose ne va pas." "Es ist dieselbe Version. Installieren Sie sie nur neu, wenn etwas nicht stimmt." "È questa stessa versione. Reinstallala solo se qualcosa non va." "É esta mesma versão. Reinstale só se algo não estiver bem."
${TEXTO} Reinstalar "Reinstalar" "Reinstall" "Réinstaller" "Neu installieren" "Reinstalla" "Reinstalar"
${TEXTO} MasNueva "Tienes una versión más nueva" "You have a newer version" "Vous avez une version plus récente" "Sie haben eine neuere Version" "Hai una versione più recente" "Você tem uma versão mais nova"
${TEXTO} VuelvesAtras "Tienes la $Puesta, y esta es la ${VERSION}. Si sigues, vuelves a la anterior." "You have $Puesta, and this is ${VERSION}. If you continue, you go back to the earlier one." "Vous avez la $Puesta, et celle-ci est la ${VERSION}. Si vous continuez, vous revenez à l’ancienne." "Sie haben $Puesta, und dies ist ${VERSION}. Wenn Sie fortfahren, kehren Sie zur älteren zurück." "Hai la $Puesta, e questa è la ${VERSION}. Se continui, torni alla precedente." "Você tem a $Puesta, e esta é a ${VERSION}. Se continuar, volta à anterior."
${TEXTO} InstalarEsta "Instalar esta" "Install this" "Installer" "Installieren" "Installa questa" "Instalar esta"
${TEXTO} TusAjustes "Tus ajustes y tus firmas se quedan como están.$\r$\n$\r$\nSi tienes ${APPNAME} abierto, guarda antes lo que estés haciendo y ciérralo." "Your settings and signatures stay as they are.$\r$\n$\r$\nIf ${APPNAME} is open, save what you are doing first and close it." "Vos réglages et vos signatures restent tels quels.$\r$\n$\r$\nSi ${APPNAME} est ouvert, enregistrez d’abord votre travail et fermez-le." "Ihre Einstellungen und Unterschriften bleiben erhalten.$\r$\n$\r$\nWenn ${APPNAME} geöffnet ist, speichern Sie zuerst Ihre Arbeit und schließen Sie es." "Le tue impostazioni e le tue firme restano come sono.$\r$\n$\r$\nSe ${APPNAME} è aperto, salva prima ciò che stai facendo e chiudilo." "Seus ajustes e suas assinaturas ficam como estão.$\r$\n$\r$\nSe o ${APPNAME} estiver aberto, salve antes o que estiver fazendo e feche-o."
${TEXTO} NoEsIgual "La que tienes no es igual que esta" "The one you have is not the same as this" "La vôtre n’est pas identique à celle-ci" "Ihre Version unterscheidet sich von dieser" "Quella che hai non è uguale a questa" "A que você tem não é igual a esta"
${TEXTO} PierdesCosas "La tuya lleva cosas que esta no trae. Si sigues, las pierdes." "Yours has things this one does not include. If you continue, you lose them." "La vôtre contient des choses absentes de celle-ci. Si vous continuez, vous les perdez." "Ihre enthält Dinge, die hier fehlen. Wenn Sie fortfahren, verlieren Sie sie." "La tua ha cose che questa non include. Se continui, le perdi." "A sua tem coisas que esta não traz. Se continuar, você as perde."
${TEXTO} Sustituir "Sustituir" "Replace" "Remplacer" "Ersetzen" "Sostituisci" "Substituir"

${TEXTO} OtraCarpeta "En esa carpeta ya hay otras cosas. Elige otra para ${APPNAME}." "That folder already has other things in it. Choose another one for ${APPNAME}." "Ce dossier contient déjà autre chose. Choisissez-en un autre pour ${APPNAME}." "In diesem Ordner liegt bereits etwas anderes. Wählen Sie einen anderen für ${APPNAME}." "In quella cartella c’è già altro. Scegline un’altra per ${APPNAME}." "Essa pasta já tem outras coisas. Escolha outra para o ${APPNAME}."
; Los botones de esta ventana los pone Windows, en su idioma.
${TEXTO} EstaAbierto "${APPNAME} está abierto. Guarda lo que tengas a medias, ciérralo y pulsa «Reintentar»." "${APPNAME} is open. Save your work, close it and click “Retry”." "${APPNAME} est ouvert. Enregistrez votre travail, fermez-le et cliquez sur « Réessayer »." "${APPNAME} ist geöffnet. Speichern Sie Ihre Arbeit, schließen Sie es und klicken Sie auf „Wiederholen“." "${APPNAME} è aperto. Salva ciò che hai in sospeso, chiudilo e premi “Riprova”." "O ${APPNAME} está aberto. Salve o que estiver fazendo, feche-o e clique em “Repetir”."
${TEXTO} SeguiaAbierto "No se ha cambiado nada: ${APPNAME} seguía abierto." "Nothing was changed: ${APPNAME} was still open." "Rien n’a été modifié : ${APPNAME} était toujours ouvert." "Es wurde nichts geändert: ${APPNAME} war noch geöffnet." "Non è stato cambiato nulla: ${APPNAME} era ancora aperto." "Nada foi alterado: o ${APPNAME} continuava aberto."
${TEXTO} QuitarImpresora "También se quita la impresora «${APPNAME}» de Windows. Hace falta permiso de administrador. ¿Quitarla ahora?" "The “${APPNAME}” printer is also removed from Windows. Administrator permission is needed. Remove it now?" "L’imprimante « ${APPNAME} » est aussi supprimée de Windows. L’autorisation d’administrateur est nécessaire. La supprimer maintenant ?" "Auch der Drucker „${APPNAME}“ wird aus Windows entfernt. Dafür sind Administratorrechte nötig. Jetzt entfernen?" "Si toglie anche la stampante “${APPNAME}” da Windows. Serve il permesso di amministratore. Toglierla adesso?" "A impressora “${APPNAME}” também é removida do Windows. É preciso permissão de administrador. Remover agora?"

${TEXTO} DocumentoPdf "Documento PDF" "PDF document" "Document PDF" "PDF-Dokument" "Documento PDF" "Documento PDF"
${TEXTO} MenuJuntar "Combinar los elegidos" "Combine the selected files" "Combiner la sélection" "Ausgewählte zusammenführen" "Unisci quelli scelti" "Combinar os selecionados"
${TEXTO} MenuImprimir "Imprimir…" "Print…" "Imprimer…" "Drucken …" "Stampa…" "Imprimir…"
${TEXTO} MenuComprimir "Comprimir…" "Compress…" "Compresser…" "Komprimieren …" "Comprimi…" "Compactar…"
${TEXTO} MenuWord "Convertir a Word…" "Convert to Word…" "Convertir en Word…" "In Word umwandeln …" "Converti in Word…" "Converter para Word…"
${TEXTO} MenuProteger "Proteger con contraseña…" "Protect with a password…" "Protéger par mot de passe…" "Mit Passwort schützen …" "Proteggi con password…" "Proteger com senha…"
${TEXTO} MenuFirmar "Firmar con certificado…" "Sign with a certificate…" "Signer avec un certificat…" "Mit Zertifikat signieren …" "Firma con certificato…" "Assinar com certificado…"
${TEXTO} MenuConvertir "Convertir en PDF con ${APPNAME}" "Convert to PDF with ${APPNAME}" "Convertir en PDF avec ${APPNAME}" "Mit ${APPNAME} in PDF umwandeln" "Converti in PDF con ${APPNAME}" "Converter em PDF com o ${APPNAME}"
