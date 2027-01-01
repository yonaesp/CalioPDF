using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CalioPdf.Core.Forms;

/// <summary>La cuenta de una casilla escrita a mano: <c>(cantidad * precio) - descuento</c>. Se guarda como lo hace Acrobat en su «notación simplificada»,
/// con la cuenta en un comentario y su JavaScript detrás; aquí se lee el comentario y el JavaScript no se ejecuta nunca.</summary>
public sealed partial class Formula
{
    private const int MostLetters = 2000;

    private abstract record Node;
    private sealed record Value(double Number) : Node;
    private sealed record Field(string Name) : Node;
    private sealed record Minus(Node Of) : Node;
    private sealed record Pair(char Sign, Node Left, Node Right) : Node;

    private readonly Node _root;
    private Formula(Node root) => _root = root;

    /// <summary>Las casillas que entran en la cuenta.</summary>
    public IReadOnlyList<string> Names { get { var found = new List<string>(); Collect(_root, found); return found; } }

    private static void Collect(Node node, List<string> found)
    {
        if (node is Field f && !found.Contains(f.Name)) found.Add(f.Name);
        else if (node is Minus m) Collect(m.Of, found);
        else if (node is Pair p) { Collect(p.Left, found); Collect(p.Right, found); }
    }

    /// <summary>La misma cuenta con una casilla que ha cambiado de nombre.</summary>
    public Formula With(string from, string to)
    {
        return new(Change(_root));
        Node Change(Node node)
        {
            Limits.Deep();
            return node switch { Field f when f.Name == from => new Field(to), Minus m => new Minus(Change(m.Of)), Pair p => new Pair(p.Sign, Change(p.Left), Change(p.Right)), _ => node };
        }
    }

    // ───────────────────────── Leer ─────────────────────────

    /// <param name="names">Las casillas que hay: sus nombres pueden llevar espacios y signos, y solo así se sabe dónde acaban.</param>
    /// <param name="problem">Qué no se entiende, ya escrito para la persona.</param>
    /// <param name="stored">Viene del PDF, donde los decimales van con punto: «1.625» no son mil seiscientos.</param>
    public static Formula? Parse(string text, IReadOnlyCollection<string> names, out string problem, bool stored = false)
    {
        problem = "";
        if (text.Length > MostLetters) { problem = T("la fórmula es demasiado larga."); return null; }
        var reader = new Reader(text, names, !stored && CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator == ",");
        try
        {
            Node root = reader.Sum();
            return reader.AtEnd ? new Formula(root) : throw new FormatException(reader.Rest);
        }
        catch (FormatException e)
        {
            problem = e.Message.Length == 0 ? T("la fórmula está sin acabar.") : T($"no entiendo la fórmula a partir de «{(e.Message.Length > 30 ? e.Message[..30] + "…" : e.Message)}». Usa los nombres de las casillas, números y + - * / ( ).");
            return null;
        }
    }

    private sealed class Reader(string text, IReadOnlyCollection<string> names, bool thousands)
    {
        // Los más largos primero: «Total IVA» antes que «Total».
        private readonly string[] _names = [.. names.Where(n => n.Length > 0).OrderByDescending(n => n.Length)];
        private int _at;

        public string Rest { get { Skip(); return text[_at..].Trim(); } }
        public bool AtEnd { get { Skip(); return _at >= text.Length; } }
        private void Skip() { while (_at < text.Length && char.IsWhiteSpace(text[_at])) _at++; }

        private bool Takes(string signs, out char sign)
        {
            Skip();
            sign = _at < text.Length && signs.Contains(text[_at]) ? text[_at] : '\0';
            if (sign != '\0') _at++;
            return sign != '\0';
        }

        public Node Sum()
        {
            Limits.Deep();
            Node left = Product();
            while (Takes("+-−", out char sign)) left = new Pair(sign == '+' ? '+' : '-', left, Product());
            return left;
        }

        private Node Product()
        {
            Node left = One();
            while (Takes("*×·/÷:", out char sign)) left = new Pair(sign is '*' or '×' or '·' ? '*' : '/', left, One());
            return left;
        }

        private Node One()
        {
            Limits.Deep();
            if (Takes("-−", out _)) return new Minus(One());
            if (Takes("+", out _)) return One();
            Node made;
            if (Takes("(", out _))
            {
                made = Sum();
                if (!Takes(")", out _)) throw new FormatException(Rest);
            }
            else made = Name(Number() is null) ?? Amount() ?? throw new FormatException(Rest);
            while (Takes("%", out _)) made = new Pair('/', made, new Value(100));
            return made;
        }

        /// <summary>El nombre de una casilla. Si lo que viene es un número, solo cuenta cuando el nombre es más largo que él: «2º plazo».</summary>
        private Node? Name(bool any)
        {
            Skip();
            int digits = Number() is { } n ? n.Length : 0;
            foreach (string name in _names)
                if (Same(name) is > 0 and int length && (any || length > digits)) { _at += length; return new Field(name); }
            // Con mayúsculas cambiadas, si no hay duda de cuál es.
            string[] alike = [.. _names.Where(n => Same(n, ignoreCase: true) > 0)];
            if (alike.Length > 0 && (any || alike[0].Length > digits) && alike.Count(a => a.Length == alike[0].Length) == 1) { _at += Same(alike[0], ignoreCase: true); return new Field(alike[0]); }
            return null;
        }

