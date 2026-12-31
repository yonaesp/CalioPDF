using System.Globalization;
using System.Text;
using CalioPdf.Core.Tools;

namespace CalioPdf.Core.Forms;

/// <summary>Qué se puede recordar de lo que se escribe en un formulario. Nunca una clave, una cuenta ni una tarjeta, aunque el formulario no lo marque como tal.</summary>
public static class WrittenRules
{
    // Trozos que no salen dentro de otra palabra corriente; los que sí («pin» en «opinión»), abajo y como palabra entera.
    private static readonly string[] SecretParts =
    [
        "contrasen", "password", "passwd", "passwort", "kennwort", "motdepasse", "palavrapasse", "parolachiave", "passphrase", "codigodeacceso", "codigosecreto", "codigodeseguridad", "clavedeacceso", "clavesecreta",
        "securitycode", "accesscode", "secretcode", "codesecret", "codedesecurite", "sicherheitscode", "codicedisicurezza", "codicesegreto", "codigodeseguranca",
        "tarjeta", "creditcard", "debitcard", "cardnumber", "kreditkarte", "kartennummer", "cartebancaire", "cartedecredit", "numerodecarte", "cartadicredito", "numerocarta", "cartaodecredito", "numerodocartao",
        "iban", "cuentabancaria", "numerodecuenta", "cuentacorriente", "accountnumber", "bankaccount", "kontonummer", "comptebancaire", "numerodecompte", "contocorrente", "contobancario", "contabancaria", "numerodaconta"
    ];
    private static readonly HashSet<string> SecretWords = ["clave", "claves", "pin", "puk", "cvv", "cvc", "cvv2", "cvc2", "csc", "pwd", "pass", "otp", "senha", "ccc", "swift", "bic", "secreto", "secret", "cuenta", "card"];

    /// <summary>«Código postal:» y «codigo_postal» son la misma. Vacío si el nombre no dice nada, como «Texto1».</summary>
    public static string Key(FormField field)
    {
        string made = string.Concat(Plain(field.Label).Where(char.IsLetter));
        return made.Length < 3 || made is "texto" or "text" or "textfield" or "campo" or "campodetexto" or "field" or "undefined" or "untitled" or "casilla" or "fill" or "champ" or "feld" or "row" or "fila" ? "" : made;
    }

    /// <summary>Pide algo que no se guarda. Se mira el nombre y la ayuda: cualquiera de los dos puede decirlo.</summary>
    public static bool AsksForSecret(FormField field) => field.Password || Secret(field.Name) || Secret(field.Tooltip);

    /// <summary>Se puede recordar: es algo nuevo que ha escrito la persona, y no lo que ya traía el PDF.</summary>
    public static bool Keeps(FormField field, string text)
    {
        text = text.Trim();
        return !AsksForSecret(field) && !field.IsDate && text.Length is >= 2 and <= 200 && !text.Contains('\n') && text != field.Value.Trim() && Key(field).Length > 0 && !ProtectTools.IsBankData(text);
    }

    private static bool Secret(string label)
    {
        // «claveAcceso» son dos palabras.
        var spaced = new StringBuilder();
        for (int n = 0; n < label.Length; n++)
        {
            if (n > 0 && char.IsUpper(label[n]) && char.IsLower(label[n - 1])) spaced.Append(' ');
            spaced.Append(label[n]);
        }
        string plain = Plain(spaced.ToString());
        string joined = string.Concat(plain.Where(char.IsLetter));
        if (SecretParts.Any(p => joined.Contains(p, StringComparison.Ordinal))) return true;
        return new string([.. plain.Select(c => char.IsLetterOrDigit(c) ? c : ' ')]).Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(w => SecretWords.Contains(w) || SecretWords.Contains(w.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9')));
    }

    /// <summary>En minúsculas y sin tildes.</summary>
    private static string Plain(string text) => string.Concat(text.Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)).ToLowerInvariant();
}
