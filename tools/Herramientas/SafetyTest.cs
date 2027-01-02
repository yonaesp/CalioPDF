using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CalioPdf.Core.Access;
using CalioPdf.Core.Conversion;
using CalioPdf.Core.Creation;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using CalioPdf.Core.Signing;
using CalioPdf.Core.Tools;

namespace CalioPdf.Tools;

/// <summary>Ficheros hechos con mala idea, y lo que se promete al tachar y limpiar: cada prueba es un fallo que hubo (auditoría de la 1.1.0, docs/seguridad-1.1.0.md).
/// Herramientas seguridad [nombre…]. Cada una tiene 20 s: colgarse también es fallar.</summary>
internal static partial class SafetyTest
{
    /// <summary>La clave con la que el programa guarda la ficha de lo que añade.</summary>
    private const string SpecKey = "EditorPDF";
    private static readonly FontResolver Fonts = new(SystemFontIndex.Build());

    public static int Run(string[] only)
    {
        int bad = 0, good = 0;
        foreach (var (name, test) in All().Concat(Second()).Concat(Third()).Concat(Fourth()).Concat(Fifth()).Concat(Sixth()).Concat(Seventh()))
        {
            if (only.Length > 0 && !only.Contains(name)) continue;
            var clock = Stopwatch.StartNew();
            string? wrong = "no acaba";
            // 1 MB de pila, la de los hilos de la aplicación: con la de Linux (8 MB) no se vería lo que se mete dentro de sí mismo.
            var thread = new Thread(() => { try { wrong = test(); } catch (Exception e) { wrong = $"{e.GetType().Name}: {e.Message}"; } }, 1 << 20) { IsBackground = true };
            thread.Start();
            if (!Ends(thread, 20)) wrong = "no acaba en 20 s";
            if (wrong is null) good++; else bad++;
            Console.WriteLine($"{(wrong is null ? "bien   " : "FALLO  ")} {name} ({clock.ElapsedMilliseconds} ms){(wrong is null ? "" : $": {wrong}")}");
        }
        Console.WriteLine($"{good} bien, {bad} mal");
        return bad == 0 && good > 0 ? 0 : 1;
    }

    /// <summary>Espera a que acabe, con tantos segundos de trabajo del procesador. Con el servidor cargado el reloj corre y el programa no: por el reloj solo, a carga 20 fallaban tres que van bien. Parado sin trabajar, seis veces más y se da por colgado.</summary>
    private static bool Ends(Thread thread, int seconds)
    {
        var clock = Stopwatch.StartNew();
        TimeSpan from = Process.GetCurrentProcess().TotalProcessorTime, most = TimeSpan.FromSeconds(seconds);
        while (!thread.Join(250))
            if (clock.Elapsed > most * 6 || clock.Elapsed > most && Process.GetCurrentProcess().TotalProcessorTime - from > most) return false;
        return true;
    }

    // ───────────────────────── Piezas ─────────────────────────

    /// <summary>Un PDF con esos objetos: el primero es el número 1 y es el documento.</summary>
    private static byte[] Pdf(IEnumerable<string> objects, string trailer = "")
    {
        var text = new StringBuilder("%PDF-1.7\n");
        var at = new List<int>();
        foreach (string o in objects) { at.Add(text.Length); text.Append(at.Count).Append(" 0 obj\n").Append(o).Append("\nendobj\n"); }
        int table = text.Length;
        text.Append("xref\n0 ").Append(at.Count + 1).Append("\n0000000000 65535 f \n");
        foreach (int o in at) text.Append(o.ToString("0000000000")).Append(" 00000 n \n");
        text.Append("trailer\n<</Size ").Append(at.Count + 1).Append("/Root 1 0 R").Append(trailer).Append(">>\nstartxref\n").Append(table).Append("\n%%EOF\n");
        return Encoding.Latin1.GetBytes(text.ToString());
    }

    private static string Stream(string data, string entries = "") => $"<</Length {data.Length}{entries}>>\nstream\n{data}\nendstream";

    /// <summary>Una página con ese dibujo. Los objetos de más empiezan en el 6.</summary>
    private static byte[] Page(string content, string page = "", string root = "", string resources = "", string box = "/MediaBox[0 0 400 400]", string trailer = "", params string[] more) =>
        Pdf([$"<</Type/Catalog/Pages 2 0 R{root}>>", "<</Type/Pages/Kids[3 0 R]/Count 1>>", $"<</Type/Page/Parent 2 0 R{box}/Contents 4 0 R/Resources<</Font<</F1 5 0 R>>{resources}>>{page}>>",
            Stream(content), "<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>>", .. more], trailer);

    private static string Say(string text, int x = 50, int y = 300) => $"BT /F1 14 Tf {x} {y} Td ({text}) Tj ET\n";

    private static ToolResult Tool(string id, byte[] pdf, params (string, string)[] values)
    {
        DocumentTool tool = ToolCatalog.Find(id)!;
        var all = tool.Defaults();
        foreach (var (k, v) in values) all[k] = v;
        return ToolCatalog.Run(tool, new ToolInput(pdf, "prueba.pdf", all, Fonts));
    }

    private static string Text(byte[] pdf, int page = 0)
    {
        using PdfiumDocument d = PdfiumDocument.Open(pdf);
        return string.Concat(d.GetText(page).Letters.Select(l => l.Text));
    }

    /// <summary>Todo lo que hay escrito dentro del fichero, abierto y sin comprimir.</summary>
    private static string Inside(byte[] pdf)
    {
        var all = new StringBuilder(Encoding.Latin1.GetString(pdf)).Append(Encoding.BigEndianUnicode.GetString(pdf)).Append(Encoding.BigEndianUnicode.GetString(pdf, 1, pdf.Length - 1));
        string raw = Encoding.Latin1.GetString(pdf);
        foreach (System.Text.RegularExpressions.Match hex in System.Text.RegularExpressions.Regex.Matches(raw, "<FEFF([0-9A-Fa-f]+)>")) all.Append(Encoding.BigEndianUnicode.GetString(Convert.FromHexString(hex.Groups[1].Value)));
        for (int at = 0; (at = raw.IndexOf("stream", at, StringComparison.Ordinal)) >= 0; at += 6)
        {
            int from = at + 6;
            if (at >= 3 && raw.AsSpan(at - 3, 3).SequenceEqual("end")) continue;
            while (from < raw.Length && raw[from] is '\r' or '\n') from++;
            try
            {
                using var zlib = new ZLibStream(new MemoryStream(pdf, from, pdf.Length - from), CompressionMode.Decompress);
                using var output = new MemoryStream();
                zlib.CopyTo(output);
                string plain = Encoding.Latin1.GetString(output.ToArray());
                all.Append(plain).Append(Encoding.BigEndianUnicode.GetString(output.ToArray()));
                foreach (System.Text.RegularExpressions.Match hex in System.Text.RegularExpressions.Regex.Matches(plain, "<FEFF([0-9A-Fa-f]+)>")) all.Append(Encoding.BigEndianUnicode.GetString(Convert.FromHexString(hex.Groups[1].Value)));
            }
            catch (Exception e) when (e is InvalidDataException or IOException) { }
        }
        return all.ToString();
    }

    private static byte[] Saved(byte[] before, byte[] after)
    {
        using DocumentSession session = DocumentSession.FromBytes(before);
        session.Push(after, new OtherChange(_ => after));
        return session.BuildSaveBytes().Bytes;
    }

    private static string? No(string where, params string[] what) => what.FirstOrDefault(w => where.Contains(w, StringComparison.OrdinalIgnoreCase)) is { } left ? $"queda «{left}»" : null;
    private static string? Yes(bool ok, string wrong) => ok ? null : wrong;

    /// <summary>Tiene que decir que no con un error normal, o hacerlo: lo que no puede es cerrarse ni colgarse.</summary>
    private static string? Survives(Action what)
    {
        try { what(); return null; }
        catch (Exception e) when (e is NotSupportedException or InvalidDataException or IOException || TextEditService.IsEngineRefusal(e)) { return null; }
    }

    private static string Temp(string name, byte[] data)
    {
        string path = Path.Combine(Directory.CreateTempSubdirectory("seguridad-").FullName, name);
        File.WriteAllBytes(path, data);
        return path;
    }

