using System.Globalization;
using System.Text.RegularExpressions;
using CalioPdf.Core.Tools;

namespace CalioPdf.Core.Forms;

public enum RuleKind { None, Range, SpanishId, Iban, PostCode, Email, Mask }

/// <summary>Qué se admite en una casilla de texto: lo que en Acrobat es la pestaña «Validar». Lleva su JavaScript para que también valga allí; aquí lo comprueba este código y el del PDF no se ejecuta.</summary>
public sealed partial record FormRule(RuleKind Kind, double? Min = null, double? Max = null, string Mask = "")
{
    /// <summary>Qué está mal, ya escrito para la persona; null, si vale. Vacío vale siempre: para eso está «obligatoria».</summary>
    public string? Problem(string text, bool point = false)
    {
        text = text.Trim();
        if (text.Length == 0) return null;
        switch (Kind)
        {
            case RuleKind.Range:
                if (FormService.ParseNumber(text, point) is not { } number) return T("ahí va un número.");
                return number < Min || number > Max ? Between() : null;
            case RuleKind.SpanishId: return ProtectTools.IsSpanishId(text) ? null : T("ese NIF no es correcto: la letra o el número no cuadran.");
            case RuleKind.Iban: return ProtectTools.IsIban(text) ? null : T("ese IBAN no es correcto: le falta algo o hay una cifra mal.");
            case RuleKind.PostCode: return Post().IsMatch(text) ? null : T("un código postal son cinco cifras, de 01001 a 52999.");
            case RuleKind.Email: return Mail().IsMatch(text) ? null : T("eso no es una dirección de correo.");
            case RuleKind.Mask: return Fits(text) ? null : T($"tiene que ser como «{Mask}»: 9, una cifra; A, una letra; O, cualquiera de las dos; X, lo que sea.");
            default: return null;
        }
    }

    private string Between() => (Min, Max) switch
    {
        ({ } a, { } b) => T($"tiene que estar entre {Say(a)} y {Say(b)}."), ({ } a, null) => T($"tiene que ser {Say(a)} o más."), (null, { } b) => T($"tiene que ser {Say(b)} o menos."), _ => ""
    };
    private static string Say(double v) => v.ToString("#,0.##########", CultureInfo.CurrentCulture);

    private bool Fits(string text)
    {
        if (text.Length != Mask.Length) return false;
        for (int n = 0; n < text.Length; n++)
            if (!(Mask[n] switch { '9' => char.IsAsciiDigit(text[n]), 'A' => char.IsLetter(text[n]), 'O' => char.IsLetterOrDigit(text[n]), 'X' => true, var same => same == text[n] })) return false;
        return true;
    }

    // ───────────────────────── En el PDF ─────────────────────────

