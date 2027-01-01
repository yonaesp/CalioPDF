// Prueba de los formularios: crea casillas de cada tipo, las rellena, calcula, mueve, cambia, exporta y aplana, y mira que cada cosa quede como debe.
// Uso: Formularios <pdf de partida> <carpeta de salida> [<impreso para reconocer>…]
using CalioPdf.Core.Forms;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;

int bad = 0;
void Check(string what, bool ok, string? got = null) { if (!ok) bad++; Console.WriteLine($"{(ok ? "bien " : "FALLO")} {what}{(ok || got is null ? "" : $" → {got}")}"); }
string Value(byte[] b, string name) => FormService.Read(b).First(f => f.Name == name).Value;
string Page(byte[] b, int page) { using PdfiumDocument d = PdfiumDocument.Open(b); PageText t = d.GetText(page); return t.Copy(0, t.Letters.Count - 1); }
// Cuántos puntos oscuros hay dentro de la casilla, sin contar su borde: lo que ve quien abre el PDF.
int Ink(byte[] b, string name)
{
    FormField f = FormService.Read(b).First(x => x.Name == name);
    using PdfiumDocument d = PdfiumDocument.Open(b);
    PageGeometry g = d.GetGeometry(f.Page);
    PageBitmap p = d.Render(f.Page, 2);
    int dark = 0;
    for (int y = (int)((g.CropTop - f.Bounds.Top + 2) * 2); y < (g.CropTop - f.Bounds.Bottom - 2) * 2; y++)
        for (int x = (int)((f.Bounds.Left - g.CropLeft + 2) * 2); x < (f.Bounds.Right - g.CropLeft - 2) * 2; x++)
            if (p.Bgra[(y * p.Width + x) * 4 + 1] < 90) dark++;
    return dark;
}
Directory.CreateDirectory(args[1]);
byte[] pdf = File.ReadAllBytes(args[0]);
void Save(string name, byte[] b) => File.WriteAllBytes(Path.Combine(args[1], name + ".pdf"), b);

FormField Text(string name, double x, double y, double w = 120, double h = 20) => new() { Name = name, Kind = FormKind.Text, Bounds = new PdfContentBounds(x, y, x + w, y + h) };
foreach (var (n, y) in new[] { ("Base", 700.0), ("IVA", 670.0), ("Total", 640.0) }) pdf = FormService.Add(pdf, Text(n, 300, y));
pdf = FormService.SetScripts(pdf, "Base", new(FormFormat.Money));
pdf = FormService.SetScripts(pdf, "Total", new(FormFormat.Money, 2, FormTotal.Sum) { Of = ["Base", "IVA"] });
pdf = FormService.Add(pdf, Text("Nombre", 300, 600) with { Tooltip = "Nombre y apellidos", Required = true });
pdf = FormService.Add(pdf, Text("Notas", 300, 520, 200, 60) with { Multiline = true });
pdf = FormService.Add(pdf, Text("Código", 300, 490) with { MaxLength = 5, Comb = true });
pdf = FormService.Add(pdf, Text("Acepto", 300, 460, 14, 14) with { Kind = FormKind.Check, OnValue = "Sí" });
pdf = FormService.Add(pdf, Text("Provincia", 300, 430) with { Kind = FormKind.Combo, Options = [("Zaragoza", "Zaragoza"), ("Murcia", "Murcia"), ("Logroño", "Logroño")] });
pdf = FormService.Add(pdf, Text("Días", 300, 370, 120, 50) with { Kind = FormKind.List, Options = [("lunes", "lunes"), ("martes", "martes")] });
pdf = FormService.AddOptions(pdf, "Pago", "Forma de pago", [(0, new(300, 340, 314, 354), "Tarjeta"), (0, new(330, 340, 344, 354), "Bizum")], false);
pdf = FormService.Add(pdf, Text("Firma", 300, 280, 160, 50) with { Kind = FormKind.Signature });
Save("1-creado", pdf);
var all = FormService.Read(pdf);
Check("12 casillas", all.Count == 12, string.Join(", ", all.Select(f => $"{f.Name}:{f.Kind}")));
Check("propiedades", all.First(f => f.Name == "Nombre") is { Required: true, Tooltip: "Nombre y apellidos" } && all.First(f => f.Name == "Notas").Multiline && all.First(f => f.Name == "Código") is { MaxLength: 5, Comb: true });
Check("sitio", Math.Abs(all.First(f => f.Name == "Nombre").Bounds.Left - 300) < 1.5, all.First(f => f.Name == "Nombre").Bounds.ToString());
var read = FormService.ReadScripts(pdf, "Total");
Check("lee el cálculo", read is { Format: FormFormat.Money, Total: FormTotal.Sum, Own: false } && read.Of.SequenceEqual(["Base", "IVA"]), read.ToString());