    private static byte[] Docx(string body)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
        {
            void Put(string name, string text) { using var w = new StreamWriter(zip.CreateEntry(name).Open()); w.Write(text); }
            Put("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"xml\" ContentType=\"application/xml\"/></Types>");
            Put("word/document.xml", $"<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>{body}</w:body></w:document>");
        }
        return output.ToArray();
    }

    // ───────────────────────── Las pruebas ─────────────────────────

    private static IEnumerable<(string, Func<string?>)> All()
    {
        yield return ("tachar-fuera-de-la-página", () =>
        {
            byte[] pdf = Page(Say("Contrato de Juan Garrido"), root: "/Outlines 6 0 R/Metadata 9 0 R", trailer: "/Info 8 0 R", more:
                ["<</Type/Outlines/First 7 0 R/Last 7 0 R/Count 1>>", "<</Title(Ficha de Juan Garrido)/Parent 6 0 R/Dest[3 0 R/Fit]>>", "<</Title(Juan Garrido, contrato)/Author(Otra persona)>>",
                    Stream("<?xpacket?><x><dc:title>Juan Garrido, contrato</dc:title></x>", "/Type/Metadata/Subtype/XML")]);
            ToolResult r = Tool("tachar-datos", pdf, ("texto", "Juan Garrido"));
            if (r.Document is null) return "no ha tachado nada: " + r.Message;
            string all = Inside(Saved(pdf, r.Document));
            return No(all, "Garrido") ?? Yes(all.Contains("Otra persona"), "se ha llevado también el autor");
        });
        yield return ("tachar-solo-en-propiedades", () =>
        {
            byte[] pdf = Page(Say("Nada que ver"), trailer: "/Info 6 0 R", more: "<</Title(Expediente de Garrido)>>");
            ToolResult r = Tool("tachar-datos", pdf, ("texto", "Garrido"));
            return r.Document is null ? "no lo ha encontrado" : No(Inside(Saved(pdf, r.Document)), "Garrido");
        });
        yield return ("tachar-el-más-largo", () =>
        {
            byte[] pdf = Page(Say("Firmado por Juan", 50, 300) + Say("Garrido Soler en Madrid", 50, 284));
            return No(Text(Tool("tachar-datos", pdf, ("texto", "Juan\nJuan Garrido Soler")).Document!), "Juan", "Garrido", "Soler");
        });
        yield return ("tachar-teléfonos-fijos", () =>
        {
            byte[] pdf = Page(Say("Oficina 91 123 45 67 y 96-543-21-00", 50, 340) + Say("Casa (93) 234 56 78 o +34 91 765 43 21", 50, 320) + Say("Pedido 12 345 67 89 del 2026", 50, 300));
            string left = Text(Tool("tachar-datos", pdf, ("teléfono", "sí")).Document!);
            return No(left, "123 45", "543-21", "234 56", "765 43") ?? Yes(left.Contains("12 345 67 89"), "ha tachado un número de pedido");
        });
        yield return ("tachar-avisa-de-lo-escaneado", () =>
        {
            byte[] pdf = Page("q 400 0 0 400 0 0 cm /I1 Do Q", resources: "/XObject<</I1 6 0 R>>", more: Stream(new string('z', 300), "/Type/XObject/Subtype/Image/Width 10/Height 10/BitsPerComponent 8/ColorSpace/DeviceRGB"));
            ToolResult r = Tool("tachar-datos", pdf, ("texto", "Garrido"));
            return Yes(r.NothingDone && r.Message.Contains("OCR"), "no avisa: " + r.Message);
        });
        yield return ("limpiar-acciones", () =>
        {
            byte[] pdf = Page(Say("Hola"), page: "/AA<</O 6 0 R>>/Annots[7 0 R 9 0 R]", root: "/Names<</JavaScript<</Names[(a)6 0 R]>>>>/AcroForm<</Fields[9 0 R]>>", more:
                ["<</S/JavaScript/JS(app.alert\\(1\\))>>", "<</Type/Annot/Subtype/Link/Rect[10 10 50 50]/A 8 0 R>>", "<</S/GoTo/D[3 0 R/Fit]/Next[<</S/Launch/F(calc.exe)>>]>>",
                    "<</Type/Annot/Subtype/Widget/FT/Tx/T(uno)/Rect[60 60 90 90]/AA<</K<</S/JavaScript/JS(app.launchURL\\(1\\))>>>>>>"]);
            string all = Inside(Saved(pdf, Tool("limpiar", pdf).Document!));
            return No(all, "app.alert", "app.launchURL", "calc.exe", "/JavaScript", "/Launch") ?? Yes(all.Contains("/GoTo"), "se ha llevado un enlace normal") ?? Yes(all.Contains("/Widget"), "se ha llevado la casilla");
        });
        yield return ("limpiar-texto-invisible", () =>
        {
            byte[] pdf = Page(Say("A la vista") + "/Span <</ActualText(Dato secreto)>> BDC BT 3 Tr /F1 12 Tf 50 200 Td (Dato secreto) Tj ET EMC");
            string told = Tool("limpiar", pdf).Message, all = Inside(Saved(pdf, Tool("limpiar", pdf, ("invisible", "sí")).Document!));
            return Yes(told.Contains("invisible"), "no avisa de que queda: " + told) ?? No(all, "secreto") ?? Yes(all.Contains("A la vista"), "se ha llevado lo que se ve");
        });
        yield return ("limpiar-avisa-de-lo-recortado", () =>
            Yes(Tool("limpiar", Page(Say("Hola"), page: "/CropBox[0 0 200 200]")).Message.Contains("recortada"), "no lo dice"));
        yield return ("límites-del-autor", () =>
        {
            byte[] locked = Tool("proteger", Page(Say("Hola")), ("permisos", "dueño"), ("copiar", "no")).Document!;
            try { Tool("desproteger", locked); return "los quita sin la contraseña de permisos"; }
            catch (ToolError) { }
            return Yes(Tool("desproteger", locked, ("clave", "dueño")).Document is not null, "con la contraseña buena tampoco deja");
        });
        yield return ("imagen-borrada", () =>
        {
            byte[] pdf = Page(Say("Hola") + "q 100 0 0 100 50 50 cm /I1 Do Q", resources: "/XObject<</I1 6 0 R>>", more: Stream(string.Concat(Enumerable.Repeat("SECRETO-IMAGEN", 22))[..300], "/Type/XObject/Subtype/Image/Width 10/Height 10/BitsPerComponent 8/ColorSpace/DeviceRGB"));
            PageObject image;
            using (DocumentSession s = DocumentSession.FromBytes(pdf)) image = s.GetImages(0).Single();
            using var other = new SkiaSharp.SKBitmap(8, 8);
            other.Erase(SkiaSharp.SKColors.Green);
            return No(Inside(Saved(pdf, PageSurgeon.Delete(pdf, image))), "SECRETO-IMAGEN") ?? No(Inside(Saved(pdf, ImageSwap.Replace(pdf, image, other))), "SECRETO-IMAGEN");
        });
        yield return ("etiquetas-en-círculo", () =>
        {
            byte[] pdf = Page(Say("Hola"), page: "/Annots[6 0 R]", root: "/StructTreeRoot 7 0 R", more: ["<</Type/Annot/Subtype/Square/Rect[10 10 50 50]/StructParent 5>>", "<</Type/StructTreeRoot/ParentTree 8 0 R>>",
                "<</Kids[8 0 R 9 0 R 9 0 R 9 0 R 9 0 R]>>", "<</Kids[8 0 R 9 0 R 8 0 R 9 0 R 8 0 R]>>"]);
            using DocumentSession s = DocumentSession.FromBytes(pdf);
            return Yes(OverlayService.Delete(pdf, s.Overlays).Length > 0, "no borra");
        });
        yield return ("firma-sin-dibujo", () =>
        {
            byte[] pdf = Page(Say("Hola"), page: "/Annots[6 0 R]", more: $"<</Type/Annot/Subtype/Stamp/Rect[10 10 90 50]/{SpecKey}({{\"Kind\":\"Signature\"}})>>");
            using DocumentSession s = DocumentSession.FromBytes(pdf);
            string path = Temp("firma.pdf", []);
            s.Save(path);
            return Yes(new FileInfo(path).Length > 200, "no guarda");
        });
        yield return ("fichas-mal-hechas", () =>
        {
            string[] specs = ["{\"Kind\":\"Ink\",\"Strokes\":[null]}", "{\"Kind\":\"Line\",\"Strokes\":[[0]]}", "{\"Kind\":\"Highlight\",\"Quads\":[[1,2]]}", "{\"Kind\":\"Text\",\"Text\":null}", "{\"Kind\":\"Text\",\"Color\":\"rojo\"}",
                "{\"Kind\":999}", "{\"Kind\":\"Seal\"}", "{\"Kind\":\"Text\",\"Size\":1e300}", "{\"Kind\":\"Callout\",\"Strokes\":[[0,0,1,1]]}", "{\"Kind\":\"Polygon\",\"Strokes\":[[0,0,1e200,1]]}"];
            foreach (string spec in specs) if (OverlaySpec.FromJson(spec) is not null) return $"da por buena {spec}";
            return Yes(OverlaySpec.FromJson("{\"Kind\":\"Line\",\"Strokes\":[[0,0,1,1]]}") is not null, "rechaza una buena");
        });
        yield return ("ondulado-kilométrico", () => Survives(() =>
        {
            byte[] pdf = Page(Say("Hola"));
            new OverlayService(Fonts).Add(pdf, 0, 0, new(0, 0, 1e6, 12), new OverlaySpec { Kind = OverlayKind.Squiggly, Quads = [[0, 0, 1e6, 0.5]] });
            new OverlayService(Fonts).Add(pdf, 0, 0, new(0, 0, 1e6, 1e6), new OverlaySpec { Kind = OverlayKind.Cloud, Strokes = [[0, 0, 1, 0, 1, 1, 0, 1]] });
        }));
        yield return ("palabra-larguísima", () => { new OverlayService(Fonts).Measure(new OverlaySpec { Kind = OverlayKind.Text, Text = new string('m', 100_000) }, 20); return null; });
        yield return ("partir-líneas-como-siempre", SameWrap);
        yield return ("comentarios-repetidos", () =>
        {
            var xml = new StringBuilder("<?xml version=\"1.0\"?><xfdf xmlns=\"http://ns.adobe.com/xfdf/\"><annots>");
            for (int i = 0; i < 2000; i++) xml.Append("<text name=\"a\" page=\"0\" rect=\"10,10,30,30\"><contents>x</contents></text><text name=\"b\" inreplyto=\"a\" page=\"0\" rect=\"10,10,30,30\"><contents>y</contents></text>");
            var all = CommentExchange.Import(Encoding.UTF8.GetBytes(xml.Append("</annots></xfdf>").ToString()));
            return Yes(all.Sum(c => c.Replies.Count) <= 2000, $"{all.Sum(c => c.Replies.Count)} respuestas de 2.000");
        });
        yield return ("imagen-que-se-contiene", () => Survives(() => Tool("comprimir", Page("q 100 0 0 100 50 50 cm /I1 Do Q", resources: "/XObject<</I1 6 0 R>>", more:
            [Stream("xxxx", "/Type/XObject/Subtype/Image/Width 10/Height 10/BitsPerComponent 8/ColorSpace/DeviceRGB/Filter/FlateDecode/DecodeParms 7 0 R"), "[7 0 R]"]))));
        yield return ("grupos-anidados", () => Survives(() => Tool("grises", Page("/X0 Do", resources: "/XObject<</X0 6 0 R>>", more:
            [.. Enumerable.Range(0, 20_000).Select(i => Stream("1 0 0 rg", $"/Type/XObject/Subtype/Form/BBox[0 0 9 9]/Resources<</XObject<</X0 {(i == 19_999 ? 6 : i + 7)} 0 R>>>>"))]))));
        yield return ("fondo-anidado", () => Survives(() =>
        {
            string path = Temp("fondo.pdf", Page(Say("Hola"), resources: "/Properties<</A 6 0 R>>", more: [.. Enumerable.Range(0, 40_000).Select(i => $"<</B {(i == 39_999 ? 5 : i + 7)} 0 R>>")]));
            Tool("fondo", Page(Say("Hola")), ("pdf", path));
        }));
        yield return ("color-de-letra-sin-fin", () => { Survives(() => Tool("grises", Page(Say("Hola"), page: "/Annots[6 0 R]", more: $"<</Type/Annot/Subtype/FreeText/Rect[10 10 90 50]/DA({new string('1', 60_000)} x)>>"))); return null; });
        yield return ("recorte-fuera-del-papel", () =>
        {
            using PdfiumDocument d = PdfiumDocument.Open(Page(Say("Hola"), page: "/CropBox[-100 -100 300 300]"));
            PageGeometry g = d.GetGeometry(0);
            return Yes(Math.Abs(g.Width - 300) < 0.1 && Math.Abs(g.CropLeft) < 0.1, $"dice {g.Width} desde {g.CropLeft}");
        });
        yield return ("recorte-heredado", () =>
        {
            byte[] pdf = Pdf(["<</Type/Catalog/Pages 2 0 R>>", "<</Type/Pages/Kids[3 0 R]/Count 1/MediaBox[0 0 400 400]/CropBox[50 60 250 360]>>", "<</Type/Page/Parent 2 0 R/Resources<<>>>>"]);
            using PdfiumDocument d = PdfiumDocument.Open(pdf);
            PageGeometry g = d.GetGeometry(0);
            return Yes(Math.Abs(g.CropLeft - 50) < 0.1 && Math.Abs(g.Height - 300) < 0.1, $"dice {g.Width} × {g.Height} desde {g.CropLeft}");
        });
        yield return ("tachar-con-recorte-raro", () =>
        {
            // La zona se elige en lo que se ve, y el motor cuenta desde su esquina: si no es la misma, se tacha otra cosa.
            byte[] pdf = Page(Say("Secreto", 100, 200) + Say("Seguir", 100, 100), page: "/CropBox[-100 -100 300 300]");
            string left = Text(Tool("tachar-datos", pdf, ("texto", "Secreto")).Document!);
            return No(left, "Secreto") ?? Yes(left.Contains("Seguir"), "se ha llevado otra línea");
        });
        yield return ("página-de-kilómetros", () =>
        {
            using PdfiumDocument d = PdfiumDocument.Open(Page(Say("Hola"), box: "/MediaBox[0 0 100000000 100000000]"));
            PageGeometry g = d.GetGeometry(0);
            return Yes(g.Width is > 0 and < 200_001 && g.Height is > 0 and < 200_001, $"dice {g.Width} × {g.Height}") ?? Yes(d.Render(0, 1).Width > 0, "no se pinta");
        });
        yield return ("tabla-de-cabecera-enorme", () => Survives(() => FormTools.Rows(Temp("ancha.csv", Encoding.UTF8.GetBytes(string.Join(';', Enumerable.Range(0, 200_000)) + "\n" + string.Concat(Enumerable.Repeat("1\n", 5000)))))));
        yield return ("nombres-de-adjunto", () => Yes(ForeignFile.SafeName(@"..\..\Inicio\x.exe") == "x.exe" && ForeignFile.SafeName("CON.txt") == "_CON.txt" && ForeignFile.CanRun("recibo.pdf.exe ") && ForeignFile.CanRun("a.LNK") && !ForeignFile.CanRun("a.pdf")
            && !ForeignFile.SafeName("cod\u202Efdp.exe").Contains('\u202E'), "alguno pasa"));
        yield return ("letra-en-otro-servidor", () => No(FontNames.Plain("file://servidor/x#Y"), ":", "/", "#", "\\"));
        yield return ("office-antiguo-de-internet", () =>
        {
            // En Linux, la marca de Windows es un fichero normal con ese nombre.
            string path = Temp("carta.doc", [1, 2, 3]);
            if (Programs.NeedsTrust(path)) return "desconfía de uno del propio equipo";
            File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
            if (!Programs.NeedsTrust(path)) return "no ve la marca";
            try { Importer.ToPdf(path, Fonts, new ImportOptions()); return "lo abre sin preguntar"; }
            catch (NotSupportedException e) when (e.Message == Programs.TrustMessage) { return null; }
        });
        yield return ("citas-anidadas", () => Survives(() => Importer.ToPdf(Temp("a.md", Encoding.UTF8.GetBytes(new string('>', 30_000) + " hola")), Fonts, new ImportOptions())));
        yield return ("tablas-de-word-anidadas", () => Survives(() => Importer.ToPdf(Temp("a.docx", Docx(string.Concat(Enumerable.Repeat("<w:tbl><w:tr><w:tc>", 5000)) + "<w:p/>" + string.Concat(Enumerable.Repeat("</w:tc></w:tr></w:tbl>", 5000)))), Fonts, new ImportOptions())));
        yield return ("celda-de-mil-millones", () => Survives(() => Importer.ToPdf(Temp("a.docx", Docx("<w:tbl><w:tr><w:tc><w:tcPr><w:gridSpan w:val=\"1000000000\"/></w:tcPr><w:p><w:r><w:t>Hola</w:t></w:r></w:p></w:tc></w:tr></w:tbl>")), Fonts, new ImportOptions())));
        yield return ("bomba-de-xml", () => Survives(() => Importer.ToPdf(Temp("a.docx", Docx("<w:p><w:r><w:t>&a;</w:t></w:r></w:p>")), Fonts, new ImportOptions())));
        yield return ("quince-mil-palabras-seguidas", () =>
        {
            var content = new StringBuilder("BT /F1 1 Tf\n");
            for (int i = 0; i < 15_000; i++) content.Append($"1 0 0 1 {i % 150 * 2.6:0.0} {395 - i / 150 * 3.9:0.0} Tm (ab) Tj\n".Replace(',', '.'));
            byte[] pdf = Page(content.Append("ET").ToString());
            _ = TextEditService.GetBlocks(TextEditService.OpenDocument(pdf), 0);
            return null;
        });
        yield return ("cuadrícula-de-casillas", () =>
        {
            var content = new StringBuilder("0.5 w\n");
            for (int i = 0; i < 600; i++) content.Append($"0 {i * 20} m 12000 {i * 20} l S {i * 20} 0 m {i * 20} 12000 l S\n");
            using PdfiumDocument d = PdfiumDocument.Open(Page(content.ToString(), box: "/MediaBox[0 0 12000 12000]"));
            _ = Survives(() => Tool("reconocer-casillas", Page(content.ToString(), box: "/MediaBox[0 0 12000 12000]")));
            return null;
        });
        yield return ("mover-entre-veinte-mil-trazos", () =>
        {
            var content = new StringBuilder("0 0 1 rg\n");
            for (int i = 0; i < 20_000; i++) content.Append($"{i % 200 * 2} {i / 200 * 4} 1.5 3 re f\n");
            byte[] pdf = Page(content.Append("1 0 0 rg 100 100 50 40 re f").ToString());
            PageObject last;
            using (PdfiumDocument d = PdfiumDocument.Open(pdf)) last = PageSurgeon.FindPaths(d, 0).Last();
            var b = last.Bounds;
            return Yes(PageSurgeon.MoveAll(pdf, 0, [new Moved(null, last, new(b.Left + 30, b.Bottom + 20, b.Right + 30, b.Top + 20))]).Length > pdf.Length, "no cambia");
        });
    }

    private const string SlowJpeg = "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAYEBQYFBAYGBQYHBwYIChAKCgkJChQODwwQFxQYGBcUFhYaHSUfGhsjHBYWICwgIyYnKSopGR8tMC0oMCUoKSj/2wBDAQcHBwoIChMKChMoGhYaKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCj/wgARCAAYABgDASIAAhEBAxEB/8QAFgABAQEAAAAAAAAAAAAAAAAAAAQG/8QAFgEBAQEAAAAAAAAAAAAAAAAAAAYD/9oADAMBAAIQAxAAAAHLpW9bUlEYuY0D/8QAFRABAQAAAAAAAAAAAAAAAAAAABH/2gAIAQEAAQUCqqqqqq//xAAXEQEAAwAAAAAAAAAAAAAAAAAAAhMV/9oACAEDAQE/AdBoLprpv//EABcRAQADAAAAAAAAAAAAAAAAAAACExX/2gAIAQIBAT8BzGYogog//8QAFBABAAAAAAAAAAAAAAAAAAAAMP/aAAgBAQAGPwIf/8QAFBABAAAAAAAAAAAAAAAAAAAAMP/aAAgBAQABPyEf/wD/2gAMAwEAAgADAAAAEMcf/wD/xAAWEQEBAQAAAAAAAAAAAAAAAAAAYXH/2gAIAQMBAT8Q22ss/8QAFhEBAQEAAAAAAAAAAAAAAAAAAGFx/9oACAECAQE/EMMJpv/EABUQAQEAAAAAAAAAAAAAAAAAAABx/9oACAEBAAE/ELWta1rWt//Z";

    /// <summary>Lo que salió al volver a mirar los arreglos (docs/seguridad-1.1.0-segunda.md).</summary>
    private static IEnumerable<(string, Func<string?>)> Second()
    {
        yield return ("etiquetas-sin-fondo", () =>
        {
            const int Deep = 60_000;
            string[] chain = [.. Enumerable.Range(0, Deep).Select(i => i == Deep - 1 ? "<</Nums[5 1 0 R]>>" : $"<</Kids[{i + 9} 0 R]>>")];
            byte[] pdf = Page(Say("Hola"), page: "/StructParents 5/Annots[6 0 R]", root: "/MarkInfo<</Marked true>>/StructTreeRoot 7 0 R", more: ["<</Type/Annot/Subtype/Square/Rect[10 10 50 50]/StructParent 5>>", "<</Type/StructTreeRoot/ParentTree 8 0 R>>", .. chain]);
            return Survives(() => { using DocumentSession s = DocumentSession.FromBytes(pdf); OverlayService.Delete(pdf, s.Overlays); })
                ?? Survives(() => ImageDescription.Read(pdf, new PageObject(0, PageObjectKind.Image, new(0, 0, 10, 10), 0)));
        });
        yield return ("cambiar-mientras-se-guarda", () =>
        {
            string kids = string.Concat(Enumerable.Range(0, 1500).Select(i => $"{i + 4} 0 R "));
            byte[] pdf = Pdf(["<</Type/Catalog/Pages 2 0 R>>", $"<</Type/Pages/Kids[{kids}]/Count 1500/MediaBox[0 0 400 400]>>", "<<>>", .. Enumerable.Range(0, 1500).Select(_ => "<</Type/Page/Parent 2 0 R/Resources<<>>>>")]);
            foreach (int wait in new[] { 0, 20, 60, 150 })
            {
                using DocumentSession s = DocumentSession.FromBytes(pdf);
                byte[] Turn(byte[] b, int page) => PageOperations.Rotate(b, [page], true);
                s.Push(Turn(s.Bytes, 0), new OtherChange(b => Turn(b, 0)));
                byte[] later = Turn(s.Bytes, 1);
                string path = Temp("a.pdf", []);
                Task saving = Task.Run(() => s.Save(path));
                Thread.Sleep(wait);
                s.Push(later, new OtherChange(b => Turn(b, 1)));
                saving.Wait();
                using PdfiumDocument written = PdfiumDocument.Open(File.ReadAllBytes(path));
                if (!s.Dirty && written.GetGeometry(1).Rotation == 0) return $"da por guardado un cambio hecho a los {wait} ms";
            }
            return null;
        });
        yield return ("quitar-contraseña-y-deshacer", () =>
        {
            byte[] pdf = Page(Say("Hola"));
            using DocumentSession s = DocumentSession.FromBytes(pdf);
            s.Protect(new KillerPdf.Engine.Security.PdfPasswordEncryptionOptions { UserPassword = "a", OwnerPassword = "b" });
            s.Save(Temp("a.pdf", []));
            s.Protect(null);
            s.Push(PageOperations.Rotate(s.Bytes, [0], true), new OtherChange(b => PageOperations.Rotate(b, [0], true)));
            s.Undo();
            return Yes(s.Dirty, "dice que no hay nada que guardar, y el fichero sigue con contraseña");
        });
        yield return ("tachar-solo-fuera-de-la-página", () => No(Inside(Tool("tachar-datos", Page(Say("Hola"), trailer: "/Info<</Title(Contrato de Garrido)>>"), ("texto", "Garrido")).Document!), "Garrido"));
        yield return ("tachar-el-más-largo-en-propiedades", () => No(Inside(Tool("tachar-datos", Page(Say("Hola"), trailer: "/Info<</Title(De Juan Perezoso)>>"), ("texto", "Juan\nJuan Perezoso")).Document!), "Perezoso"));
        yield return ("sello-de-tiempo-que-tapa", LateStamp);
        yield return ("teléfonos-y-números-de-libro", () =>
        {
            string left = Text(Tool("tachar-datos", Page(Say("ISBN 978-84-376-0494-7") + Say("Tel 91 123 45 67", y: 200)), ("teléfono", "sí")).Document!);
            return No(left, "123 45", "1234567") ?? Yes(left.Contains("978-84-376-0494-7"), $"se lleva el número del libro: {left}");
        });
        yield return ("limpiar-no-se-lleva-dibujos", () =>
        {
            byte[] pdf = Page("/AA Do 1 0 0 1 0 -80 cm /JS Do 1 0 0 1 0 -80 cm /JavaScript Do", resources: "/XObject<</AA 6 0 R/JS 6 0 R/JavaScript 6 0 R>>", more: Stream("BT /F1 14 Tf 50 300 Td (Dibujo) Tj ET", "/Type/XObject/Subtype/Form/BBox[0 0 400 400]/Resources<</Font<</F1 5 0 R>>>>"));
            return Yes(Text(Tool("limpiar", pdf).Document!).Split("Dibujo").Length == 4, "borra cosas de la página por cómo se llaman");
        });
        yield return ("limpiar-avisa-del-código-xfa", () =>
            Yes(Tool("limpiar", Page(Say("Hola"), root: "/AcroForm<</Fields[]/XFA 6 0 R>>", more: Stream("<template><script>app.alert(1)</script></template>")), ("formularios", "no")).Message.Contains("XFA"), "no lo dice"));
        yield return ("texto-invisible-con-su-copia-aparte", () =>
        {
            byte[] pdf = Page(Say("Hola") + "/Span /MC0 BDC BT 3 Tr /F1 9 Tf 10 10 Td (abc) Tj ET EMC", resources: "/Properties<</MC0 6 0 R>>", more: "<</ActualText(SECRETO-OCR)>>");
            return No(Inside(Saved(pdf, Tool("limpiar", pdf, ("invisible", "sí")).Document!)), "SECRETO-OCR");
        });
        yield return ("firmado-dice-que-queda-dentro", () =>
        {
            byte[] pdf = Page(Say("Hola"), page: "/Annots[6 0 R]", root: "/AcroForm<</SigFlags 3/Fields[6 0 R]>>", more: ["<</Type/Annot/Subtype/Widget/FT/Sig/T(f)/Rect[0 0 0 0]/F 132/V 7 0 R>>", "<</Type/Sig/Filter/Adobe.PPKLite/SubFilter/adbe.pkcs7.detached/ByteRange[0 1 2 3]/Contents<00>>>"]);
            using DocumentSession s = DocumentSession.FromBytes(pdf);
            byte[] Mark(byte[] b) => new OverlayService(Fonts).Add(b, 0, 0, new(10, 10, 60, 60), new OverlaySpec { Kind = OverlayKind.Rectangle });
            s.Push(Mark(s.Bytes), new OtherChange(Mark));
            s.BuildSaveBytes();
            return Yes(s.NotCleanBecause is not null, "no lo dice");
        });
        yield return ("imagen-borrada-con-lista-compartida", () =>
        {
            string secret = string.Concat(Enumerable.Repeat("SECRETO-IMAGEN", 22))[..300];
            byte[] Two(string second) => Pdf(["<</Type/Catalog/Pages 2 0 R>>", "<</Type/Pages/Kids[3 0 R 4 0 R]/Count 2/MediaBox[0 0 400 400]>>", "<</Type/Page/Parent 2 0 R/Resources 5 0 R/Contents 6 0 R>>", "<</Type/Page/Parent 2 0 R/Resources 5 0 R/Contents 7 0 R>>",
                "<</XObject<</I1 8 0 R>>>>", Stream("q 100 0 0 100 50 50 cm /I1 Do Q"), Stream(second), Stream(secret, "/Type/XObject/Subtype/Image/Width 10/Height 10/BitsPerComponent 8/ColorSpace/DeviceRGB")]);
            foreach (string second in new[] { "0 0 10 10 re f", "q 90 0 0 90 50 50 cm /I1 Do Q" })
            {
                byte[] pdf = Two(second);
                PageObject image;
                using (DocumentSession s = DocumentSession.FromBytes(pdf)) image = s.GetImages(0).Single();
                byte[] made = Saved(pdf, PageSurgeon.Delete(pdf, image));
                using PdfiumDocument d = PdfiumDocument.Open(made);
                bool uses = second.Contains("Do");
                if (!uses && No(Inside(made), "SECRETO-IMAGEN") is { } left) return left;
                if (d.GetImages(1).Count != (uses ? 1 : 0)) return "estropea la otra página";
            }
            return null;
        });
        yield return ("foto-con-vídeo-dentro", () =>
        {
            using var picture = new SkiaSharp.SKBitmap(40, 40);
            picture.Erase(SkiaSharp.SKColors.Orange);
            foreach (byte[] photo in new[] { picture.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 80).ToArray(), Convert.FromBase64String(SlowJpeg) })
            {
                byte[] with = [.. photo[..2], 0xFF, 0xE1, 0, 14, .. "GPS-SECRETO!"u8, .. photo[2..], .. "VIDEO-SECRETO"u8], clean = JpegInfo.WithoutPrivate(with);
                if (!clean.AsSpan().SequenceEqual(photo)) return $"la foto no queda como era ({clean.Length} de {photo.Length})";
                if (No(Inside(Importer.Pictures(PictureReader.Read(with), new ImportOptions("imagen"))), "GPS-SECRETO", "VIDEO-SECRETO") is { } left) return left;
            }
            return null;
        });
        yield return ("adjuntos-pegados-con-un-clip", () => Yes(InfoTools.HasAttachments(TextEditService.OpenDocument(Page(Say("Hola"), page: "/Annots[6 0 R]", more: "<</Type/Annot/Subtype/FileAttachment/Rect[1 1 9 9]/FS<</Type/Filespec/F(a.txt)>>>>"))), "no los ve"));
        yield return ("celdas-que-no-son-fórmulas", () =>
        {
            foreach (string plain in new[] { "-", "-15 kg", "+34 600", "- uno" }) if (SheetWriter.Cell(plain) != plain) return $"cambia «{plain}»";
            foreach (string bad in new[] { "=1+1", "@SUM(1)", "+cmd|' /C calc'!A0", "-HYPERLINK(1)" }) if (!SheetWriter.Cell(bad).TrimStart('"').StartsWith('\'')) return $"deja «{bad}»";
            return null;
        });
        yield return ("ficha-a-medias", () =>
        {
            // Lo que no dice la ficha se queda como en una nueva: el JSON generado al compilar puede poner nulos y ceros.
            if (OverlaySpec.FromJson("{\"Kind\":\"Text\",\"Text\":\"a\"}") is not { } half) return "la rechaza";
            if (half != new OverlaySpec { Kind = OverlayKind.Text, Text = "a" }) return $"queda con {half}";
            var full = new OverlaySpec { Kind = OverlayKind.Distance, Text = "ñ €", Family = "Lato", Bold = true, Size = 9, Color = "#C00000", Fill = "#FFFFFF", Stroke = 0, Opacity = 0.5, Align = TextAlign.Right, Strokes = [[0, 0, 1, 1]], Scale = new MeasureScale(0.5, "m", 0) };
            string json = full.ToJson();
            return Yes(OverlaySpec.FromJson(json) is { } back && back.ToJson() == json && back.Stroke == 0 && back.Scale?.Decimals == 0 && json.Contains("\"Kind\":\"Distance\""), json);
        });
        yield return ("medidas-imposibles", () => Yes(OverlaySpec.FromJson("{\"Kind\":\"Distance\",\"Strokes\":[[0,0,1,1]],\"Scale\":{\"PerPoint\":1,\"Unit\":\"m\",\"Decimals\":999999999}}") is null, "la da por buena"));
        yield return ("comentario-que-no-cabe", () =>
        {
            using DocumentSession s = DocumentSession.FromBytes(Page(Say("Hola"), page: "/Annots[6 0 R]", more: $"<</Type/Annot/Subtype/FreeText/DA(/Helv 12 Tf 0 g)/Rect[10 10 90 50]/Contents({new string('x', 150_000)})>>"));
            return Yes(s.Overlays.Single().Spec is null, "deja cambiarlo, y perdería lo que falta");
        });
        yield return ("nube-de-veinte-mil-lados", () =>
        {
            var random = new Random(1);
            byte[] made = [];
            if (Survives(() => made = new OverlayService(Fonts).Add(Page(Say("Hola")), 0, 0, new(0, 0, 1e5, 1e5), new OverlaySpec { Kind = OverlayKind.Cloud, Strokes = [[.. Enumerable.Range(0, 40_000).Select(_ => random.NextDouble())]] })) is { } wrong) return wrong;
            return Yes(made.Length < 20_000_000, $"ocupa {made.Length / 1_000_000} MB");
        });
        yield return ("la-misma-tabla-en-mil-letras", () =>
        {
            string map = "1 beginbfchar\n" + string.Concat(Enumerable.Range(0, 60_000).Select(i => $"<{i % 65536:X4}> <{0xD800:X4}>\n")) + "endbfchar";
            string fonts = string.Concat(Enumerable.Range(0, 3000).Select(i => $"/G{i} <</Type/Font/Subtype/Type0/BaseFont/A/Encoding/Identity-H/ToUnicode 6 0 R>>"));
            byte[] pdf = Page(Say("Hola"), resources: $"/ExtGState<<>>/XObject<</X 7 0 R>>", more: [Stream(map), Stream("", $"/Type/XObject/Subtype/Form/BBox[0 0 1 1]/Resources<</Font<<{fonts}>>>>")]);
            var clock = Stopwatch.StartNew();
            DocumentRepair.Fix(pdf);
            return Yes(clock.ElapsedMilliseconds < 12_000, $"tarda {clock.ElapsedMilliseconds} ms");
        });
        yield return ("recorte-que-se-respeta", () =>
        {
            using PdfiumDocument d = PdfiumDocument.Open(Page("q 0 0 60 60 re W n 1 0 0 rg 0 0 300 300 re f Q", page: ""));
            for (int n = 0; n < 2; n++) if (Math.Abs(d.GetPaths(0)[0].Object.Seen!.Value.Right - 60) > 1) return $"se da por visto hasta {d.GetPaths(0)[0].Object.Seen!.Value.Right}";
            return null;
        });
        yield return ("recorte-de-miles-de-trazos", () =>
        {
            var content = new StringBuilder("0 0 m\n");
            for (int i = 0; i < 18_000; i++) content.Append($"{i % 400} {i * 7 % 400} l\n");
            content.Append("W n\n");
            for (int i = 0; i < 6000; i++) content.Append($"{i % 390} {i / 20} 5 5 re f\n");
            using PdfiumDocument d = PdfiumDocument.Open(Page(content.ToString()));
            var clock = Stopwatch.StartNew();
            int seen = PageSurgeon.FindPaths(d, 0).Count;
            return Yes(seen > 0 && clock.ElapsedMilliseconds < 2500, $"{seen} en {clock.ElapsedMilliseconds} ms");
        });
        yield return ("código-de-casilla-enorme", () =>
        {
            string script = "AFNumber_Format(" + new string('(', 200_000);
            byte[] pdf = Page(Say("Hola"), page: "/Annots[6 0 R]", root: "/AcroForm<</Fields[6 0 R]>>", more: ["<</Type/Annot/Subtype/Widget/FT/Tx/T(a)/Rect[10 10 90 30]/AA<</F<</S/JavaScript/JS 7 0 R>>>>>>", Stream(script)]);
            var clock = Stopwatch.StartNew();
            CalioPdf.Core.Forms.FormService.Read(pdf);
            return Yes(clock.ElapsedMilliseconds < 2000, $"tarda {clock.ElapsedMilliseconds} ms");
        });
        yield return ("documento-de-un-millón-de-páginas", () =>
        {
            byte[] pdf = Pdf(["<</Type/Catalog/Pages 2 0 R>>", "<</Type/Pages/Kids[3 0 R]/Count 1000000>>", "<</Type/Page/Parent 2 0 R/MediaBox[0 0 9 9]>>"]);
            try { using DocumentSession s = DocumentSession.FromBytes(pdf); return Yes(s.PageCount < 60_000, $"abre {s.PageCount} páginas"); }
            catch (InvalidDataException) { return null; }
        });
        yield return ("pdfa-casillas-que-se-contienen", () => Survives(() => Archived(Page(Say("Hola"), root: "/AcroForm<</Fields 6 0 R>>", more: "[<</T(a)/Kids 6 0 R>><</T(b)/Kids 6 0 R>>]"))));
        yield return ("pdfa-adjunto-en-la-ventana-de-su-nota", () =>
        {
            byte[] pdf = Page(Say("Hola"), page: "/Annots[6 0 R 7 0 R]", more: ["<</Type/Annot/Subtype/FileAttachment/Rect[1 1 9 9]/F 4/FS 8 0 R/Popup 7 0 R>>", "<</Type/Annot/Subtype/Popup/Rect[1 1 9 9]/Parent 6 0 R>>",
                "<</Type/Filespec/F(a.txt)/EF<</F 9 0 R>>>>", Stream("SECRETO-ADJUNTO", "/Type/EmbeddedFile")]);
            return No(Inside(Archived(pdf).Document), "SECRETO-ADJUNTO");
        });
        yield return ("pdfa-código-detrás-de-un-enlace", () => No(Inside(Archived(Page(Say("Hola"), page: "/Annots[6 0 R]", more: ["<</Type/Annot/Subtype/Link/Rect[1 1 99 99]/F 4/A 7 0 R>>", "<</S/URI/URI(http://a.es)/Next 8 0 R>>", "<</S/URI/URI(http://b.es)/Next 9 0 R>>", "<</S/JavaScript/JS(app.alert)>>"])).Document), "app.alert"));
        yield return ("pdfa-casilla-oculta", () => Yes(Archived(Page(Say("Hola"), page: "/Annots[6 0 R]", root: "/AcroForm<</Fields[6 0 R]>>", more: "<</Type/Annot/Subtype/Widget/FT/Tx/T(a)/V(x)/F 2/Rect[10 10 90 30]>>")).Shown == 1, "no dice que ahora se ve"));
        yield return ("comparar-letras-corridas", () =>
        {
            byte[] At(double x, string more = "") => Page($"BT /F1 14 Tf {x.ToString(System.Globalization.CultureInfo.InvariantCulture)} 300 Td (Importe de 1.500 euros) Tj ET\n{more}");
            const string Cover = "1 1 1 rg 45 295 100 20 re f";
            string Says(double x, string more = "") => Tool("comparar", At(x, more), ("otro", Temp("a.pdf", At(50)))).Message;
            foreach (double by in new[] { 0, 0.2, 0.3, 0.6, 1 })
            {
                if (!Says(50 + by).Contains("iguales")) return $"corrido {by} puntos, dice «{Says(50 + by)}»";
                if (!Says(50 + by, Cover).Contains("cambio")) return $"corrido {by} puntos y tapado, no lo ve: «{Says(50 + by, Cover)}»";
            }
            return Yes(Says(60).Contains("cambio") || Says(60).Contains("iguales"), "?");
        });
        yield return ("hoja-hasta-la-última-columna", () =>
        {
            using var output = new MemoryStream();
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
            {
                void Put(string name, string text) { using var w = new StreamWriter(zip.CreateEntry(name).Open()); w.Write(text); }
                Put("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/><Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/></Types>");
                Put("_rels/.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"r1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
                Put("xl/workbook.xml", "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"a\" sheetId=\"1\" r:id=\"r1\"/></sheets></workbook>");
                Put("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"r1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/></Relationships>");
                Put("xl/worksheets/sheet1.xml", "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>" + string.Concat(Enumerable.Range(1, 20_000).Select(r => $"<row r=\"{r}\"><c r=\"XFD{r}\" t=\"inlineStr\"><is><t>x</t></is></c></row>")) + "</sheetData></worksheet>");
            }
            try { FormTools.Rows(Temp("a.xlsx", output.ToArray())); return "la lee entera"; }
            catch (ToolError e) { return Yes(e.Message.Contains("columnas"), e.Message); }
        });
        yield return ("tablas-de-word-una-dentro-de-otra", () => Survives(() => Importer.ToPdf(Temp("a.docx", Docx(string.Concat(Enumerable.Repeat("<w:tbl><w:tr><w:tc><w:p><w:r><w:t>a</w:t></w:r></w:p>", 150)) + "<w:p/>" + string.Concat(Enumerable.Repeat("</w:tc></w:tr></w:tbl>", 150)))), Fonts, new ImportOptions())));
        yield return ("web-que-llama-a-otro-equipo", () =>
        {
            foreach (string bad in new[] { "<img src='file://servidor/x.png'>", "<img src='&#102;ile://servidor/x'>", "<style>a{background:url(\\66 ile://servidor/x)}</style>", "<img src=\"\\\\servidor\\x\">", "<a href='fi\nle://servidor/x'>", "<link rel=stylesheet href=//servidor/a.css>" })
                if (!Programs.NeedsTrust(Temp("a.html", Encoding.UTF8.GetBytes(bad)))) return $"no ve {bad}";
            foreach (string good in new[] { "<p>Hola // qué tal</p>", "<a href='https://a.es/b'>x</a>", "<img src='foto.png'>", "<p>2 // 3</p><img src='file:///C:/a.png'>" })
                if (Programs.NeedsTrust(Temp("a.html", Encoding.UTF8.GetBytes(good)))) return $"pregunta por {good}";
            return Yes(Programs.NeedsTrust(Temp("a.html", [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<img src='file://servidor/x'>")])), "no ve lo escrito en UTF-16");
        });
        yield return ("office-no-llama-a-nadie", () =>
        {
            byte[] Office(string types, params (string, string)[] parts)
            {
                using var output = new MemoryStream();
                using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
                    foreach (var (name, text) in parts.Prepend(("[Content_Types].xml", $"<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">{types}</Types>")))
                    { using var w = new StreamWriter(zip.CreateEntry(name).Open()); w.Write(text); }
                return output.ToArray();
            }
            const string Links = "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">", Kind = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
            string? Look(string name, byte[] data, params string[] no)
            {
                string? copy = Programs.Quiet(Temp(name, data), Directory.CreateTempSubdirectory("seguridad-").FullName, out bool cut);
                if (copy is null) return $"{name}: no lo mira";
                using ZipArchive zip = ZipFile.OpenRead(copy);
                string all = string.Concat(zip.Entries.Select(e => { using var r = new StreamReader(e.Open()); return r.ReadToEnd(); }));
                return No(all, no) ?? Yes(cut && Path.GetFileName(copy) == name, "no avisa, o cambia el nombre");
            }
            byte[] chunk = Office("<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>", ("word/document.xml", "<a/>"), ("word/_rels/document.xml.rels", $"{Links}<Relationship Id=\"a\" Type=\"{Kind}aFChunk\" Target=\"chunk.html\"/></Relationships>"), ("word/chunk.html", "<img src='file://servidor/x'>"));
            // Con extensión de los antiguos también se mira: Office se fija en lo de dentro.
            return Look("Informe.docx", chunk, "servidor") ?? Look("Informe.doc", chunk, "servidor")
                ?? Look("Campos.docx", Office("<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>", ("word/document.xml",
                    "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:fldSimple w:instr=\" INCLUDEPICTURE &quot;//servidor/a.png&quot;\"/><w:r><w:fldChar w:fldCharType=\"begin\"/><w:instrText> DDEA</w:instrText><w:instrText>UTO Excel servidor</w:instrText><w:fldChar w:fldCharType=\"end\"/></w:r></w:document>")), "servidor")
                ?? Keeps("Normal.docx", Office("<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>", ("word/document.xml",
                    "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:instrText> PAGE </w:instrText><w:fldSimple w:instr=\"HYPERLINK http://a.es\"/><w:t>link</w:t></w:document>")))
                ?? Look("Hoja.xlsx", Office("<Override PartName=\"/xl/connections.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.connections+xml\"/>", ("xl/_rels/workbook.xml.rels", $"{Links}<Relationship Id=\"a\" Type=\"{Kind}image\" TargetMode=\"External\" Target=\"file://servidor/a.png\"/></Relationships>"),
                    ("xl/connections.xml", "<connections xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><connection id=\"1\" refreshOnLoad=\"1\"><dbPr connection=\"Provider=x;Data Source=servidor\"/></connection></connections>")), "servidor", "refreshOnLoad")
                ?? (Refuses("Hoja.xlsm", Office("<Override PartName=\"/xl/otra/a.xml\" ContentType=\"application/vnd.ms-excel.macrosheet+xml\"/>", ("xl/otra/a.xml", "<a/>")), "macros")
                ?? Refuses("Con clave.docx", [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0, 0], "contraseña"));

            static string? Keeps(string name, byte[] data)
            {
                string? copy = Programs.Quiet(Temp(name, data), Directory.CreateTempSubdirectory("seguridad-").FullName, out bool cut);
                return Yes(copy is not null && !cut && File.ReadAllBytes(copy).Length > 0, $"{name}: cambia uno que no llama a nadie");
            }

            static string? Refuses(string name, byte[] data, string says)
            {
                try { Programs.Quiet(Temp(name, data), Directory.CreateTempSubdirectory("seguridad-").FullName, out _); return $"{name}: lo abre"; }
                catch (NotSupportedException e) { return Yes(e.Message.Contains(says), e.Message); }
            }
        });
        yield return ("historia-de-dos-vecinos", () =>
        {
            using DocumentSession s = DocumentSession.FromBytes(Page(Say("Primero", y: 340) + Say("Segundo", y: 300)));
            EditableBlock[] all = [.. s.GetBlocks(0)];
            if (all.Length != 2) return $"{all.Length} recuadros";
            var move = new GroupMove(0, [.. all.Select(b => new Moved(b, null, new(b.Bounds.Left, b.Bounds.Bottom - 40, b.Bounds.Right, b.Bounds.Top - 40)))], null);
            s.Push(move.Run(s.Bytes), move);
            foreach (EditableBlock b in s.GetBlocks(0)) if (s.HistoryOf(b) is not { } was || was.OriginalText != b.Text) return $"«{b.Text}» era «{s.HistoryOf(b)?.OriginalText}»";
            return null;
        });
        yield return ("letra-que-se-pasa-de-la-cuenta", () => { new SystemFontIndex().Load(new SystemFontFace(Temp("a.ttc", [.. "ttcf"u8, 0, 1, 0, 0, 0, 0, 0, 1, 0xFF, 0xFF, 0xFF, 0xF0]), 0, null!)); return null; });
    }

    /// <summary>Un sello de tiempo puesto después de firmar, con una casilla que dibuja encima. Se hace con la autoridad de mentira, de la que este equipo se fía mientras dura la prueba.</summary>
    private static string? LateStamp()
    {
        const string Pki = "bench-out/firma/pki";
        using var root = X509CertificateLoader.LoadCertificateFromFile(Path.Combine(Pki, "raiz.pem"));
        using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        store.Add(root);
        try
        {
            var service = new SigningService(new OverlayService(Fonts));
            var who = SigningService.FromFile(Path.Combine(Pki, "firma.p12"), "prueba");
            byte[] signed = service.Sign(Page(Say("Importe: 1.500 euros")), who, new SignRequest("Conforme", "Madrid"), new SealOptions(0, 0, new(60, 60, 260, 120))).Item1;
            if (SigningService.Check(signed) is not [{ Trusted: true, Clean: true }]) return "la firma de la prueba no se da por buena";
            if (SigningService.Check(Stamped(signed, new(0, 0, 0, 0))) is not [{ Clean: true }, { IsTimeOnly: true, Intact: true }]) return "un sello de tiempo sin dibujo la estropea";
            var after = SigningService.Check(Stamped(signed, new(45, 290, 250, 320)));
            if (after is not [_, { IsTimeOnly: true, Good: true, Trusted: true }]) return "el sello de tiempo de la prueba no vale";
            if (after[0].Clean || !after[0].LaterPages.Contains(0)) return $"tapa el importe y dice «{after[0].Summary}»";
            byte[] twice = service.Sign(signed, who, new SignRequest("Conforme", "Madrid"), new SealOptions(0, 0, new(60, 140, 260, 200))).Item1;
            return Yes(SigningService.Check(twice) is [{ Clean: true }, { Clean: true }], "dos firmas buenas ya no salen buenas");
        }
        finally { store.Remove(root); }

        static KillerPdf.Engine.Objects.PdfArray Box(KillerPdf.Engine.Documents.PdfContentBounds b) => new(new[] { b.Left, b.Bottom, b.Right, b.Top }.Select(v => (KillerPdf.Engine.Objects.PdfObject)new KillerPdf.Engine.Objects.PdfInteger((long)v)));

        static byte[] Stamped(byte[] signed, KillerPdf.Engine.Documents.PdfContentBounds box)
        {
            var document = TextEditService.OpenDocument(signed);
            var update = new KillerPdf.Engine.Writing.PdfIncrementalUpdateBuilder(document);
            var big = new KillerPdf.Engine.Objects.PdfInteger(1_000_000_000);
            const int Room = 20_000;
            var stamp = update.AddObject(PdfAccess.Dict(("Type", PdfAccess.N("DocTimeStamp")), ("Filter", PdfAccess.N("Adobe.PPKLite")), ("SubFilter", PdfAccess.N("ETSI.RFC3161")),
                ("ByteRange", new KillerPdf.Engine.Objects.PdfArray([new KillerPdf.Engine.Objects.PdfInteger(0), big, big, big])), ("Contents", new KillerPdf.Engine.Objects.PdfString([.. Enumerable.Repeat((byte)'A', Room)], KillerPdf.Engine.Objects.PdfStringForm.Hexadecimal))));
            var white = update.AddObject(new KillerPdf.Engine.Objects.PdfStream(PdfAccess.Dict(("Type", PdfAccess.N("XObject")), ("Subtype", PdfAccess.N("Form")), ("BBox", Box(new(0, 0, 100, 100)))), "1 1 1 rg 0 0 100 100 re f"u8));
            PageNode page = PdfAccess.Pages(document)[0];
            var widget = update.AddObject(PdfAccess.Dict(("Type", PdfAccess.N("Annot")), ("Subtype", PdfAccess.N("Widget")), ("FT", PdfAccess.N("Sig")), ("T", PdfAccess.Text("hora")), ("F", new KillerPdf.Engine.Objects.PdfInteger(132)),
                ("Rect", Box(box)), ("V", stamp), ("P", page.Reference), ("AP", PdfAccess.Dict(("N", white)))));
            update.ReplaceObject(page.Reference.ObjectNumber, PdfAccess.With(page.Dictionary, ("Annots", new KillerPdf.Engine.Objects.PdfArray(((KillerPdf.Engine.Objects.PdfArray)PdfAccess.Get(document, page.Dictionary, "Annots")!).Append(widget)))));
            var root = (KillerPdf.Engine.Objects.PdfIndirectReference)document.Trailer[PdfAccess.N("Root")];
            var catalog = (KillerPdf.Engine.Objects.PdfDictionary)PdfAccess.Resolve(document, root);
            var form = (KillerPdf.Engine.Objects.PdfDictionary)PdfAccess.Get(document, catalog, "AcroForm")!;
            var fields = PdfAccess.With(form, ("Fields", new KillerPdf.Engine.Objects.PdfArray(((KillerPdf.Engine.Objects.PdfArray)PdfAccess.Get(document, form, "Fields")!).Append(widget))));
            if (catalog[PdfAccess.N("AcroForm")] is KillerPdf.Engine.Objects.PdfIndirectReference own) update.ReplaceObject(own.ObjectNumber, fields); else update.ReplaceObject(root.ObjectNumber, PdfAccess.With(catalog, ("AcroForm", fields)));
            byte[] made = update.Build();
            string raw = Encoding.Latin1.GetString(made);
            var hole = System.Text.RegularExpressions.Regex.Match(raw, "<(?:41){9000,}>");
            if (!hole.Success) throw new InvalidOperationException("no se encuentra el hueco de la firma");
            int from = hole.Index, to = from + hole.Length;
            string tail = raw[signed.Length..];
            string range = System.Text.RegularExpressions.Regex.Match(tail, @"/ByteRange\s*\[[^\]]*1000000000[^\]]*\]").Value;
            raw = raw[..signed.Length] + tail.Replace(range, $"/ByteRange[0 {from} {to} {raw.Length - to}".PadRight(range.Length - 1) + "]");
            made = Encoding.Latin1.GetBytes(raw);
            byte[] hash = System.Security.Cryptography.SHA256.HashData([.. made[..from], .. made[to..]]);
            var ask = System.Security.Cryptography.Pkcs.Rfc3161TimestampRequest.CreateFromHash(hash, System.Security.Cryptography.HashAlgorithmName.SHA256, requestSignerCertificates: true);
            string q = Temp("q", ask.Encode()), r = Temp("r", []);
            using (var clock = Process.Start(new ProcessStartInfo("openssl", ["ts", "-reply", "-config", "ca.cnf", "-section", "t", "-queryfile", q, "-out", r]) { WorkingDirectory = Pki, RedirectStandardError = true })!) clock.WaitForExit();
            byte[] token = ask.ProcessResponse(File.ReadAllBytes(r), out _).AsSignedCms().Encode();
            Encoding.Latin1.GetBytes(("<" + Convert.ToHexString(token)).PadRight(hole.Length - 1, '0') + ">").CopyTo(made, from);
            return made;
        }
    }

    internal static CalioPdf.Core.Archive.ArchiveOutcome Archived(byte[] pdf) => CalioPdf.Core.Archive.PdfAConverter.Convert(pdf, Fonts, "prueba", false);

    /// <summary>Partir en líneas va ahora de una pasada: tiene que salir lo mismo que midiendo la línea entera cada vez.</summary>
    private static string? SameWrap()
    {
        var service = new OverlayService(Fonts);
        var random = new Random(7);
        const string letters = "abcdefghijklmnñopqrstuvwxyzÁÉÍ.,-();:WMil";
        for (int n = 0; n < 300; n++)
        {
            string text = string.Join(' ', Enumerable.Range(0, random.Next(1, 30)).Select(_ => string.Concat(Enumerable.Range(0, random.Next(0, 18)).Select(_ => letters[random.Next(letters.Length)]))));
            var spec = new OverlaySpec { Kind = OverlayKind.Text, Text = text, Size = random.Next(6, 30) };
            double width = random.Next(25, 300);
            int now = (int)Math.Round((service.Measure(spec, width).Height - 4) / (spec.Size * OverlayService.LineHeight)), then = Old(spec, width - 4);
            if (now != then) return $"«{text}» a {width} y {spec.Size}: {now} líneas, y eran {then}";
        }
        return null;

        int Old(OverlaySpec spec, double width)
        {
            double Width(string s) => s.Length == 0 ? 0 : service.Measure(spec with { Text = s }).Width - 4.5;
            int lines = 0;
            string line = "";
            foreach (string word in spec.Text.Split(' '))
            {
                string longer = line.Length == 0 ? word : line + " " + word;
                if (line.Length > 0 && Width(longer) > width) { lines++; line = word; } else line = longer;
                while (line.Length > 1 && Width(line) > width)
                {
                    int cut = line.Length - 1;
                    while (cut > 1 && Width(line[..cut]) > width) cut--;
                    lines++;
                    line = line[cut..];
                }
            }
            return lines + 1;
        }
    }
}