    /// <summary>La orden que comprueba el valor al dejar la casilla (V) o lo que se teclea (K).</summary>
    public (string? Validate, string? Keystroke) Scripts()
    {
        static string Num(double? v) => (v ?? 0).ToString("0.##########", CultureInfo.InvariantCulture);
        string? check = Kind switch
        {
            RuleKind.SpanishId => """
                var t = "TRWAGMYFPDXBNJZSQVHLCKE", p = "XYZ".indexOf(s.charAt(0)), ok = false;
                if (/^[0-9]{8}[A-Z]$/.test(s) || /^[XYZ][0-9]{7}[A-Z]$/.test(s)) ok = t.charAt(Number((p < 0 ? s.charAt(0) : String(p)) + s.substr(1, 7)) % 23) == s.charAt(8);
                else if (/^[A-Z][0-9]{7}[0-9A-J]$/.test(s)) {
                  for (var i = 1, n = 0; i < 8; i++) { var d = Number(s.charAt(i)) * (i % 2 == 1 ? 2 : 1); n += d > 9 ? d - 9 : d; }
                  var c = (10 - n % 10) % 10; ok = s.charAt(8) == String(c) || s.charAt(8) == "JABCDEFGHI".charAt(c);
                }
                if (!ok && /^[KLM][0-9]{7}[A-Z]$/.test(s)) ok = t.charAt(Number(s.substr(1, 7)) % 23) == s.charAt(8);
                """,
            RuleKind.Iban => """
                var ok = /^[A-Z]{2}[0-9]{2}[A-Z0-9]{11,30}$/.test(s), r = 0;
                for (var i = 0, u = s.substr(4) + s.substr(0, 4); ok && i < u.length; i++) { var c = u.charCodeAt(i); r = c < 58 ? (r * 10 + c - 48) % 97 : (r * 100 + c - 55) % 97; }
                ok = ok && r == 1;
                """,
            RuleKind.PostCode => "var ok = /^(0[1-9]|[1-4][0-9]|5[0-2])[0-9]{3}$/.test(s);",
            RuleKind.Email => "var ok = /^[^\\s@]+@[^\\s@.]+(\\.[^\\s@.]+)+$/.test(event.value);",
            _ => null
        };
        if (check is not null)
            return ($"/* check:{Code(Kind)} */\nif (event.value) {{\nvar s = String(event.value).toUpperCase().replace(/[\\s.\\-]/g, \"\");\n{check.ReplaceLineEndings("\n")}\nif (!ok) {{ app.alert({FormService.Quoted(Problem(Kind == RuleKind.Email ? "x" : "?")!)}); event.rc = false; }}\n}}", null);
        return Kind switch
        {
            RuleKind.Range when Min is not null || Max is not null => ($"AFRange_Validate({(Min is null ? "false" : "true")}, {Num(Min)}, {(Max is null ? "false" : "true")}, {Num(Max)});", null),
            RuleKind.Mask when Mask.Length > 0 => (null, $"AFSpecial_KeystrokeEx({FormService.Quoted(Mask)});"),
            _ => (null, null)
        };
    }

    private static string Code(RuleKind kind) => kind switch { RuleKind.SpanishId => "nif", RuleKind.Iban => "iban", RuleKind.PostCode => "cp", _ => "email" };

    /// <summary>La comprobación que trae una casilla, si es de las que se entienden.</summary>
    public static FormRule? Read(string? validate, string? keystroke)
    {
        if (validate is { Length: < 20_000 })
        {
            if (Ours().Match(validate) is { Success: true } own)
                foreach (RuleKind kind in (RuleKind[])[RuleKind.SpanishId, RuleKind.Iban, RuleKind.PostCode, RuleKind.Email]) if (own.Groups[1].Value == Code(kind)) return new(kind);
            if (InRange().Match(validate) is { Success: true } range)
            {
                double? Limit(int on) => range.Groups[on].Value == "true" && double.TryParse(range.Groups[on + 1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;
                if (Limit(1) is not null || Limit(3) is not null) return new(RuleKind.Range, Limit(1), Limit(3));
            }
        }
        return keystroke is { Length: < 2000 } && ByMask().Match(keystroke) is { Success: true } mask ? new(RuleKind.Mask, Mask: FormService.FromScript(mask.Groups[1].Value)) : null;
    }

    [GeneratedRegex(@"^(0[1-9]|[1-4][0-9]|5[0-2])[0-9]{3}$")] private static partial Regex Post();
    [GeneratedRegex(@"^[^\s@]+@[^\s@.]+(\.[^\s@.]+)+$")] private static partial Regex Mail();
    [GeneratedRegex(@"^\s*/\* check:(\w+) \*/")] private static partial Regex Ours();
    [GeneratedRegex(@"^\s*AFRange_Validate\(\s*(true|false)\s*,\s*""?([-+.\d]*)""?\s*,\s*(true|false)\s*,\s*""?([-+.\d]*)""?\s*\)\s*;?\s*$")] private static partial Regex InRange();
    [GeneratedRegex(@"^\s*AFSpecial_KeystrokeEx\(\s*""((?:[^""\\]|\\.){1,100})""\s*\)\s*;?\s*$")] private static partial Regex ByMask();
}
