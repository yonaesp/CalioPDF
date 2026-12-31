# Calio PDF privacy policy

Last reviewed: 31 December 2026 · [Español](privacidad.md)

**Calio PDF does not collect any data about you.** There is no account, no advertising, no usage statistics and no automatic error reports. The developer receives nothing about what you do with the program.

## Your documents

They are opened, changed and saved on your computer. They are never sent to a server, not even for text recognition (OCR).

## What is stored on your computer

In the folder `%LOCALAPPDATA%\CalioPDF` (on a Mac, `~/Library/Application Support/CalioPDF`; on Linux, `~/.local/share/CalioPDF`), only so that the program can work:

- your settings, the last values used in each tool (for example, your name and address if you make a quote) and the list of recent documents;
- what you type in forms (name, address, tax number…), to offer it in the next one. Never passwords, accounts or cards. Turn it off in Edit › Preferences, and turning it off deletes it;
- the page, the zoom and the scale at which you left each recent document, and the name you choose to show in your comments;
- the handwritten signatures you save, and the fonts and languages you add;
- a copy of unsaved changes, to recover them if the program closes unexpectedly;
- `errores.log`, with any errors. It is never sent on its own (see "Suggestions and problems").

If you add the virtual printer, whatever you print to it goes through `%PROGRAMDATA%\CalioPDF` until the program opens it.

Uninstalling does not delete these folders. You can delete them whenever you like.

## If you install it from the Microsoft Store

- All of the above is kept in the folder Windows sets aside for the program, inside `%LOCALAPPDATA%\Packages`, and Windows deletes it when you uninstall. That version has no virtual printer.
- Microsoft shows whoever publishes a program its install statistics and the crash reports that Windows collects, without saying who you are. Windows collects them, not Calio PDF: you can limit them in Settings › Privacy & security › Diagnostics & feedback. The [Microsoft privacy statement](https://privacy.microsoft.com/en-us/privacystatement) applies.

## When it goes online

Once a day, to see whether there is a new version, and when you ask for something that needs it. As with any connection, the server at the other end sees your IP address.

| When | Who with | What is sent |
|---|---|---|
| Once a day, while the program is open. Turn it off in Help › Notify me about new versions. The Microsoft Store version does not do this: Windows updates it | GitHub | A request for the latest version number, with the program's name and version. Not your documents, nor anything that identifies you |
| You click "Update" | GitHub | The request for the new installer |
| You sign with a timestamp | The authority you choose: ACCV, DigiCert, Sectigo or GlobalSign | A hash of the signature. The document cannot be worked out from it |
| You sign with long-term validation, or look at the signatures in a PDF | Whoever issued the certificates | A request for their list of revoked certificates, or the certificate's number |
| You recognize text in a language that is not included | GitHub | The request for that language. Not the document |
| You save a web page as a PDF | That page, using your own Edge or Chrome | The same as if you visited it in your browser |
| You click a link | The linked page, in your browser | The same as if you visited it |

"Send by email" opens your email program with the PDF attached. You are the one who sends it.

## Suggestions and problems

Nothing is sent on its own. "Help › Suggestions and problems…" shows you a report and opens your email program, or GitHub, with it already written: you complete it and send it yourself, or not. It has the program's version, the version of your system and, if something failed that week, the date, the type of error and the program's functions it went through. It does not have your documents, their names or their folders.

If you write to soporte@caliopdf.com, Cloudflare forwards the email to the mailbox of the person who makes the program, on Gmail. Your address and what you write are used only to answer you and fix the problem; you can ask for them to be deleted. What you write on GitHub is public.

## The website and downloads

[caliopdf.com](https://caliopdf.com) sets no cookies and has no analytics. Its traffic goes through Cloudflare. The program is downloaded from GitHub, which has its own [privacy statement](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement).

## Questions and changes

Write to soporte@caliopdf.com or ask on [GitHub](https://github.com/yonaesp/CalioPDF/issues) (it is a public place: do not post personal data). If this policy changes, the change will be in this file's history.