        /// <summary>Cuánto ocupa aquí ese nombre, o 0. Acrobat pone una barra delante de los espacios y los signos.</summary>
        private int Same(string name, bool ignoreCase = false)
        {
            int at = _at;
            foreach (char c in name)
            {
                if (at < text.Length && text[at] == '\\' && c != '\\') at++;
                if (at >= text.Length || text[at] != c && !(ignoreCase && char.ToUpperInvariant(text[at]) == char.ToUpperInvariant(c))) return 0;
                at++;
            }
            // «Base» no es el principio de «Base2».
            return at < text.Length && char.IsLetterOrDigit(name[^1]) && (char.IsLetterOrDigit(text[at]) || text[at] is '_' or '\\') ? 0 : at - _at;
        }

        private string? Number()
        {
            Skip();
            if (thousands && Thousands().Match(text, _at) is { Success: true } big && big.Index == _at) return big.Value;
            Match m = Figure().Match(text, _at);
            return m.Success && m.Index == _at ? m.Value : null;
        }

        private Value? Amount()
        {
            if (Number() is not { } written) return null;
            _at += written.Length;
            return new Value(double.Parse((thousands && Thousands().IsMatch(written) ? written.Replace(".", "") : written).Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture));
        }
    }

    // ───────────────────────── Calcular ─────────────────────────

    /// <summary>El resultado, o null si no sale un número (una división entre cero). Una casilla vacía o con letras vale cero, como en Acrobat.</summary>
    public double? Result(Func<string, double?> of) => Of(_root, of) is var made && double.IsFinite(made) ? made : null;

    private static double Of(Node node, Func<string, double?> of)
    {
        Limits.Deep();
        return node switch
        {
            Value v => v.Number,
            Field f => of(f.Name) ?? 0,
            Minus m => -Of(m.Of, of),
            Pair { Sign: '+' } p => Of(p.Left, of) + Of(p.Right, of),
            Pair { Sign: '-' } p => Of(p.Left, of) - Of(p.Right, of),
            Pair { Sign: '*' } p => Of(p.Left, of) * Of(p.Right, of),
            Pair p => Of(p.Left, of) / Of(p.Right, of),
            _ => double.NaN
        };
    }

    // ───────────────────────── Escribir ─────────────────────────

    /// <summary>Como se le enseña a la persona.</summary>
    public override string ToString() => Write(_root, n => n, v => v.ToString("0.##########", CultureInfo.CurrentCulture));

    /// <summary>La orden para el PDF, igual que la escribe Acrobat: allí se puede cambiar desde su cuadro de «Calcular».</summary>
    public string Script()
    {
        // Un nombre que cierre el comentario metería lo que viene detrás como programa.
        if (Names.Any(n => n.Contains("*/", StringComparison.Ordinal) || n.Any(char.IsControl))) throw new NotSupportedException(T("una de esas casillas tiene en el nombre un signo que no vale para una fórmula."));
        static string Plain(double v) => v.ToString("0.##########", CultureInfo.InvariantCulture);
        string shown = Write(_root, n => NotPlain().Replace(n, @"\$0"), Plain), code = Write(_root, n => $"AFMakeNumber(getField({FormService.Quoted(n)}).value)", Plain);
        return $"/** BVCALC {shown} EVCALC **/ var r = {code}; event.value = isFinite(r) ? r : \"\";";
    }

    private static string Write(Node node, Func<string, string> name, Func<double, string> number)
    {
        Limits.Deep();
        string Inside(Node n, bool wrap) => wrap ? $"({Write(n, name, number)})" : Write(n, name, number);
        static bool Adds(Node n) => n is Pair { Sign: '+' or '-' };
        return node switch
        {
            Value v => number(v.Number),
            Field f => name(f.Name),
            Minus m => "-" + Inside(m.Of, m.Of is Pair or Minus),
            Pair { Sign: '+' } p => $"{Inside(p.Left, false)} + {Inside(p.Right, p.Right is Minus)}",
            Pair { Sign: '-' } p => $"{Inside(p.Left, false)} - {Inside(p.Right, Adds(p.Right) || p.Right is Minus)}",
            Pair p => $"{Inside(p.Left, Adds(p.Left))} {p.Sign} {Inside(p.Right, p.Right is Pair or Minus)}",
            _ => ""
        };
    }

    /// <summary>La cuenta que lleva una orden de Acrobat, o null si no es de estas.</summary>
    public static string? Written(string script) => script.Length <= 20_000 && Simplified().Match(script) is { Success: true } m ? m.Groups[1].Value.Trim() : null;

    // «1.000» escrito a mano son mil, como en las casillas.
    [GeneratedRegex(@"\d{1,3}(?:\.\d{3})+(?:,\d+)?(?![\d.,])")] private static partial Regex Thousands();
    [GeneratedRegex(@"\d+(?:[.,]\d+)?|[.,]\d+")] private static partial Regex Figure();
    [GeneratedRegex(@"[^\p{L}\p{N}_]")] private static partial Regex NotPlain();
    [GeneratedRegex(@"/\*\*\s*BVCALC\s(.*?)\sEVCALC\s*\*\*/", RegexOptions.Singleline)] private static partial Regex Simplified();
}
