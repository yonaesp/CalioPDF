using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using CalioPdf.Core.Conversion;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Forms;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Tools;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Security;
using KillerPdf.Engine.Writing;

/// <summary>Lo que la app decía y no era verdad, según el crítico de la 1.6.0 (docs/revision-1.6.0.md). Cada caso, con el número de su informe.</summary>
internal static class TruthTest
{
    private static int _bad, _all;
    private static readonly FontResolver Fonts = new(SystemFontIndex.Build());
    private static void Is(string what, object? got, object? want) { _all++; if (Equals(got, want)) return; _bad++; Console.WriteLine($"FALLO {what}: «{got}» y se esperaba «{want}»"); }
    private static void Has(string what, string got, string want) { _all++; if (got.Contains(want, StringComparison.Ordinal)) return; _bad++; Console.WriteLine($"FALLO {what}: «{got}» y tenía que llevar «{want}»"); }
    private static void Lacks(string what, string got, string not) { _all++; if (!got.Contains(not, StringComparison.Ordinal)) return; _bad++; Console.WriteLine($"FALLO {what}: «{got}» y no podía llevar «{not}»"); }

    private static ToolResult Do(string id, byte[] bytes, params string[] values)
    {
        DocumentTool tool = ToolCatalog.Find(id) ?? throw new InvalidOperationException($"no hay herramienta «{id}»");
        Dictionary<string, string> asked = tool.Defaults();
        foreach (string v in values) { string[] kv = v.Split('=', 2); if (!asked.ContainsKey(kv[0])) throw new InvalidOperationException($"{id} no tiene «{kv[0]}»"); asked[kv[0]] = kv[1]; }
        return ToolCatalog.Run(tool, new ToolInput(bytes, "informe.pdf", asked, Fonts));
    }

    private static void Case(string name, Action act) { try { act(); } catch (Exception e) { _all++; _bad++; Console.WriteLine($"FALLO {name}: {e.GetType().Name}: {e.Message}"); } }
    private static readonly byte[] Blank = new PdfDocumentBuilder().AddBlankPage(595, 842).Build();
    private static byte[] Box(byte[] b, string name, double y) => FormService.Add(b, new FormField { Name = name, Kind = FormKind.Text, Bounds = new(100, y, 300, y + 24), FontSize = 12 });
    private static FormField One(byte[] b, string name) => FormService.Read(b, hidden: true).First(f => f.Name == name);
    private static string Seen(byte[] b) { using var d = CalioPdf.Core.Rendering.PdfiumDocument.Open(Do("aplanar-formulario", b).Document!); return string.Concat(d.GetText(0).Letters.Select(l => l.Text)); }
    private static string Sheet(byte[] xlsx) { using var zip = new ZipArchive(new MemoryStream(xlsx)); using var r = new StreamReader(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open()); return r.ReadToEnd(); }
    private static byte[] Written(params string[] lines)
    {
        string path = Path.Combine(Path.GetTempPath(), $"verdades-{Guid.NewGuid():N}.txt");
        File.WriteAllLines(path, lines);
        try { return CalioPdf.Core.Creation.Importer.ToPdf(path, Fonts, new CalioPdf.Core.Creation.ImportOptions(), default).Pdf; } finally { File.Delete(path); }
    }