pdf = FormService.Fill(pdf, new Dictionary<string, IReadOnlyList<string>>
{
    ["Base"] = ["1234.5"], ["IVA"] = ["259,25"], ["Nombre"] = ["María Núñez Ζωή"], ["Notas"] = ["Primera línea\nSegunda línea"], ["Código"] = ["0320177"],
    ["Acepto"] = ["Sí"], ["Provincia"] = ["Logroño"], ["Días"] = ["martes"], ["Pago"] = ["Bizum"]
});
Save("2-relleno", pdf);
Check("total calculado", Value(pdf, "Total") == "1493.75", Value(pdf, "Total"));
Check("lo relleno se pinta", Ink(pdf, "Nombre") > 40, Ink(pdf, "Nombre").ToString());
Check("la casilla marcada se pinta", Ink(pdf, "Acepto") > 10, Ink(pdf, "Acepto").ToString());
string page = Page(FormService.Flatten(FormService.Remove(pdf, "Firma")), 0);
Check("importe con formato", page.Contains("1.493,75 €"), page.Length > 300 ? page[^300..] : page);
Check("el valor guardado va sin formato", Value(pdf, "Base") == "1234.5", Value(pdf, "Base"));
Check("nombre con griego", Value(pdf, "Nombre") == "María Núñez Ζωή" && page.Contains("Ζωή"), Value(pdf, "Nombre"));
Check("código cortado a 5", Value(pdf, "Código") == "03201", Value(pdf, "Código"));
Check("marcada", FormService.Read(pdf).First(f => f.Name == "Acepto").On);
Check("opción elegida", FormService.Read(pdf).Where(f => f.Name == "Pago").Select(f => f.On).SequenceEqual([false, true]), string.Join(",", FormService.Read(pdf).Where(f => f.Name == "Pago").Select(f => $"{f.Value}/{f.OnValue}")));
Check("desplegable y lista", Value(pdf, "Provincia") == "Logroño" && Value(pdf, "Días") == "martes", Value(pdf, "Provincia") + "/" + Value(pdf, "Días"));
pdf = FormService.Fill(pdf, "IVA", "0");
Check("el total se rehace", Value(pdf, "Total") is "1234.5" or "1234.50", Value(pdf, "Total"));

byte[] moved = FormService.Move(pdf, "Nombre", 0, new PdfContentBounds(320, 610, 560, 640));
Check("mover y estirar", FormService.Read(moved).First(f => f.Name == "Nombre") is { } n2 && Math.Abs(n2.Bounds.Width - 240) < 1.5 && n2.Value == "María Núñez Ζωή", FormService.Read(moved).First(f => f.Name == "Nombre").ToString());
byte[] changed = FormService.Change(moved, "Nombre", FormService.Read(moved).First(f => f.Name == "Nombre") with { Name = "Titular", FontSize = 9 }, new());
Check("cambiar", FormService.Read(changed).Any(f => f is { Name: "Titular", FontSize: 9 }) && FormService.Read(changed).All(f => f.Name != "Nombre"));
Save("3-cambiado", changed);
byte[] cleared = FormService.Clear(changed, out int count);
Check($"vaciar ({count})", Value(cleared, "Titular") == "" && !FormService.Read(cleared).First(f => f.Name == "Acepto").On && Value(cleared, "IVA") == "", string.Join(" · ", FormService.Read(cleared).Select(f => $"{f.Name}={f.Value}[{f.Default}]")));
Save("4-vaciado", cleared);
byte[] flat = FormService.Flatten(FormService.Remove(changed, "Firma"));
Save("5-aplanado", flat);
string after = Page(flat, 0);
Check("aplanar", FormService.Read(flat).Count == 0 && after.Contains("1.234,50 €") && after.Contains("Logroño"), $"{FormService.Read(flat).Count} casillas · {(after.Length > 200 ? after[^200..] : after)}");
More.Run(args[1], Check, Save);
Review.Run(Check, Save);
byte[] blank = File.ReadAllBytes("bench-out/formularios-impreso.pdf");
byte[] known = FormService.Detect(blank, new HashSet<int> { 0 }, out int seen);
Save("6-reconocido", known);
Console.WriteLine($"impreso: {seen}\n  " + string.Join("\n  ", FormService.Read(known).Select(f => $"{f.Kind} «{f.Name}» {f.Bounds.Left:0},{f.Bounds.Bottom:0} {f.Bounds.Width:0}×{f.Bounds.Height:0}")));
foreach (string file in args.Skip(2))
{
    byte[] source = File.ReadAllBytes(file);
    byte[] found = FormService.Detect(source, Enumerable.Range(0, 5).ToHashSet(), out int many);
    Save("reconocido-" + Path.GetFileNameWithoutExtension(file), found);
    Console.WriteLine($"reconocer {Path.GetFileName(file)}: {many} · {string.Join(" | ", FormService.Read(found).Take(8).Select(f => f.Name))}");
}
Console.WriteLine(bad == 0 ? "== todo bien" : $"== {bad} FALLOS");
return bad;
