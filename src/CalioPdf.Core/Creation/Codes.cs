using KillerPdf.Engine.Authoring;
using ZXing;
using ZXing.Common;

namespace CalioPdf.Core.Creation;

/// <summary>Códigos QR y de barras. Se dibujan con rectángulos: se imprimen nítidos a cualquier tamaño.</summary>
public static class Codes
{
    public static readonly (string Value, string Text)[] Kinds = [("qr", T("Código QR")), ("code128", T("Barras (Code 128)")), ("ean13", T("Barras de producto (EAN-13)")), ("datamatrix", T("Data Matrix")), ("pdf417", T("PDF417"))];
    public static bool Wide(string kind) => kind is "code128" or "ean13" or "pdf417";

    public static BitMatrix Encode(string kind, string text)
    {
        var hints = new Dictionary<EncodeHintType, object> { [EncodeHintType.MARGIN] = 0, [EncodeHintType.CHARACTER_SET] = "UTF-8" };
        if (kind == "qr") hints[EncodeHintType.ERROR_CORRECTION] = ZXing.QrCode.Internal.ErrorCorrectionLevel.M;
        BarcodeFormat format = kind switch { "code128" => BarcodeFormat.CODE_128, "ean13" => BarcodeFormat.EAN_13, "datamatrix" => BarcodeFormat.DATA_MATRIX, "pdf417" => BarcodeFormat.PDF_417, _ => BarcodeFormat.QR_CODE };
        if (kind == "ean13")
        {
            text = new string([.. text.Where(char.IsAsciiDigit)]);
            if (text.Length is not (12 or 13)) throw new Tools.ToolError(T("un EAN-13 tiene 13 cifras (o 12, y la última se calcula)."));
            int sum = text.Take(12).Select((c, n) => (c - '0') * (n % 2 == 0 ? 1 : 3)).Sum(), check = (10 - sum % 10) % 10;
            if (text.Length == 13 && text[12] - '0' != check) throw new Tools.ToolError(T($"ese EAN-13 está mal escrito: la última cifra tendría que ser un {check}."));
            text = text[..12] + check;
        }
        try { return new MultiFormatWriter().encode(text, format, 1, 1, hints); }
        catch (Exception e) when (e is WriterException or ArgumentException or System.FormatException or IndexOutOfRangeException) { throw new Tools.ToolError(kind == "code128" ? T("Code 128 no admite acentos ni la ñ, y como mucho 80 letras. Prueba con un código QR.") : T("el texto es demasiado largo para ese código.")); }
    }

    /// <summary>Lo pinta en esa caja (el origen, abajo a la izquierda). Las casillas seguidas van en un solo rectángulo, para que no se vean rayitas entre ellas.</summary>
    public static void Draw(PdfContentStreamBuilder to, BitMatrix code, double x, double y, double width, double height, string color = "#000000")
    {
        int rgb = Convert.ToInt32(color.TrimStart('#')[^6..], 16);
        double w = width / code.Width, h = height / code.Height;
        to.SetFillRgb((rgb >> 16 & 255) / 255.0, (rgb >> 8 & 255) / 255.0, (rgb & 255) / 255.0);
        for (int row = 0; row < code.Height; row++)
            for (int col = 0; col < code.Width; col++)
            {
                if (!code[col, row]) continue;
                int end = col;
                while (end < code.Width && code[end, row]) end++;
                to.Rectangle(x + col * w, y + height - (row + 1) * h, (end - col) * w, h * 1.01);
                col = end;
            }
        to.Fill();
    }

    public static Drawing Block(string text, double side, string color = "#000000", string? alt = null)
    {
        BitMatrix code = Encode("qr", text);
        return new Drawing(side, side, b => Draw(b, code, 0, 0, side, side, color)) { Alt = alt ?? T("Código QR"), After = 0 };
    }

    /// <summary>La ficha de contacto que entienden los móviles.</summary>
    public static string Card(string name, string role, string company, string phone, string mail, string web, string address)
    {
        static string E(string t) => t.Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").Replace("\n", "\\n");
        string[] parts = name.Trim().Split(' ', 2);
        var lines = new List<string> { "BEGIN:VCARD", "VERSION:3.0", $"N:{E(parts.Length > 1 ? parts[1] : "")};{E(parts[0])}", $"FN:{E(name)}" };
        if (company.Length > 0) lines.Add("ORG:" + E(company));
        if (role.Length > 0) lines.Add("TITLE:" + E(role));
        if (phone.Length > 0) lines.Add("TEL:" + E(phone));
        if (mail.Length > 0) lines.Add("EMAIL:" + E(mail));
        if (web.Length > 0) lines.Add("URL:" + E(web));
        if (address.Length > 0) lines.Add($"ADR:;;{E(address)};;;;");
        return string.Join("\n", [.. lines, "END:VCARD"]);
    }

    public static string Wifi(string name, string password)
    {
        static string E(string t) => string.Concat(t.Select(c => c is '\\' or ';' or ',' or ':' or '"' ? "\\" + c : c.ToString()));
        return $"WIFI:T:{(password.Length > 0 ? "WPA" : "nopass")};S:{E(name)};P:{E(password)};;";
    }
}
