using System.Text;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Forms;
using CalioPdf.Core.Rendering;
using CalioPdf.Core.Tools;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;

/// <summary>Lo de la 1.5.0: fórmulas, lo que admite cada casilla, aspecto, cuándo se ve, orden de Tab, copias y botones. Con PDF hechos aquí.</summary>
static class More
{
    public static void Run(string folder, Action<string, bool, string?> Check, Action<string, byte[]> Save)
    {
        string Value(byte[] b, string name) => FormService.Read(b, hidden: true).First(f => f.Name == name).Value;
        FormField Text(string name, double x, double y, double w = 120, double h = 20) => new() { Name = name, Kind = FormKind.Text, Bounds = new PdfContentBounds(x, y, x + w, y + h) };
        string? Throws(Action act) { try { act(); return null; } catch (Exception e) { return e.Message; } }
        int Ink(byte[] b, FormField f, Func<byte, byte, byte, bool> match)
        {
            using PdfiumDocument d = PdfiumDocument.Open(b);
            PageGeometry g = d.GetGeometry(f.Page);
            PageBitmap p = d.Render(f.Page, 2);
            int found = 0;
            for (int y = (int)((g.CropTop - f.Bounds.Top - 1) * 2); y < (g.CropTop - f.Bounds.Bottom + 1) * 2; y++)
                for (int x = (int)((f.Bounds.Left - g.CropLeft - 1) * 2); x < (f.Bounds.Right - g.CropLeft + 1) * 2; x++)
                    if (y >= 0 && x >= 0 && y < p.Height && x < p.Width && (y * p.Width + x) * 4 is var at && match(p.Bgra[at + 2], p.Bgra[at + 1], p.Bgra[at])) found++;
            return found;
        }
        byte[] blank = new PdfDocumentBuilder().AddBlankPage(595, 842).AddBlankPage(595, 842).AddBlankPage(842, 595).Build();

        // ── La cuenta escrita ──
        string[] names = ["Cantidad", "Precio", "Total", "Total IVA", "IVA-21", "2º plazo", "precio unidad"];
        double? Of(string text) => Formula.Parse(text, names, out _)?.Result(n => n switch { "Cantidad" => 3, "Precio" => 2.5, "Total" => 100, "Total IVA" => 121, "IVA-21" => 7, "2º plazo" => 40, _ => null });
        foreach (var (text, result) in new (string, double?)[]
        {
            ("Cantidad * Precio", 7.5), ("2 + 3 * 4", 14), ("(2 + 3) * 4", 20), ("10 - 3 - 2", 5), ("-Cantidad + 10", 7), ("Total * 21%", 21), ("Total IVA - Total", 21), ("IVA-21 + 1", 8), ("2º plazo / 2", 20), ("0,5 × Total", 50),
            ("cantidad*precio", 7.5), ("Total / 0", null), ("precio unidad + 1", 1), ("100 - (20 - 5)", 85), ("100 / (10 / 2)", 20), (@"Total\ IVA + 1", 122), ("2(3)", null), ("Cantidad *", null), ("Desconocida + 1", null), ("", null), ("Cantidad2", null)
        }) Check($"cuenta «{text}»", Of(text) is var got && (result is null ? got is null : got is { } v && Math.Abs(v - result.Value) < 1e-9), $"{got}");
        foreach (string text in new[] { "10 - (3 - 2)", "10 / (4 * 2)", "-(Cantidad + 1)", "(Total - 1) * (Precio + 2)", "Total - -3", "Total IVA * 2" })
        {
            Formula made = Formula.Parse(text, names, out _)!;
            Formula? again = Formula.Parse(Formula.Written(made.Script())!, names, out string why, stored: true);
            Check($"la cuenta «{text}» vuelve igual", again is not null && Math.Abs(again.Result(_ => 5)!.Value - made.Result(_ => 5)!.Value) < 1e-9 && Formula.Parse(made.ToString(), names, out _)!.Result(_ => 5) == made.Result(_ => 5), $"{made} → {again} {why}");
        }
        Check("una cuenta con mil paréntesis no rompe nada", Throws(() => Formula.Parse(new string('(', 1900) + "1", names, out _)) is null or { Length: > 0 }, null);
        Check("un nombre que cierra el comentario no entra", Throws(() => Formula.Parse("a */ app.alert(1); /* + 1", ["a */ app.alert(1); /*"], out _)!.Script()) is not null, null);

        // ── En el formulario ──
        byte[] pdf = blank;
        double y = 760;
        foreach (string n in new[] { "Cantidad", "Precio", "Importe", "Con IVA" }) { pdf = FormService.Add(pdf, Text(n, 300, y)); y -= 30; }
        pdf = FormService.SetScripts(pdf, "Con IVA", new(FormFormat.Money, 2, FormTotal.Formula) { Formula = "Importe * 1,21" });
        pdf = FormService.SetScripts(pdf, "Importe", new(FormFormat.Number, 2, FormTotal.Formula) { Formula = "Cantidad * Precio", Rule = new(RuleKind.Range, 0, 1000) });
        pdf = FormService.Fill(pdf, new Dictionary<string, IReadOnlyList<string>> { ["Cantidad"] = ["4"], ["Precio"] = ["12,5"] });
        Check("fórmula", Value(pdf, "Importe") == "50", Value(pdf, "Importe"));
        Check("fórmula que sale de otra fórmula", Value(pdf, "Con IVA") == "60.5", Value(pdf, "Con IVA"));
        Check("se lee la fórmula y lo que admite", FormService.ReadScripts(pdf, "Importe") is { Total: FormTotal.Formula, Own: false, Format: FormFormat.Number, Rule: { Kind: RuleKind.Range, Min: 0, Max: 1000 } } r && r.Formula == "Cantidad * Precio", FormService.ReadScripts(pdf, "Importe").ToString());
        byte[] renamed = FormService.Change(pdf, "Cantidad", FormService.Read(pdf).First(f => f.Name == "Cantidad") with { Name = "Unidades" }, new());
        renamed = FormService.Fill(renamed, "Unidades", "10");
        Check("al cambiar un nombre, la fórmula lo sigue", Value(renamed, "Importe") == "125" && Value(renamed, "Con IVA") == "151.25", Value(renamed, "Importe") + " / " + Value(renamed, "Con IVA"));
        Save("7-formulas", pdf);
        // Una comprobación que el motor no entiende no puede dejar la casilla sin formato ni total.
        byte[] foreign = FormService.SetScripts(FormService.SetScripts(pdf, "Precio", new(FormFormat.Money)), "Importe", new(FormFormat.Money, 2, FormTotal.Product) { Of = ["Cantidad", "Precio"], Rule = new(RuleKind.SpanishId) });
        Check("con una comprobación propia, el total también sale", Value(FormService.Fill(foreign, "Cantidad", "2"), "Importe") == "25", Value(FormService.Fill(foreign, "Cantidad", "2"), "Importe"));
        // Un total escondido.
        byte[] secret = FormService.Change(pdf, "Importe", FormService.Read(pdf).First(f => f.Name == "Importe") with { Show = PdfFormFieldVisibility.Hidden }, null);
        secret = FormService.Fill(secret, "Cantidad", "8");
        Check("escondida no sale", FormService.Read(secret).All(f => f.Name != "Importe") && FormService.Read(secret, hidden: true).Any(f => f.Name == "Importe" && f.Show == PdfFormFieldVisibility.Hidden), null);
        Check("y su cuenta se hace igual", Value(secret, "Importe") == "100" && Value(secret, "Con IVA") == "121", Value(secret, "Importe") + " / " + Value(secret, "Con IVA"));
        Check("dos con el mismo nombre no, aunque una esté escondida", Throws(() => FormService.Add(secret, Text("Importe", 50, 50))) is not null, null);

        // ── Lo que admite ──
        foreach (var (kind, good, wrong) in new (RuleKind, string[], string[])[]
        {
            (RuleKind.SpanishId, ["12345678Z", "12.345.678-Z", "X1234567L", "B12345674", "K1234567L", ""], ["12345678A", "B12345678", "1234", "hola"]),
            (RuleKind.Iban, ["ES91 2100 0418 4502 0005 1332", "GB82WEST12345698765432"], ["ES91 2100 0418 4502 0005 1333", "ES91"]),
            (RuleKind.PostCode, ["03201", "52006"], ["00100", "53000", "3201", "032010"]), (RuleKind.Email, ["ana@ejemplo.es", "a.b@correo.ejemplo.es"], ["ana@", "ana ejemplo.es", "a@b", "@c.com"])
        })
        {
            Check($"{kind}: los buenos", good.All(g => new FormRule(kind).Problem(g) is null), string.Join(", ", good.Where(g => new FormRule(kind).Problem(g) is not null)));
            Check($"{kind}: los malos", wrong.All(g => new FormRule(kind).Problem(g) is not null), string.Join(", ", wrong.Where(g => new FormRule(kind).Problem(g) is null)));
        }
        Check("entre dos números", new FormRule(RuleKind.Range, 1, 10) is var range && range.Problem("5") is null && range.Problem("10") is null && range.Problem("10,01") is not null && range.Problem("x") is not null, null);
        Check("con una forma", new FormRule(RuleKind.Mask, Mask: "99-AAO") is var mask && mask.Problem("12-ab3") is null && mask.Problem("12-a13") is not null && mask.Problem("1-ab3") is not null, null);
        byte[] ruled = blank;
        FormRule[] rules = [new(RuleKind.SpanishId), new(RuleKind.Iban), new(RuleKind.PostCode), new(RuleKind.Email), new(RuleKind.Range, null, 9.5), new(RuleKind.Mask, Mask: "99\"\\A")];
        for (int n = 0; n < rules.Length; n++) { ruled = FormService.Add(ruled, Text($"R{n}", 50, 700 - n * 30)); ruled = FormService.SetScripts(ruled, $"R{n}", new() { Rule = rules[n] }); }
        for (int n = 0; n < rules.Length; n++) Check($"se vuelve a leer {rules[n].Kind}", FormService.ReadScripts(ruled, $"R{n}") is { Own: false } s && s.Rule == rules[n] && FormService.Read(ruled).First(f => f.Name == $"R{n}").Rule == rules[n], FormService.ReadScripts(ruled, $"R{n}").ToString());
        Save("8-admite", ruled);
        File.WriteAllText(Path.Combine(folder, "admite.js"), string.Join("\n//----\n", PdfFormCalculation.ReadScripts(TextEditService.OpenDocument(ruled)).Where(s => s.Trigger == PdfFormScriptTrigger.Validate).Select(s => s.Script)));

        // ── Aspecto y cuándo se ve ──
        byte[] dressed = FormService.Add(blank, Text("Rojo", 50, 700) with { Border = "#FF0000", Fill = "#FFFF00", Ink = "#0000FF", Line = 2, Edge = PdfFormFieldBorderStyle.Dashed, Value = "Hola" });
        PdfCheckBoxMark[] marks = [PdfCheckBoxMark.Check, PdfCheckBoxMark.Cross, PdfCheckBoxMark.Circle, PdfCheckBoxMark.Square, PdfCheckBoxMark.Diamond, PdfCheckBoxMark.Star];
        for (int n = 0; n < marks.Length; n++) dressed = FormService.Add(dressed, Text($"M{n}", 50 + n * 30, 650, 16, 16) with { Kind = FormKind.Check, OnValue = "Si", Value = "Si", Mark = marks[n], Ink = "#00AA00" });
        FormField red = FormService.Read(dressed).First(f => f.Name == "Rojo");
        Check("se lee el aspecto", red is { Border: "#FF0000", Fill: "#FFFF00", Ink: "#0000FF", Line: 2, Edge: PdfFormFieldBorderStyle.Dashed }, red.ToString());
        Check("se pinta el fondo, el borde y la letra", Ink(dressed, red, (r, g, b) => r > 200 && g > 200 && b < 80) > 1000 && Ink(dressed, red, (r, g, b) => r > 200 && g < 90 && b < 90) > 100 && Ink(dressed, red, (r, g, b) => b > 150 && r < 120 && g < 120) > 20, null);
        Check("las marcas se leen", marks.Select((m, n) => FormService.Read(dressed).First(f => f.Name == $"M{n}").Mark == m).All(v => v), string.Join(",", FormService.Read(dressed).Select(f => f.Mark)));
        Check("y cada una se pinta distinta", marks.Select((_, n) => Ink(dressed, FormService.Read(dressed).First(f => f.Name == $"M{n}"), (r, g, b) => g > 120 && r < 100 && b < 100)).ToArray() is var inks && inks.All(i => i > 15) && inks.Distinct().Count() >= 5, string.Join(",", marks.Select((_, n) => Ink(dressed, FormService.Read(dressed).First(f => f.Name == $"M{n}"), (r, g, b) => g > 120 && r < 100 && b < 100))));
        dressed = FormService.Fill(FormService.Change(dressed, "Rojo", red with { Line = 1 }, null), "Rojo", "Otra cosa");
        red = FormService.Read(dressed).First(f => f.Name == "Rojo");
        Check("al cambiarla y rellenarla sigue igual de aspecto", red is { Border: "#FF0000", Fill: "#FFFF00", Ink: "#0000FF", Line: 1, Value: "Otra cosa" } && Ink(dressed, red, (r, g, b) => b > 150 && r < 120 && g < 120) > 20, red.ToString());
        foreach (PdfFormFieldVisibility show in Enum.GetValues<PdfFormFieldVisibility>())
            Check($"se ve: {show}", FormService.Read(FormService.Add(blank, Text("V", 50, 50) with { Show = show }), hidden: true)[0].Show == show, null);
        Save("9-aspecto", dressed);

        // ── El orden de Tab ──
        byte[] ordered = blank;
        foreach (string n in new[] { "A", "B", "C", "D" }) ordered = FormService.Add(ordered, Text(n, 50 + (n[0] - 'A') * 130, 700));
        string Order(byte[] b) => string.Concat(FormService.Read(b).OrderBy(f => f.Place).Select(f => f.Name));
        byte[] listed = FormService.SetTabOrder(ordered, 0, TabOrder.List, [("C", 0), ("A", 0)]);
        Check("orden a mano, y detrás las demás", Order(listed) == "CABD" && FormService.Read(listed).All(f => f.Order == TabOrder.List), Order(listed));
        byte[] kept = FormService.Change(listed, "A", FormService.Read(listed).First(f => f.Name == "A") with { Name = "Z" }, new());
        Check("al cambiar una casilla no pierde su puesto", Order(kept) == "CZBD", Order(kept));
        Check("por columnas", FormService.Read(FormService.SetTabOrder(listed, 0, TabOrder.Columns, [])).All(f => f.Order == TabOrder.Columns), null);
        Check("sigue siendo la misma versión de PDF", Encoding.ASCII.GetString(listed, 0, 8) == Encoding.ASCII.GetString(ordered, 0, 8) && Encoding.Latin1.GetString(listed).Contains("/Version /2.0") == Encoding.Latin1.GetString(ordered).Contains("/Version /2.0"), null);

        // ── Copias ──
        byte[] rows = FormService.SetScripts(FormService.Add(blank, Text("Precio1", 50, 700, 80) with { Border = "#FF0000" }), "Precio1", new(FormFormat.Money) { Rule = new(RuleKind.Range, 0, 50) });
        FormField first = FormService.Read(rows)[0];
        rows = FormService.Repeat(rows, "Precio1", 0, FormService.Grid(first, 2, 3, 10, 5, 0), false);
        FormField[] copies = [.. FormService.Read(rows)];
        Check("tabla de copias", copies.Length == 6 && copies.Select(c => c.Name).SequenceEqual(Enumerable.Range(1, 6).Select(n => $"Precio{n}")) && copies.All(c => c.Border == "#FF0000" && c.IsNumber && c.Rule is { Max: 50 }), string.Join(", ", copies.Select(c => c.Name)));
        Check("cada copia en su sitio", Math.Abs(copies[1].Bounds.Left - first.Bounds.Left - 90) < 0.01 && Math.Abs(copies[2].Bounds.Bottom - first.Bounds.Bottom + 25) < 0.01 && Math.Abs(copies[2].Bounds.Left - first.Bounds.Left) < 0.01, copies[1].Bounds + " " + copies[2].Bounds);
        rows = FormService.Fill(rows, "Precio4", "12,5");
        Check("se rellenan por separado", Value(rows, "Precio4") == "12.5" && Value(rows, "Precio3") == "", Value(rows, "Precio4"));
        byte[] joined = FormService.SetScripts(FormService.Add(FormService.Add(blank, Text("Obra", 50, 700) with { Value = "Antes" }), Text("Doble", 50, 660)), "Doble", new(FormFormat.Number, 0, FormTotal.Formula) { Formula = "Obra * 2" });
        joined = FormService.Repeat(joined, "Obra", 0, [(1, new(50, 700, 170, 720)), (2, new(50, 500, 170, 520))], true);
        Check("mismo dato en tres páginas", FormService.Read(joined).Count(f => f.Name == "Obra" && f.Value == "Antes") == 3, string.Join(" | ", FormService.Read(joined).Select(f => $"{f.Name}:{f.Page}={f.Value}")));
        joined = FormService.Fill(joined, "Obra", "21");
        Check("lo que se escribe sale en todas", FormService.Read(joined).Where(f => f.Name == "Obra").All(f => f.Value == "21" && Ink(joined, f, (r, g, b) => g < 90) > 130) && Value(joined, "Doble") == "42", string.Join(" | ", FormService.Read(joined).Where(f => f.Name == "Obra").Select(f => $"{f.Page}:{Ink(joined, f, (r, g, b) => g < 90)}")) + " doble " + Value(joined, "Doble"));
        joined = FormService.Repeat(joined, "Obra", 1, [(1, new(50, 600, 170, 620))], true);
        Check("una copia más de un campo que ya tenía varias", FormService.Read(FormService.Fill(joined, "Obra", "3")).Count(f => f.Name == "Obra" && f.Value == "3") == 4, null);
        Check("quitarla las quita todas", FormService.Read(FormService.Remove(joined, "Obra")).All(f => f.Name != "Obra"), null);
        Save("10-copias", rows);
        Save("11-mismo-dato", joined);
        Check("demasiadas copias, no", Throws(() => FormService.Repeat(blank, "x", 0, [.. Enumerable.Repeat((0, new PdfContentBounds(0, 0, 9, 9)), 2001)], false)) is not null, null);

        // ── Botones ──
        byte[] pressed = FormService.Add(FormService.Add(blank, Text("Uno", 50, 700) with { Value = "a" }), Text("Dos", 50, 660) with { Value = "b" });
        FieldAction[] acts = [new(ActionKind.Clear), new(ActionKind.Print), new(ActionKind.Page, 2), new(ActionKind.Web, Address: "https://ejemplo.com/a?b=1"), new(ActionKind.Clear, Only: ["Dos"])];
        for (int n = 0; n < acts.Length; n++) pressed = FormService.Add(pressed, Text($"B{n}", 50 + n * 90, 600, 80) with { Kind = FormKind.Button, Caption = $"Botón {n}", Fill = "#DDDDDD", Action = acts[n] });
        PdfDocument opened = TextEditService.OpenDocument(pressed);
        for (int n = 0; n < acts.Length; n++)
        {
            FormField b = FormService.Read(opened).First(f => f.Name == $"B{n}");
            FieldAction? does = FormService.ActionOf(opened, b);
            Check($"botón {acts[n].Kind}", does is not null && does.Kind == acts[n].Kind && does.Page == acts[n].Page && does.Address == acts[n].Address && does.Clears("Uno") == acts[n].Clears("Uno") && b.Caption == $"Botón {n}", $"{does} «{b.Caption}»");
        }
        byte[] emptied = FormService.Clear(pressed, out int count, acts[4].Clears);
        Check("vaciar solo una", count == 1 && Value(emptied, "Uno") == "a" && Value(emptied, "Dos") == "", $"{count}");
        Check("una dirección que no es una web, no", Throws(() => FormService.Add(blank, Text("B", 50, 50) with { Kind = FormKind.Button, Action = new(ActionKind.Web, Address: "file:///etc/passwd") })) is not null, null);
        Save("12-botones", pressed);

        // ── Juntar formularios ──
        string inbox = Path.Combine(folder, "recibidos");
        Directory.CreateDirectory(inbox);
        byte[] sheet = FormService.SetScripts(FormService.Add(FormService.Add(FormService.Add(blank, Text("Nombre", 50, 700)), Text("Importe", 50, 660)), Text("Acepta", 50, 620, 12, 12) with { Kind = FormKind.Check, OnValue = "Si" }), "Importe", new(FormFormat.Money));
        File.WriteAllBytes(Path.Combine(inbox, "ana.pdf"), FormService.Fill(sheet, new Dictionary<string, IReadOnlyList<string>> { ["Nombre"] = ["=1+1; \"Ana\""], ["Importe"] = ["1.234,5"], ["Acepta"] = ["x"] }));
        File.WriteAllBytes(Path.Combine(inbox, "luis.pdf"), FormService.Fill(FormService.Add(sheet, Text("Teléfono", 50, 580)), new Dictionary<string, IReadOnlyList<string>> { ["Nombre"] = ["Luis"], ["Teléfono"] = ["0600"] }));
        File.WriteAllBytes(Path.Combine(inbox, "vacio.pdf"), blank);
        File.WriteAllText(Path.Combine(inbox, "roto.pdf"), "esto no es un PDF");
        DocumentTool gather = ToolCatalog.Find("juntar-formularios")!;
        foreach (string format in new[] { "csv", "xlsx" })
        {
            Dictionary<string, string> asked = gather.Defaults();
            (asked["ficheros"], asked["formato"]) = (string.Join('\n', new[] { "ana", "luis", "vacio", "roto" }.Select(n => Path.Combine(inbox, n + ".pdf"))), format);
            ToolResult got = ToolCatalog.Run(gather, new ToolInput([], "", asked, new CalioPdf.Core.Fonts.FontResolver(CalioPdf.Core.Fonts.SystemFontIndex.Build())));
            File.WriteAllBytes(Path.Combine(folder, "juntos." + format), got.Files[0].Data);
            if (format != "csv") { Check("juntar en Excel", got.Files[0].Name.EndsWith(".xlsx") && got.Files[0].Data.Length > 1000, got.Message); continue; }
            string[] lines = Encoding.UTF8.GetString(got.Files[0].Data).TrimStart('\uFEFF').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            Check("juntar: una fila por PDF y una columna por casilla", lines.Length == 3 && lines[0] == "Archivo;Nombre;Importe;Acepta;Teléfono" && lines[1].EndsWith(";\"1234,5\";Si;") && lines[2] == "luis.pdf;Luis;;;0600", string.Join(" | ", lines));
            Check("juntar: una fórmula no entra como fórmula", !lines[1].Contains(";=") && !lines[1].Contains(";\"="), lines[1]);
            Check("juntar: dice los que faltan", got.Report.Count == 2 && got.Message.Contains("vacio.pdf") && got.Message.Contains("roto.pdf"), got.Message);
        }
    }
}