    public static int Run()
    {
        string folder = Directory.CreateTempSubdirectory("verdades").FullName;
        string Put(string name, byte[] data) { string p = Path.Combine(folder, name); File.WriteAllBytes(p, data); return p; }
        string[] who = ["mi-nombre=Academia Sol", "cliente=Ana Pérez", "con-iva=sí"];

        Case("2", () => Has("2 recibo con el IVA incluido", Do("presupuesto", [], [.. who, "tipo=recibo", "líneas=Clase\t1\t121\t21"]).Message, "121,00"));
        Case("8", () =>
        {
            foreach (string price in new[] { "100", "10", "50", "0,99", "33,33" })
                Has($"8 presupuesto de {price} con el IVA incluido", Do("presupuesto", [], [.. who, "tipo=presupuesto", $"líneas=Trabajo\t1\t{price}\t21"]).Message, decimal.Parse(price.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture).Replace('.', ','));
            Has("8 varias líneas y dos tipos", Do("presupuesto", [], [.. who, "tipo=presupuesto", "líneas=A\t3\t9,99\t21\nB\t7\t1,25\t10\nC\t1\t100\t21"]).Message, "138,72");
        });
        Case("11", () =>
        {
            string said = Do("presupuesto", [], "mi-nombre=Yo", "cliente=Tú", "tipo=presupuesto", "líneas=Tornillo\t1000\t0.125\t0").Message;
            Has("11 precio 0.125", said, "125,00"); Lacks("11 precio 0.125", said, "125.000");
            Is("11 casilla 0.125", FormService.ParseNumber("0.125"), 0.125);
            Is("11 casilla 1.250", FormService.ParseNumber("1.250"), 1250.0);
            Is("11 Excel 0.125", SheetWriter.Number("0.125")?.Value, 0.125);
            Is("11 Excel 1.250", SheetWriter.Number("1.250")?.Value, 1250.0);
        });
        Case("9", () =>
        {
            foreach (string code in new[] { "01.02.03", "1.2.10", "12.11.25" }) Is($"9 código {code}", SheetWriter.Number(code), null);
            Is("9 una fecha de verdad", SheetWriter.Number("01/02/2026")?.Format, "dd/mm/yyyy");
            Is("9 una fecha con puntos", SheetWriter.Number("01.02.2026")?.Format, "dd/mm/yyyy");
        });
        Case("14", () =>
        {
            SheetBlock Column(params string[] cells) => new([.. cells.Select(c => (IReadOnlyList<SheetCell?>)[new SheetCell("partida"), new SheetCell(c, Right: true)])], [100, 100], Ruled: true, Table: true);
            string english = Sheet(SheetWriter.Excel([("Hoja", [Column("1,250", "2,430.50")])])), spanish = Sheet(SheetWriter.Excel([("Hoja", [Column("1,250", "2.430,50")])]));
            Has("14 tabla inglesa", english, "<v>1250</v>"); Has("14 tabla inglesa", english, "<v>2430.5</v>");
            Has("14 tabla española", spanish, "<v>1.25</v>"); Has("14 tabla española", spanish, "<v>2430.5</v>");
        });
        Case("3", () =>
        {
            byte[] b = Box(Box(Box(Blank, "cantidad", 700), "precio", 650), "total", 600);
            b = FormService.SetScripts(b, "total", new(FormFormat.None, 2, FormTotal.Formula) { Formula = "cantidad * precio" });
            b = FormService.Fill(b, new Dictionary<string, IReadOnlyList<string>> { ["cantidad"] = ["1,5"], ["precio"] = ["1,25"] });
            Is("3 total guardado", One(b, "total").Value, "1.875");
            Has("3 total a la vista", Seen(b), "1,875");
            ToolResult made = Do("juntar-formularios", Blank, "ficheros=" + Put("relleno.pdf", b));
            Has("3 total en Excel", Sheet(made.Files[0].Data), "<v>1.875</v>");
        });
        Case("4", () =>
        {
            byte[] b = FormService.SetScripts(Box(Blank, "peso", 700), "peso", new(FormFormat.Number, 3));
            b = FormService.Fill(b, "peso", "2,625");
            foreach (string kind in new[] { "csv", "json", "fdf", "xfdf" })
            {
                byte[] data = Do("exportar-datos", b, $"formato={kind}").Files[0].Data;
                if (kind == "csv") Has("4 CSV para Excel", Encoding.UTF8.GetString(data), "2,625");
                byte[] back = Do("importar-datos", b, "fichero=" + Put("datos." + kind, data)).Document!;
                Is($"4 ida y vuelta por {kind}", One(back, "peso").Value, "2.625");
            }
        });
        Case("12", () =>
        {
            byte[] b = FormService.SetScripts(Box(Blank, "iva", 700), "iva", new(FormFormat.Percent, 2));
            Has("12 «21%»", Seen(FormService.Fill(b, "iva", "21%")), "21,00%"); Lacks("12 «21%»", Seen(FormService.Fill(b, "iva", "21 %")), "2.100");
            Has("12 «0,21»", Seen(FormService.Fill(b, "iva", "0,21")), "21,00%");
        });
        Case("13", () =>
        {
            byte[] b = Box(Box(Blank, "base", 700), "total", 650);
            b = FormService.SetScripts(b, "total", new(FormFormat.None, 2, FormTotal.Formula) { Formula = "base + 1.500" });
            Is("13 fórmula con miles", One(FormService.Fill(b, "base", "1.000"), "total").Value, "2500");
            b = FormService.SetScripts(b, "total", new(FormFormat.None, 2, FormTotal.Formula) { Formula = "base * 0.125" });
            Is("13 fórmula con 0.125", One(FormService.Fill(b, "base", "8"), "total").Value, "1");
        });
        Case("6", () =>
        {
            byte[] Drawn(double w) => new PdfDocumentBuilder().AddPage(595, 842, new PdfContentStreamBuilder().Rectangle(100, 100, w, 200).Fill()).Build();
            string old = Put("viejo.pdf", Drawn(50));
            Lacks("6 dibujo distinto sin mirarlo", Do("comparar", Drawn(300), "otro=" + old, "aspecto=no").Message, "iguales");
            Has("6 iguales de verdad", Do("comparar", Drawn(50), "otro=" + old).Message, "iguales");
            string upper = Put("mayúsculas.pdf", Written("CONTRATO de obra"));
            Lacks("6 mayúsculas", Do("comparar", Written("contrato de obra"), "otro=" + upper, "mayúsculas=sí", "aspecto=no").Message, "documentos son iguales");
        });
        Case("7", () =>
        {
            byte[] b = Do("adjuntar", Written("Firmado por García en Sevilla."), "fichero=" + Put("nota.txt", [65, 66])).Document!;
            BatchOutcome made = Batch.Run([Put("lote.pdf", b)], [new BatchStep("tachar-datos", new(ToolCatalog.Find("tachar-datos")!.Defaults()) { ["texto"] = "García" })], Path.Combine(folder, "fuera"), Fonts)[0];
            Is("7 lote con aviso", made.Look, true); Is("7 lote con algo tachado", made.Nothing, false);
            made = Batch.Run([Put("lote2.pdf", Written("Nada que ver"))], [new BatchStep("tachar-datos", new(ToolCatalog.Find("tachar-datos")!.Defaults()) { ["texto"] = "García" })], Path.Combine(folder, "fuera"), Fonts)[0];
            Is("7 lote sin nada que tachar", made.Nothing, true);
        });
        Case("10", () =>
        {
            using var bitmap = new SkiaSharp.SKBitmap(1200, 900);
            for (int y = 0; y < 900; y++) for (int x = 0; x < 1200; x++) bitmap.SetPixel(x, y, new((byte)(x / 5), (byte)(y / 4), 90));
            using var jpg = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 90);
            byte[] photo = CalioPdf.Core.Creation.Importer.ToPdf(Put("foto.jpg", jpg.ToArray()), Fonts, new CalioPdf.Core.Creation.ImportOptions(), default).Pdf;
            string report = string.Join("\n", Do("imprenta", photo, "sangrado=0").Report.Select(r => r.Item1 + ": " + r.Item2));
            Has("10 foto RGB", report, "RGB");
            byte[] black = new PdfDocumentBuilder().AddPage(595, 842, new PdfContentStreamBuilder().Rectangle(100, 100, 50, 200).Fill()).Build();
            Lacks("10 solo negro", string.Join("\n", Do("imprenta", black, "sangrado=0").Report.Select(r => r.Item1 + ": " + r.Item2)), "RGB");
        });
        Case("21", () =>
        {
            var spec = new OverlaySpec { Kind = OverlayKind.Area, Scale = new MeasureScale(0.01, "m", 2) };
            double Area(params (double, double)[] p) => Math.Round(Takeoff.Of(spec, p)!.Main.Value, 2);
            Is("21 cuadrado", Area((0, 0), (1000, 0), (1000, 1000), (0, 1000)), 100.0);
            Is("21 lazo", Area((0, 1000), (1000, 0), (1000, 1000), (0, 0)), 50.0);
            Is("21 al revés", Area((0, 1000), (1000, 1000), (1000, 0), (0, 0)), 100.0);
        });
        Case("20", () => { Is("20 medida «0.125 m»", SheetWriter.Number("0.125")?.Value, 0.125); });
        // ── Lo que encontró el repaso de la 1.6.0 (repaso-160.md)
        byte[] Lock(byte[] b, string user, string owner, bool change) => PdfDocumentEncryptionWriter.EncryptWithPasswordsWithReport(PdfDocument.Open(b), new PdfPasswordEncryptionOptions
        {
            UserPassword = user, OwnerPassword = owner, Algorithm = PdfPasswordEncryptionAlgorithm.Aes256Cbc, AllowLowQualityPrinting = true, AllowHighQualityPrinting = change, AllowDocumentModification = change,
            AllowContentCopying = change, AllowAnnotationModification = change, AllowFormFilling = true, AllowDocumentAssembly = change
        }, allowSignatureInvalidation: true, replaceDanglingReferences: true).Data.ToArray();
        string Opens(string path, string? word) { try { using var d = CalioPdf.Core.Rendering.PdfiumDocument.Open(File.ReadAllBytes(path), word); return d.AllAllowed ? "entero" : "con límites"; } catch (UnauthorizedAccessException) { return "no"; } }
        void Mark(DocumentSession s) { byte[] Put(byte[] b) => Box(b, "Nueva" + s.Version, 300); s.Push(Put(s.Bytes), new OtherChange(Put)); }
        Case("R1", () =>
        {
            string path = Put("libre.pdf", Lock(Blank, "", "nadie", change: true));
            using var s = DocumentSession.Open(path);
            Is("R1 pregunta por la contraseña", s.LosesPassword, false);
            Mark(s); s.KeepPassword(); s.Save(path);
            Is("R1 se guarda y se abre", Opens(path, null), "entero");
        });
        Case("R2", () =>
        {
            string path = Put("rellenar.pdf", Lock(Box(Blank, "Base", 500), "abrir", "permisos", change: false));
            using var s = DocumentSession.Open(path, "abrir");
            Is("R2 deja rellenar y no cambiar", (s.CanFill, s.CanModify), (true, false));
            byte[] Fill(byte[] b) => FormService.Fill(b, "Base", "250");
            s.Push(Fill(s.Bytes), new OtherChange(Fill));
            s.KeepLimits(); s.Save(path);
            Is("R2 la de permisos ya no vale en el guardado", Opens(path, "permisos"), "no");
            Is("R2 una contraseña mala", s.Unlock("otra"), false);
            Is("R2 la de abrirlo no quita los límites", s.Unlock("abrir"), false);
            Is("R2 la de permisos, sí, aunque se haya guardado", s.Unlock("permisos"), true);
            Is("R2 queda por guardar y se puede cambiar", (s.Dirty, s.CanModify, s.LosesPassword), (true, true, true));
            Is("R2 lo rellenado sigue", One(s.Bytes, "Base").Value, "250");
            s.KeepPassword(); s.Save(path);
            Is("R2 sigue como venía", (Opens(path, null), Opens(path, "abrir"), Opens(path, "permisos")), ("no", "con límites", "entero"));
        });
        Case("R3", () =>
        {
            string path = Put("dos.pdf", Lock(Blank, "abrir", "permisos", change: false));
            using (var owner = DocumentSession.Open(path, "permisos")) Is("R3 con la de permisos avisa de la otra", owner.OtherMayOpen, true);
            string one = Put("una.pdf", Lock(Blank, "abrir", "permisos", change: true));
            using (var user = DocumentSession.Open(one, "abrir")) Is("R3 con la de abrirlo no", user.OtherMayOpen, false);
        });
        Case("R5", () =>
        {
            SheetBlock Rows(params string[][] rows) => new([.. rows.Select(r => (IReadOnlyList<SheetCell?>)[.. r.Select(c => new SheetCell(c))])], [100, 100, 100], Ruled: true, Table: true);
            string spanish = Sheet(SheetWriter.Excel([("Hoja", [Rows(["1.01", "12,500", "3,250"], ["1.02", "7,750", "1,125"])])])), plain = Sheet(SheetWriter.Excel([("Hoja", [Rows(["Screws", "1,250", "2.50"], ["Nuts", "3,400", "1.250"])])]));
            Has("R5 mediciones con la partida numerada", spanish, "<v>12.5</v>"); Lacks("R5 mediciones con la partida numerada", spanish, "12500");
            Has("R5 la inglesa sin miles con decimales", plain, "<v>1250</v>"); Has("R5 tres decimales en inglés", plain, "<v>1.25</v>");
        });
        Case("R6", () =>
        {
            if (OperatingSystem.IsWindows())
            {
                string busy = Put("abierto.xlsx", [1]);
                using var other = new FileStream(busy, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                try { SafeFile.Write(busy, [2]); Is("R6 abierto en otro programa", "se ha escrito", "no"); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Has("R6 abierto en otro programa", Reason.Of(e), "otro programa tiene abierto"); }
                return;
            }
            string real = Put("real.xlsx", [1]), link = Path.Combine(folder, "enlace.xlsx");
            File.CreateSymbolicLink(link, real);
            SafeFile.Write(link, [2, 3]);
            Is("R6 un enlace sigue siendo un enlace", (File.ResolveLinkTarget(link, true)?.FullName, File.ReadAllBytes(real).Length), (real, 2));
        });
        Case("R10", () =>
        {
            var line = new CalioPdf.Core.Creation.DocumentLine("Tornillo", 1000, CalioPdf.Core.Creation.Money.Round(1 / 1.21m, 10), 21) { Whole = 1 };
            var paper = new CalioPdf.Core.Creation.BusinessDocument { Lines = [line] };
            Is("R10 la base y el IVA cuadran", (paper.Base, paper.Taxes[0].Tax, paper.Total), (826.45m, 173.55m, 1000m));
            Has("R10 el presupuesto entero", string.Concat(CalioPdf.Core.Rendering.PdfiumDocument.Open(Do("presupuesto", [], "mi-nombre=Yo", "cliente=Tú", "con-iva=sí", "tipo=presupuesto", "líneas=Tornillo\t1000\t1\t21").Document!).GetText(0).Letters.Select(l => l.Text)), "826,45");
        });
        Directory.Delete(folder, true);
        Console.WriteLine($"{(_bad == 0 ? "bien    " : "FALLO   ")}verdades: {_all} comprobaciones, {_bad} mal");
        return _bad == 0 ? 0 : 1;
    }
}
