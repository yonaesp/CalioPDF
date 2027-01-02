using CalioPdf.Core;
using System.Globalization;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Forms;
using CalioPdf.Core.Pdf;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Writing;

/// <summary>Los fallos que encontró la revisión de la 1.5.0 (docs/revision-1.5.0.md), cada uno con su caso. El número es el de la tabla.</summary>
static class Review
{
    public static void Run(Action<string, bool, string?> Check, Action<string, byte[]> Save)
    {
        FormField One(byte[] b, string name) => FormService.Read(b, hidden: true).First(f => f.Name == name);
        string Value(byte[] b, string name) => One(b, name).Value;
        FormField Text(string name, double x, double y, double w = 120, double h = 20) => new() { Name = name, Kind = FormKind.Text, Bounds = new PdfContentBounds(x, y, x + w, y + h) };
        string? Throws(Action act) { try { act(); return null; } catch (Exception e) { return e.Message; } }
        Dictionary<string, IReadOnlyList<string>> Put(params (string, string)[] all) => all.ToDictionary(a => a.Item1, a => (IReadOnlyList<string>)[a.Item2]);
        PdfDictionary Inside(byte[] b, string name, out PdfDocument document) { document = TextEditService.OpenDocument(b); return (PdfDictionary)PdfAccess.Resolve(document, new PdfIndirectReference(One(b, name).ObjectNumber, 0)); }
        // Como lo habría escrito otro programa.
        byte[] Patch(byte[] b, string name, params (string, PdfObject?)[] with)
        {
            PdfDictionary old = Inside(b, name, out PdfDocument document);
            var update = new PdfIncrementalUpdateBuilder(document);
            update.ReplaceObject(One(b, name).ObjectNumber, PdfAccess.With(old, with));
            return update.Build();
        }
        PdfDictionary Code(params (string Key, string Script)[] all) => PdfAccess.Dict([.. all.Select(a => (a.Key, (PdfObject)PdfAccess.Dict(("S", PdfAccess.N("JavaScript")), ("JS", PdfAccess.Text(a.Script)))))]);
        string Script(byte[] b, string name, string key) { PdfDictionary f = Inside(b, name, out PdfDocument d); return PdfAccess.Get(d, f, "AA") is PdfDictionary aa && PdfAccess.Get(d, aa, key) is PdfDictionary a ? PdfAccess.ReadText(PdfAccess.Get(d, a, "JS")) ?? "" : ""; }
        byte[] blank = new PdfDocumentBuilder().AddBlankPage(595, 842).AddBlankPage(595, 842).Build();

        // ── 1. Tres decimales justos no son miles ──
        byte[] sums = blank;
        double y = 760;
        foreach (string n in new[] { "Importe", "Cuota", "Total", "Cantidad", "Precio", "Coste", "Suelta" }) { sums = FormService.Add(sums, Text(n, 300, y)); y -= 30; }
        sums = FormService.SetScripts(sums, "Cuota", new(FormFormat.Money, 2, FormTotal.Formula) { Formula = "Importe * 0,21" });
        sums = FormService.SetScripts(sums, "Total", new(FormFormat.Money, 3, FormTotal.Sum) { Of = ["Importe", "Cuota"] });
        sums = FormService.SetScripts(sums, "Cantidad", new(FormFormat.Number, 3));
        sums = FormService.SetScripts(sums, "Coste", new(FormFormat.Number, 3, FormTotal.Product) { Of = ["Cantidad", "Precio"] });
        sums = FormService.Fill(sums, Put(("Importe", "12,50"), ("Cantidad", "1,234"), ("Precio", "10"), ("Suelta", "1.234")));
        Check("1: 12,50 × 0,21 son 2,625", Value(sums, "Cuota") == "2.625", Value(sums, "Cuota"));
        Check("1: y el total que la usa, 15,125", Value(sums, "Total") == "15.125", Value(sums, "Total"));
        Check("1: 1,234 × 10 son 12,34", Value(sums, "Coste") == "12.34", Value(sums, "Coste"));
        sums = FormService.Fill(sums, Put(("Precio", "20")));
        Check("1: y al cambiar otra casilla siguen bien", (Value(sums, "Cuota"), Value(sums, "Total"), Value(sums, "Cantidad"), Value(sums, "Coste")) == ("2.625", "15.125", "1.234", "24.68"), $"{Value(sums, "Cuota")} {Value(sums, "Total")} {Value(sums, "Cantidad")} {Value(sums, "Coste")}");
        byte[] big = FormService.Fill(sums, Put(("Cantidad", "1.234")));
        Check("1: escrito a mano, «1.234» son miles", Value(big, "Cantidad") == "1234" && Value(big, "Coste") == "24680", Value(big, "Cantidad") + " " + Value(big, "Coste"));
        Check("1: al ponerle formato a una casilla, lo que tenía escrito son miles", Value(FormService.SetScripts(sums, "Suelta", new(FormFormat.Number, 0)), "Suelta") == "1234", null);
        byte[] again = FormService.SetScripts(sums, "Cantidad", new(FormFormat.Number, 2));
        Check("1: al cambiar el formato de una que ya lo tenía, no", Value(again, "Cantidad") == "1.234", Value(again, "Cantidad"));
        again = FormService.Change(sums, "Cantidad", One(sums, "Cantidad") with { Border = "#FF0000" }, new(FormFormat.Number, 1));
        Check("1: ni al cambiar además su aspecto", Value(again, "Cantidad") == "1.234" && Value(again, "Coste") == "24.68", Value(again, "Cantidad") + " " + Value(again, "Coste"));
        Save("20-decimales", sums);

        // ── 1 bis. Un formulario de Estados Unidos: «1,234.50» ──
        byte[] dollars = Patch(FormService.Add(FormService.Add(blank, Text("Amount", 50, 700)), Text("Tax", 50, 660)), "Amount", ("AA", Code(("F", "AFNumber_Format(2, 0, 0, 0, \"$\", true);"), ("K", "AFNumber_Keystroke(2, 0, 0, 0, \"$\", true);"))));
        dollars = Patch(dollars, "Tax", ("AA", Code(("F", "AFNumber_Format(3, 0, 0, 0, \"$\", true);"), ("C", "AFSimple_Calculate(\"SUM\", new Array(\"Amount\"));"))));
        foreach (var (typed, kept) in new[] { ("1,234", "1234"), ("1,234.5", "1234.5"), ("$1,234.50", "1234.5"), ("2.625", "2.625"), ("12,5", "12.5") })
        {
            byte[] filled = FormService.Fill(dollars, "Amount", typed);
            Check($"1: en una casilla de «1,234.50», «{typed}»", Value(filled, "Amount") == kept && Value(filled, "Tax") == kept, $"{Value(filled, "Amount")} {Value(filled, "Tax")}");
        }

        // ── 6. Lo que guarda cada opción ──
        PdfArray Pairs(params (string, string)[] all) => new(all.Select(a => (PdfObject)new PdfArray([PdfAccess.Text(a.Item1), PdfAccess.Text(a.Item2)])));
        byte[] lists = FormService.Add(FormService.Add(blank, Text("País", 50, 700) with { Kind = FormKind.Combo, Options = [("España", "España"), ("Francia", "Francia")] }), Text("Zonas", 50, 560, 120, 80) with { Kind = FormKind.List, Options = [("a", "a"), ("b", "b"), ("c", "c")] });
        lists = Patch(lists, "País", ("Opt", Pairs(("ES", "España"), ("FR", "Francia"))), ("V", PdfAccess.Text("ES")), ("DV", PdfAccess.Text("FR")));
        lists = Patch(lists, "Zonas", ("Opt", Pairs(("N", "Norte"), ("S", "Sur"), ("E", "Este"))), ("V", new PdfArray([PdfAccess.Text("N"), PdfAccess.Text("E")])), ("Ff", new PdfInteger(1 << 21 | 1 << 26)));
        foreach (var (what, change) in new (string, Func<FormField, FormField>)[] { ("la ayuda", f => f with { Tooltip = "Ayuda nueva" }), ("el color", f => f with { Fill = "#FFFFCC" }), ("el nombre", f => f with { Name = "N" + f.Name }), ("el sitio", f => f with { Bounds = new PdfContentBounds(f.Bounds.Left + 20, f.Bounds.Bottom, f.Bounds.Right + 40, f.Bounds.Top) }) })
        {
            FormField a = One(lists, "País"), b = One(lists, "Zonas");
            FormField c = One(FormService.Change(lists, "País", change(a), null), change(a).Name), d = One(FormService.Change(lists, "Zonas", change(b), null), change(b).Name);
            Check($"6: al cambiar {what}, el desplegable guarda lo mismo", c.Value == "ES" && c.Default == "FR" && c.Options.SequenceEqual([("ES", "España"), ("FR", "Francia")]), $"{c.Value} {c.Default} {string.Join(",", c.Options)}");
            Check($"6: y la lista, sus dos elegidas", d.MultiSelect && d.Values.Order().SequenceEqual(["E", "N"]) && d.Options.SequenceEqual([("N", "Norte"), ("S", "Sur"), ("E", "Este")]), $"{d.MultiSelect} {string.Join(",", d.Values)} {string.Join(",", d.Options)}");
        }
        byte[] copied = FormService.Repeat(FormService.Repeat(lists, "País", 0, [(1, new PdfContentBounds(50, 700, 170, 720)), (1, new PdfContentBounds(50, 660, 170, 680))], false), "Zonas", 0, [(1, new PdfContentBounds(50, 500, 170, 580))], false);
        Check("6: las copias guardan lo mismo", FormService.Read(copied).Where(f => f.Page == 1 && f.Kind == FormKind.Combo).ToArray() is { Length: 2 } cs && cs.All(f => f.Options[0] == ("ES", "España") && f.Value == "") && FormService.Read(copied).Single(f => f.Page == 1 && f.Kind == FormKind.List) is { MultiSelect: true } cl && cl.Options[2] == ("E", "Este"), null);
        Check("6: y se pueden rellenar", Value(FormService.Fill(copied, "País2", "FR"), "País2") == "FR", null);
        Save("21-listas", FormService.Change(lists, "Zonas", One(lists, "Zonas") with { Fill = "#FFFFCC" }, null));

        // ── 7. Un botón con imagen ──
        byte[] pressed = FormService.Add(blank, Text("Logo", 50, 700, 80, 40) with { Kind = FormKind.Button, Caption = "Ir", Action = new(ActionKind.Web, Address: "https://ejemplo.com/") });
        PdfObject face = PdfAccess.Get(Out(pressed, out PdfDocument pd), (PdfDictionary)PdfAccess.Get(pd, Inside(pressed, "Logo", out _), "AP")!, "N") is not null ? ((PdfDictionary)PdfAccess.Get(pd, Inside(pressed, "Logo", out _), "AP")!)[PdfAccess.N("N")] : PdfNull.Instance;
        pressed = Patch(pressed, "Logo", ("MK", PdfAccess.Dict(("CA", PdfAccess.Text("Ir")), ("TP", new PdfInteger(1)), ("I", face))));
        static PdfDocument Out(byte[] b, out PdfDocument d) => d = TextEditService.OpenDocument(b);
        bool Icon(byte[] b, string name) { PdfDictionary f = Inside(b, name, out PdfDocument d); return PdfAccess.Get(d, f, "MK") is PdfDictionary m && PdfAccess.Get(d, m, "I") is not null && PdfAccess.Get(d, f, "AP") is not null; }
        FormField logo = One(pressed, "Logo") with { Action = new(ActionKind.Web, Address: "https://ejemplo.com/") };
        foreach (var (what, to) in new[] { ("la ayuda", logo with { Tooltip = "Otra" }), ("el nombre", logo with { Name = "Logo2" }), ("lo que hace", logo with { Action = new(ActionKind.Print) }), ("el sitio", logo with { Bounds = new PdfContentBounds(60, 600, 140, 640) }) })
        {
            byte[] made = FormService.Change(pressed, "Logo", to, null);
            FormField now = One(made, to.Name);
            Check($"7: al cambiar {what}, el botón conserva su imagen", Icon(made, to.Name) && FormService.ActionOf(TextEditService.OpenDocument(made), now) == to.Action && now.Tooltip == (to.Tooltip.Length > 0 ? to.Tooltip : to.Name) && Math.Abs(now.Bounds.Left - to.Bounds.Left) < 0.01, $"{now.Tooltip} {FormService.ActionOf(TextEditService.OpenDocument(made), now)}");
        }
        Check("7: y su aspecto no se toca sin decirlo", Throws(() => FormService.Change(pressed, "Logo", logo with { Fill = "#FF0000" }, null)) is { } said && said.Contains("imagen"), null);

        // ── 10. El formato de otro programa ──
        FormScripts american = FormService.ReadScripts(dollars, "Amount");
        Check("10: un formato con dólares es de otro", american is { Own: true, Format: FormFormat.Number }, $"{american}");
        byte[] helped = FormService.Change(dollars, "Amount", One(dollars, "Amount") with { Tooltip = "Cuánto" }, null);
        Check("10: y se queda como está", Script(helped, "Amount", "F").Contains("\"$\"") && One(helped, "Amount").Tooltip == "Cuánto", Script(helped, "Amount", "F"));
        helped = FormService.Change(dollars, "Amount", One(dollars, "Amount") with { Fill = "#FFFFCC" }, null);
        Check("10: también al cambiar su aspecto", Script(helped, "Amount", "F").Contains("\"$\"") && Script(helped, "Amount", "K").Contains("\"$\""), Script(helped, "Amount", "F"));
        foreach (FormScripts mine in new FormScripts[] { new(FormFormat.Number), new(FormFormat.Money, 3), new(FormFormat.Percent, 1), new(FormFormat.Date) })
            Check($"10: el nuestro de {mine.Format} se entiende", FormService.ReadScripts(FormService.SetScripts(blank is var b0 ? FormService.Add(b0, Text("A", 50, 700)) : b0, "A", mine), "A") is { Own: false } r && r.Format == mine.Format && (mine.Format == FormFormat.Date || r.Decimals == mine.Decimals), null);
        byte[] dated = Patch(FormService.Add(blank, Text("Day", 50, 700)), "Day", ("AA", Code(("F", "AFDate_FormatEx(\"mm/dd/yyyy\");"))));
        Check("10: una fecha con el mes delante es de otro", FormService.ReadScripts(dated, "Day").Own, null);

        // ── 13. Una orden mal escrita no deja sin formulario ──
        byte[] odd = Patch(FormService.Add(FormService.Add(blank, Text("Código", 50, 700)), Text("Otra", 50, 660)), "Código", ("AA", Code(("K", "AFSpecial_KeystrokeEx(\"\\q99\");"), ("F", "AFNumber_Format(2, 2, 0, 0, \"\\q\", false);"))));
        Check("13: una máscara mal escrita no quita las demás casillas", Throws(() => FormService.Read(odd)) is null && FormService.Read(odd).Count == 2, Throws(() => FormService.Read(odd)));
        Check("13: y se rellenan las dos", Throws(() => odd = FormService.Fill(odd, Put(("Código", "3"), ("Otra", "b")))) is null && Value(odd, "Otra") == "b", Throws(() => FormService.Fill(odd, Put(("Código", "3"), ("Otra", "b")))));
        Check("13: las letras con su código", FormService.ReadScripts(Patch(FormService.Add(blank, Text("E", 50, 700)), "E", ("AA", Code(("F", "AFNumber_Format(2, 2, 0, 0, \" \\u20ac\", false);")))), "E") is { Own: false, Format: FormFormat.Money }, null);

        // ── 14. «1.000» en una fórmula ──
        CultureInfo before = CultureInfo.CurrentCulture;
        foreach (var (culture, language, text, result) in new[] { ("es-ES", "es", "2 * 1.000", 2000.0), ("es-ES", "es", "1.234.567,5 + 0", 1234567.5), ("es-ES", "es", "1.5 * 2", 3), ("es-ES", "es", "1,625 * 2", 3.25), ("en-US", "en", "1.625 * 2", 3.25), ("de-DE", "de", "1.000", 1000),
            // La app en un idioma y el equipo en otra región: lo que se enseña tiene que volver a leerse igual.
            ("es-MX", "es", "1.625 * 2", 3.25), ("es-ES", "en", "1.625 * 2", 3.25), ("en-US", "es", "1,625 * 2", 3.25), ("en-US", "de", "1,625 * 2", 3.25), ("es-MX", "es", "1,625", 1.625) })
        {
            Texts.UseRegion(CultureInfo.GetCultureInfo(culture)); Texts.Use(language);
            Formula? made = Formula.Parse(text, [], out string why);
            Formula? stored = made is null ? null : Formula.Parse(Formula.Written(made.Script())!, [], out _, stored: true);
            Check($"14: «{text}» ({culture}, la app en {language})", made?.Result(_ => null) == result && stored?.Result(_ => null) == result && Formula.Parse(made.ToString(), [], out _)?.Result(_ => null) == result, $"{made?.Result(_ => null)} {stored?.Result(_ => null)} {made} {why}");
        }
        // Lo mismo en una casilla sin formato, y en los topes de otra.
        byte[] loose = FormService.SetScripts(FormService.Add(FormService.Add(blank, Text("Peso", 50, 700)), Text("Doble", 50, 660)), "Doble", new(FormFormat.None, 2, FormTotal.Formula) { Formula = "Peso * 2" });
        foreach (var (culture, language, total, tope) in new[] { ("es-ES", "es", "5250", "1,5"), ("en-US", "en", "5.25", "1.5"), ("es-MX", "es", "5.25", "1.5"), ("en-US", "es", "5250", "1,5") })
        {
            Texts.UseRegion(CultureInfo.GetCultureInfo(culture)); Texts.Use(language);
            string made = Value(FormService.Fill(loose, "Peso", "2.625"), "Doble");
            Check($"14: «2.625» por dos en una casilla sin formato ({culture}, la app en {language})", made == total, made);
            string? limit = new FormRule(RuleKind.Range, 1.5, 9).Problem("20", Texts.DecimalPoint);
            Check($"14: y el tope se dice «{tope}»", limit?.Contains(tope) == true, limit);
        }
        Texts.UseRegion(before); Texts.Use("es");
        byte[] rate = FormService.SetScripts(sums, "Cuota", new(FormFormat.Money, 2, FormTotal.Formula) { Formula = "Importe * 1,625" });
        Check("14: y guardada en el PDF no cambia", Value(FormService.Fill(rate, "Importe", "2"), "Cuota") == "3.25", Value(FormService.Fill(rate, "Importe", "2"), "Cuota"));

        // ── 16. Dos que se calculan la una con la otra ──
        byte[] ring = FormService.SetScripts(FormService.Add(FormService.Add(FormService.Add(blank, Text("A", 50, 700)), Text("B", 50, 660)), Text("C", 50, 620)), "A", new(FormFormat.None, 2, FormTotal.Formula) { Formula = "B + 1" });
        string? no = Throws(() => FormService.SetScripts(ring, "B", new(FormFormat.None, 2, FormTotal.Formula) { Formula = "A * 2" }));
        Check("16: un círculo se dice con sus nombres", no is not null && no.Contains("«A»") && no.Contains("«B»"), no);
        byte[] chain = FormService.SetScripts(ring, "B", new(FormFormat.None, 2, FormTotal.Sum) { Of = ["C"] });
        Check("16: también el de tres", Throws(() => FormService.SetScripts(chain, "C", new(FormFormat.None, 2, FormTotal.Sum) { Of = ["A"] })) is { } three && three.Contains("«A»"), null);
        Check("16: y una cadena, no es un círculo", Value(FormService.Fill(chain, "C", "4"), "A") == "5", Value(FormService.Fill(chain, "C", "4"), "A"));
        byte[] foreign = Patch(Patch(ring, "A", ("AA", Code(("C", "AFSimple_Calculate(\"SUM\", new Array(\"B\"));")))), "B", ("AA", Code(("C", "AFSimple_Calculate(\"SUM\", new Array(\"A\"));"))));
        Check("16: si el círculo ya venía, lo demás se puede cambiar", Throws(() => FormService.SetScripts(foreign, "C", new(FormFormat.Money))) is null, Throws(() => FormService.SetScripts(foreign, "C", new(FormFormat.Money))));

        // ── Nombres con punto, como los de otros programas ──
        byte[] tree = Patch(FormService.Add(FormService.Add(blank, Text("hoja", 50, 700) with { Value = "x" }), Text("doble", 50, 660)), "doble", ("AA", Code(("C", "AFSimple_Calculate(\"SUM\", new Array(\"grupo.hoja\"));"))));
        tree = Nested(tree, "hoja", "grupo");
        Check("un nombre con grupo se cambia sin salirse de él", FormService.Read(FormService.Change(tree, "grupo.hoja", One(tree, "grupo.hoja") with { Name = "otra" }, null)).Any(f => f.Name == "grupo.otra" && f.Value == "x"), string.Join(",", FormService.Read(tree).Select(f => f.Name)));
        Check("y las cuentas lo siguen", Script(FormService.Change(tree, "grupo.hoja", One(tree, "grupo.hoja") with { Name = "otra" }, null), "doble", "C").Contains("\"grupo.otra\""), null);
        string? moved = Throws(() => { byte[] b = FormService.Change(tree, "grupo.hoja", One(tree, "grupo.hoja") with { Fill = "#FFFFCC" }, null); if (One(b, "grupo.hoja").Value != "x") throw new Exception("pierde el valor"); });
        Check("y su aspecto también se cambia", moved is null, moved);

        byte[] Nested(byte[] b, string leaf, string parent)
        {
            FormField f = One(b, leaf);
            PdfDocument document = TextEditService.OpenDocument(b);
            var child = (PdfDictionary)PdfAccess.Resolve(document, new PdfIndirectReference(f.ObjectNumber, 0));
            var form = (PdfDictionary)PdfAccess.Get(document, (PdfDictionary)PdfAccess.Get(document, document.Trailer, "Root")!, "AcroForm")!;
            var fields = (PdfArray)PdfAccess.Get(document, form, "Fields")!;
            var update = new PdfIncrementalUpdateBuilder(document);
            PdfIndirectReference top = update.AddObject(PdfAccess.Dict(("T", PdfAccess.Text(parent)), ("Kids", new PdfArray([new PdfIndirectReference(f.ObjectNumber, 0)]))));
            update.ReplaceObject(f.ObjectNumber, PdfAccess.With(child, ("Parent", top)));
            var root = (PdfIndirectReference)document.Trailer[PdfAccess.N("Root")];
            var catalog = (PdfDictionary)PdfAccess.Resolve(document, root);
            PdfDictionary changed = PdfAccess.With(form, ("Fields", new PdfArray(fields.Select(x => x is PdfIndirectReference r && r.ObjectNumber == f.ObjectNumber ? top : x))));
            if (catalog[PdfAccess.N("AcroForm")] is PdfIndirectReference own) update.ReplaceObject(own.ObjectNumber, changed);
            else update.ReplaceObject(root.ObjectNumber, PdfAccess.With(catalog, ("AcroForm", changed)));
            return update.Build();
        }
    }
}
