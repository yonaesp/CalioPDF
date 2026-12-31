using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

// Los textos de la app y sus traducciones.
//   Idiomas sacar <raíz> <salida.json>     todos los textos del código, con su fichero, su uso y si van en T(...)
//   Idiomas claves <raíz> <salida.json>    lo que tiene que llevar cada tabla
//   Idiomas mirar <raíz>                   falla si hay un texto a la vista sin T(...), uno que ninguna regla de usos.txt decide, o algo mal en una tabla (Tables.cs)
//   Idiomas envolver <raíz>                pone T(...) donde falta
if (args is not [string order, string root, ..]) { Console.WriteLine("sacar <raíz> <salida.json> | mirar <raíz> | envolver <raíz>"); return 2; }
var code = Code.Open(root);
switch (order)
{
    case "sacar":
        var all = code.Texts().ToList();
        File.WriteAllText(args[2], JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        Console.WriteLine($"{all.Count} textos, {all.Count(t => t.Wrapped)} con T(...)");
        return 0;
    case "claves":
        // Lo que tiene que llevar cada tabla, con dónde sale y qué va en cada hueco.
        var keys = code.Texts().Where(t => t.Wrapped || Rules.IsKey(t)).GroupBy(t => t.Key)
            .Select(g => new { g.Key, Where = g.Select(t => $"{Path.GetFileNameWithoutExtension(t.File)}:{t.Line} {t.Use}").Distinct().ToList(), Holes = g.First().Holes }).ToList();
        File.WriteAllText(args[2], JsonSerializer.Serialize(keys, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        Console.WriteLine($"{keys.Count} claves");
        return 0;
    case "mirar":
    {
        var texts = code.Texts().ToList();
        var bad = texts.Select(t => (t, Says: Rules.Of(t))).Where(x => x.Says != Verdict.Fine).ToList();
        foreach (var g in bad.GroupBy(x => (x.Says, File: Path.GetFileName(x.t.File), x.t.Use)))
            Console.WriteLine($"{(g.Key.Says switch { Verdict.Missing => "SIN T", Verdict.Extra => "SOBRA T", _ => "SIN DECIDIR" })}  {g.Key.File}:{g.First().t.Line} | {g.Key.Use} | {string.Join(" ¦ ", g.Select(x => x.t.Key.Replace("\n", "\\n")).Distinct().Take(4).Select(k => k.Length > 40 ? k[..40] : k))}");
        Console.WriteLine(bad.Count == 0 ? "bien    todos los textos a la vista van en T(...)" : $"FALLO: {bad.Count(b => b.Says == Verdict.Missing)} sin T(...), {bad.Count(b => b.Says == Verdict.Extra)} con T(...) de más y {bad.Count(b => b.Says == Verdict.Unknown)} sin decidir");
        foreach (string joined in code.Joined()) { Console.WriteLine($"JUNTO   {joined} | lo que lleva dentro es const: el compilador lo junta y no se encuentra en las tablas"); bad.Add(default); }
        var tables = Tables.Problems(root, texts.Where(t => t.Wrapped || Rules.IsKey(t)).Select(t => t.Key).ToHashSet());
        foreach (string problem in tables) Console.WriteLine(problem);
        Console.WriteLine(tables.Count == 0 ? $"bien    las tablas de {string.Join(", ", Tables.Languages)}" : $"FALLO: {tables.Count} en las tablas");
        return bad.Count == 0 && tables.Count == 0 ? 0 : 1;
    }
    case "envolver":
    {
        int done = 0;
        foreach (var file in code.Texts().Where(t => Rules.Of(t) == Verdict.Missing).GroupBy(t => t.File))
        {
            string path = Path.Combine(root, file.Key), text = File.ReadAllText(path);
            bool mark = File.ReadAllBytes(path) is [0xEF, 0xBB, 0xBF, ..];
            var cuts = file.SelectMany(t => new[] { (At: t.Start, Put: "T("), (At: t.Start + t.Length, Put: ")") }).OrderByDescending(c => c.At).ThenBy(c => c.Put == ")" ? 1 : 0).ToList();
            foreach (var (at, put) in cuts) text = text.Insert(at, put);
            File.WriteAllText(path, text, new UTF8Encoding(mark));
            done += file.Count();
        }
        foreach (var file in Code.Open(root).Texts().Where(t => Rules.Of(t) == Verdict.Extra).GroupBy(t => t.File))
        {
            string path = Path.Combine(root, file.Key), text = File.ReadAllText(path);
            bool mark = File.ReadAllBytes(path) is [0xEF, 0xBB, 0xBF, ..];
            foreach (var t in file.OrderByDescending(t => t.Start))
                if (t.Start > 1 && text[(t.Start - 2)..t.Start] == "T(" && text[t.Start + t.Length] == ')') { text = text.Remove(t.Start + t.Length, 1).Remove(t.Start - 2, 2); done++; }
            File.WriteAllText(path, text, new UTF8Encoding(mark));
        }
        Console.WriteLine($"{done} cambiados");
        return 0;
    }
}
return 2;

internal enum Verdict { Fine, Missing, Unknown, Extra }

/// <summary>Lo que dice usos.txt de cada texto.</summary>
internal static partial class Rules
{
    private static readonly List<(char Kind, System.Text.RegularExpressions.Regex Use)> All = [.. File.ReadLines(Path.Combine(AppContext.BaseDirectory, "usos.txt"))
        .Where(l => l.Length > 2 && l[0] is '+' or '-' or 'k' or 'q' && l[1] == ' ').Select(l => (l[0], new System.Text.RegularExpressions.Regex(l[2..], System.Text.RegularExpressions.RegexOptions.CultureInvariant)))];

    public static char Kind(Found t)
    {
        string where = $"{Path.GetFileName(t.File)} | {t.Use}";
        foreach (var (kind, use) in All) if (use.IsMatch(where)) return kind;
        return '?';
    }

    /// <summary>La raya de «_Archivo», la de la letra del menú, no deja ver dónde empieza la palabra: se quita antes.</summary>
    private static bool HasWords(string key) => Words().IsMatch(Holes().Replace(key, " ").Replace("_", ""));

    public static bool IsKey(Found t) => Kind(t) == 'k' && HasWords(t.Key);

    public static Verdict Of(Found t)
    {
        if (t.Wrapped) return Kind(t) == 'q' ? Verdict.Fine : Kind(t) == '-' || !HasWords(t.Key) ? Verdict.Extra : Verdict.Fine;
        if (!HasWords(t.Key)) return Verdict.Fine;
        return Kind(t) switch { '-' or 'k' or 'q' => Verdict.Fine, '+' => Verdict.Missing, _ => Spanish().IsMatch(t.Key) ? Verdict.Unknown : Verdict.Fine };
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"(?<!\{)\{\d+(,-?\d+)?(:[^}]*)?\}")] private static partial System.Text.RegularExpressions.Regex Holes();
    /// <summary>Algo que traducir: una palabra que no sea solo una unidad o un nombre propio.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"(?!\b(?:MB|KB|cm|mm|pt|ppp|PDF|PNG|JPG|TIFF|SVG|CSV|RTF|XFDF|FDF|px|bytes|png|jpg|jpeg|pdf|docx|pptx|xlsx|epub|rtf|txt|html|tif|Ctrl|Alt|Esc|Tab|F\d+|[A-Z]|A\d)\b)\b\p{L}+")] private static partial System.Text.RegularExpressions.Regex Words();
    [System.Text.RegularExpressions.GeneratedRegex(@"[áéíóúñ¿¡«»…]|^\s*[A-Z][a-z]{2,}|[a-z]{2,}[,.:;]? [a-z]+(?![^ ]*[=<>/\\])")] private static partial System.Text.RegularExpressions.Regex Spanish();
}

/// <summary>Un texto del código: su clave (con {0} en los huecos), dónde está y a qué va a parar.</summary>
internal sealed record Found(string File, int Line, int Start, int Length, string Key, string Use, bool Wrapped, bool Hole, IReadOnlyList<string> Holes);

internal sealed class Code
{
    private readonly CSharpCompilation _core, _app;
    private readonly string _root;

    private Code(string root, CSharpCompilation core, CSharpCompilation app) => (_root, _core, _app) = (root, core, app);

    public static Code Open(string root)
    {
        var options = new CSharpParseOptions(LanguageVersion.Latest);
        SyntaxTree Parse(string path) => CSharpSyntaxTree.ParseText(File.ReadAllText(path), options, path, Encoding.UTF8);
        IEnumerable<string> Sources(string folder) => Directory.EnumerateFiles(Path.Combine(root, folder), "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains("/bin/") && !p.Contains("/obj/Debug") && !p.Contains("/obj/Release/net10.0/linux") && !p.Contains("/obj/Release/net10.0/win") && !p.Contains("/obj/Release/net10.0/osx")
                && (!p.Contains("/obj/") || p.EndsWith(".GlobalUsings.g.cs", StringComparison.Ordinal))).Order(StringComparer.Ordinal);
        string bin = Path.Combine(root, "src/CalioPdf.App/bin/Release/net10.0"), runtime = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        List<MetadataReference> references = [.. Directory.EnumerateFiles(runtime, "*.dll").Concat(Directory.EnumerateFiles(bin, "*.dll")).Where(Managed).GroupBy(Path.GetFileName).Select(g => g.First())
            .Where(p => Path.GetFileName(p) is not ("CalioPDF.dll" or "CalioPdf.Core.dll")).Select(p => MetadataReference.CreateFromFile(p))];
        var core = CSharpCompilation.Create("CalioPdf.Core", Sources("src/CalioPdf.Core").Select(Parse), references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true, nullableContextOptions: NullableContextOptions.Enable));
        var app = CSharpCompilation.Create("CalioPDF", Sources("src/CalioPdf.App").Select(Parse), [.. references, core.ToMetadataReference()], new CSharpCompilationOptions(OutputKind.WindowsApplication, allowUnsafe: true, nullableContextOptions: NullableContextOptions.Enable));
        return new Code(root, core, app);

        static bool Managed(string path)
        {
            try { System.Reflection.AssemblyName.GetAssemblyName(path); return true; }
            catch (Exception e) when (e is BadImageFormatException or FileLoadException) { return false; }
        }
    }

    public IEnumerable<Found> Texts()
    {
        foreach (var compilation in new[] { _core, _app })
            foreach (var tree in compilation.SyntaxTrees.Where(t => !t.FilePath.Contains("/obj/")))
            {
                var model = compilation.GetSemanticModel(tree);
                string file = Path.GetRelativePath(_root, tree.FilePath);
                foreach (var node in tree.GetRoot().DescendantNodes())
                {
                    if (node is not (LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } or InterpolatedStringExpressionSyntax)) continue;
                    var expression = (ExpressionSyntax)node;
                    // T("Carta", "escrito"): el segundo no es un texto, sino en qué sentido va el primero.
                    var pair = expression.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Arguments.Count: 2, Parent: InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: "T" } } } two } ? two.Arguments : default;
                    if (pair.Count == 2 && pair[1].Expression == expression) continue;
                    string key = KeyOf(expression) + (pair.Count == 2 ? "|" + KeyOf(pair[1].Expression) : "");
                    if (!key.Any(char.IsLetter)) continue;
                    var (use, wrapped) = UseOf(expression, model);
                    yield return new Found(file, tree.GetLineSpan(node.Span).StartLinePosition.Line + 1, node.SpanStart, node.Span.Length, key, use, wrapped, node.Ancestors().OfType<InterpolationSyntax>().Any(),
                        node is InterpolatedStringExpressionSyntax whole ? [.. whole.Contents.OfType<InterpolationSyntax>().Select(h => h.Expression.ToString())] : []);
                }
            }
    }

    /// <summary>Los T($"… {Constante}") que el compilador convierte en un texto sin huecos.</summary>
    public IEnumerable<string> Joined() =>
        from compilation in new[] { _core, _app }
        from tree in compilation.SyntaxTrees.Where(t => !t.FilePath.Contains("/obj/"))
        let model = compilation.GetSemanticModel(tree)
        from text in tree.GetRoot().DescendantNodes().OfType<InterpolatedStringExpressionSyntax>()
        where text.Contents.OfType<InterpolationSyntax>().Any() && text.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: "T" } } } } && model.GetConstantValue(text).HasValue
        select $"{Path.GetFileName(tree.FilePath)}:{tree.GetLineSpan(text.Span).StartLinePosition.Line + 1} {text}";

    public static string KeyOf(ExpressionSyntax expression)
    {
        if (expression is LiteralExpressionSyntax literal) return literal.Token.ValueText;
        var key = new StringBuilder();
        int hole = 0;
        foreach (var part in ((InterpolatedStringExpressionSyntax)expression).Contents)
            if (part is InterpolatedStringTextSyntax text) key.Append(text.TextToken.ValueText.Replace("{{", "{").Replace("}}", "}").Replace("{", "{{").Replace("}", "}}"));
            else if (part is InterpolationSyntax value)
                key.Append('{').Append(hole++).Append(value.AlignmentClause is { } a ? "," + a.Value : "").Append(value.FormatClause is { } f ? ":" + f.FormatStringToken.ValueText : "").Append('}');
        return key.ToString();
    }

    /// <summary>A qué va a parar un texto: el parámetro que lo recibe, la propiedad, la comparación…</summary>
    private static (string Use, bool Wrapped) UseOf(ExpressionSyntax expression, SemanticModel model)
    {
        SyntaxNode node = expression;
        bool wrapped = false, inside = false;
        string path = "";
        while (true)
        {
            SyntaxNode? parent = node.Parent;
            switch (parent)
            {
                case ParenthesizedExpressionSyntax: case CastExpressionSyntax: case PostfixUnaryExpressionSyntax: break;
                case ConditionalExpressionSyntax c when c.Condition != node: path = "?" + path; break;
                case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression or (int)SyntaxKind.CoalesceExpression }: path = "+" + path; break;
                case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.EqualsExpression or (int)SyntaxKind.NotEqualsExpression } b: return ("== " + (b.Left == node ? b.Right : b.Left).ToString().Split('\n')[0], wrapped);
                case ConstantPatternSyntax: return ("is " + Owner(parent), wrapped);
                case CaseSwitchLabelSyntax: return ("case", wrapped);
                case SwitchExpressionArmSyntax arm when arm.Expression == node: path = "=>" + path; node = parent.Parent!; continue;
                case ExpressionElementSyntax: case CollectionExpressionSyntax: case InitializerExpressionSyntax: case ArrayCreationExpressionSyntax: case ImplicitArrayCreationExpressionSyntax: path = "[]" + path; break;
                case TupleExpressionSyntax: break;
                case ArgumentSyntax { Parent: TupleExpressionSyntax tuple } part: path = $"({tuple.Arguments.IndexOf(part)})" + path; node = tuple; continue;
                case ArgumentSyntax { Parent.Parent: { } call } argument:
                    var symbol = model.GetSymbolInfo(call).Symbol ?? model.GetSymbolInfo(call).CandidateSymbols.FirstOrDefault();
                    if (symbol is IMethodSymbol { Name: "T", ContainingType.Name: "Texts" }) { wrapped |= !inside; node = call; continue; }
                    string into = "?";
                    if (argument.Parent is BaseArgumentListSyntax list)
                    {
                        int at = list.Arguments.IndexOf(argument);
                        var parameters = (symbol as IMethodSymbol)?.Parameters ?? (symbol as IPropertySymbol)?.Parameters ?? [];
                        into = argument.NameColon?.Name.ToString() ?? (parameters.Length == 0 ? "?" : parameters[Math.Min(at, parameters.Length - 1)].Name);
                    }
                    string name = symbol is IMethodSymbol { MethodKind: MethodKind.Constructor } made ? "new " + made.ContainingType.Name : symbol is null ? call.ToString().Split('(', '\n')[0] : symbol.ContainingType?.Name + "." + symbol.Name;
                    return ($"{name}({into}){path}", wrapped);
                case AssignmentExpressionSyntax a when a.Right == node: return ($"= {Last(a.Left)}{path}", wrapped);
                case EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax v }:
                    bool constant = v.Parent?.Parent is LocalDeclarationStatementSyntax { IsConst: true } || v.Parent?.Parent is FieldDeclarationSyntax f && f.Modifiers.Any(SyntaxKind.ConstKeyword);
                    return ($"{(constant ? "const" : "var")} {v.Identifier}{path}", wrapped);
                case EqualsValueClauseSyntax { Parent: ParameterSyntax p }: return ($"default {p.Identifier}", wrapped);
                case EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax p }: return ($"prop {p.Identifier}{path}", wrapped);
                case ReturnStatementSyntax: case ArrowExpressionClauseSyntax: case YieldStatementSyntax: return ($"return {Owner(parent)}{path}", wrapped);
                case LambdaExpressionSyntax: return ($"lambda{path}", wrapped);
                case InterpolationSyntax: path = "{}" + path; inside = true; break;
                case InterpolatedStringExpressionSyntax: break;
                case AttributeArgumentSyntax: return ("attribute", wrapped);
                default: return ((parent?.Kind().ToString() ?? "?") + path, wrapped);
            }
            node = parent!;
        }
    }

    private static string Last(ExpressionSyntax left) => left switch { MemberAccessExpressionSyntax m => m.Name.ToString(), _ => left.ToString().Split('\n')[0] };

    private static string Owner(SyntaxNode node) => node.Ancestors().Select(a => a switch
    {
        MethodDeclarationSyntax m => m.Identifier.ToString(), LocalFunctionStatementSyntax l => l.Identifier.ToString(), PropertyDeclarationSyntax p => p.Identifier.ToString(), ConstructorDeclarationSyntax => "ctor", _ => null
    }).FirstOrDefault(n => n is not null) ?? "?";
}
