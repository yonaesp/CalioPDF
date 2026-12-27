# Calio PDF privacy policy

Last reviewed: 27 December 2026 · [Español](privacidad.md)

**Calio PDF does not collect any data about you.** There is no account, no advertising, no usage statistics and no automatic error reports. The developer receives nothing about what you do with the program.

## Your documents

They are opened, changed and saved on your computer. They are never sent to a server, not even for text recognition (OCR).

## What is stored on your computer

In the folder `%LOCALAPPDATA%\CalioPDF`, only so that the program can work:

- your settings, the last values used in each tool (for example, your name and address if you make a quote) and the list of recent documents;
- the handwritten signatures you save, and the fonts and languages you add;
- a copy of unsaved changes, to recover them if the program closes unexpectedly;
- `errores.log`, with any errors. It is not sent: you decide whether to share it.

If you add the virtual printer, whatever you print to it goes through `%PROGRAMDATA%\CalioPDF` until the program opens it.

Uninstalling does not delete these folders. You can delete them whenever you like.

## When it goes online

Only when you ask for something that needs it. As with any connection, the server at the other end sees your IP address.

| When | Who with | What is sent |
|---|---|---|
| You sign with a timestamp | The authority you choose: ACCV, DigiCert, Sectigo or GlobalSign | A hash of the signature. The document cannot be worked out from it |
| You sign with long-term validation, or look at the signatures in a PDF | Whoever issued the certificates | A request for their list of revoked certificates, or the certificate's number |
| You recognise text in a language that is not included | GitHub | The request for that language. Not the document |
| You save a web page as a PDF | That page, using your own Edge or Chrome | The same as if you visited it in your browser |
| You click a link | The linked page, in your browser | The same as if you visited it |

"Send by email" opens your email program with the PDF attached. You are the one who sends it.

## The website and downloads

[caliopdf.com](https://caliopdf.com) sets no cookies and has no analytics. Its traffic goes through Cloudflare. The program is downloaded from GitHub, which has its own [privacy statement](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement).

## Questions and changes

Ask on [GitHub](https://github.com/yonaesp/CalioPDF/issues) (it is a public place: do not post personal data). If this policy changes, the change will be in this file's history.
