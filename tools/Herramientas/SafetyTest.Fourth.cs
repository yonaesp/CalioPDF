using System.IO.Compression;
using System.Reflection;
using System.Text;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CalioPdf.Core.Creation;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Rendering;
using CalioPdf.Core.Tools;
using CSMath;
using Line = ACadSharp.Entities.Line;

namespace CalioPdf.Tools;

/// <summary>Lo de fuera, de la auditoría de la 1.4.0: planos, Office, páginas, correos, letras y carpeta vigilada.</summary>
internal static partial class SafetyTest
{
    private static string Plan(params Entity[] entities) => Plan(new CadDocument(), entities);
    private static string Plan(CadDocument plan, params Entity[] entities)
    {
        foreach (Entity e in entities) plan.Entities.Add(e);
        using var output = new MemoryStream();
        using (var writer = new DxfWriter(output, plan, false)) writer.Write();
        return Temp("plano.dxf", output.ToArray());
    }

    /// <summary>Tiene que acabar a tiempo: bien, o diciendo que no.</summary>
    private static string? Ends(int seconds, Action what)
    {
        string? said = null;
        var thread = new Thread(() => { try { said = Survives(what); } catch (Exception e) { said = e.GetType().Name + ": " + e.Message; } }, 16 << 20) { IsBackground = true };
        thread.Start();
        return thread.Join(seconds * 1000) ? said : $"a los {seconds} segundos no ha acabado";
    }

    private static byte[] Zip(params (string Name, string Text)[] parts)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
            foreach (var (name, text) in parts) { using var w = new StreamWriter(zip.CreateEntry(name).Open()); w.Write(text); }
        return output.ToArray();
    }

    private const string WordMain = "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml", ExcelMain = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml",
        W = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"", R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static (string, string) Types(params (string Part, string Kind)[] kinds) => ("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"xml\" ContentType=\"application/xml\"/>"
        + string.Concat(kinds.Select(k => $"<Override PartName=\"{k.Part}\" ContentType=\"{k.Kind}\"/>")) + "</Types>");

    /// <summary>Lo que queda en la copia que se le da a Office; null si no se la da.</summary>
    private static string? Given(string name, byte[] data)
    {
        string? copy;
        try { copy = Programs.Quiet(Temp(name, data), Directory.CreateTempSubdirectory("seguridad-").FullName, out _); }
        catch (NotSupportedException) { return null; }
        if (copy is null) return null;
        using ZipArchive zip = ZipFile.OpenRead(copy);
        return string.Concat(zip.Entries.Select(e => { using var r = new StreamReader(e.Open()); return r.ReadToEnd(); }));
    }

    private static IEnumerable<(string, Func<string?>)> Fourth()
    {
        yield return ("plano-anchos-casi-iguales", () =>
        {
            LwPolyline Wide(double from, double to) => new([new XY(0, 0), new XY(100, 0), new XY(100, 100)]) { Vertices = { [0] = new LwPolyline.Vertex(new XY(0, 0)) { StartWidth = from, EndWidth = to } } };
            foreach (var (from, to) in new[] { (1e-9, 0), (2.0, 2 + 1e-9), (1.0, 5.0) })
                if (Ends(20, () => Drawings.ToPdf(Plan(Wide(from, to)), Fonts, new ImportOptions(), "x")) is { } wrong) return $"{from} y {to}: {wrong}";
            return null;
        });
        yield return ("plano-bloques-dentro-de-bloques", () =>
        {
            var plan = new CadDocument();
            for (int level = 0; level < 12; level++)
            {
                var block = new BlockRecord("B" + level);
                plan.BlockRecords.Add(block);
                block.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(10, 5, 0)));
            }
            // La biblioteca, al escribir un bloque dentro de otro, los copia enteros: se meten a mano.
            string path = Plan(plan, new Insert(plan.BlockRecords["B11"])), text = File.ReadAllText(path).Replace("\r\n", "\n");
            for (int level = 1; level < 12; level++)
            {
                int from = System.Text.RegularExpressions.Regex.Match(text, $@"\n *0\nBLOCK\n(?:(?!\n *0\n)[\s\S])*?\n *2\nB{level}\n").Index, line = text.IndexOf("\nLINE\n", from, StringComparison.Ordinal), end = text.IndexOf("\nENDBLK\n", from, StringComparison.Ordinal);
                if (from <= 0 || line < 0 || end < line) return "la prueba no encuentra sus bloques";
                string owner = System.Text.RegularExpressions.Regex.Match(text[line..end], @"\n *330\n(\w+)").Groups[1].Value;
                string inside = string.Concat(Enumerable.Range(0, 10).Select(i => $"INSERT\n  5\n{0xF0000 + level * 100 + i:X}\n330\n{owner}\n 100\nAcDbEntity\n  8\n0\n 100\nAcDbBlockReference\n  2\nB{level - 1}\n 10\n{i * 20}.0\n 20\n{level}.0\n 30\n0.0\n  0\n"));
                text = text[..(line + 1)] + inside + text[(end + 1)..];
            }
            File.WriteAllText(path, text);
            if (DxfReader.Read(path).BlockRecords["B7"].Entities.Count != 10) return "la prueba no ha metido los bloques";
            // Con el código de antes, un billón de rayas.
            return Ends(19, () => Drawings.ToPdf(path, Fonts, new ImportOptions(), "x"));
        });
        yield return ("plano-curva-de-grado-enorme", () =>
        {
            const int Points = 6000, Degree = 3000;
            var spline = new Spline { Degree = Degree };
            for (int i = 0; i < Points; i++) spline.ControlPoints.Add(new XYZ(i, i % 7, 0));
            for (int i = 0; i < Points + Degree + 1; i++) spline.Knots.Add(i);
            return Ends(20, () => Drawings.ToPdf(Plan(spline), Fonts, new ImportOptions(), "x"));
        });
        yield return ("plano-ángulos-de-un-relleno", () =>
        {
            MethodInfo turned = typeof(Drawings).Assembly.GetType("CalioPdf.Core.Creation.Cad.Painter")!.GetMethod("Turned", BindingFlags.NonPublic | BindingFlags.Static)!;
            object point = Activator.CreateInstance(turned.GetParameters()[0].ParameterType, turned.GetParameters()[0].ParameterType.GetConstructors()[0].GetParameters().Select(_ => (object)1.0).ToArray())!;
            foreach (var (from, to) in new[] { (1e17, 0.0), (double.NaN, 1.0), (double.PositiveInfinity, 1.0), (3.0, 1.0) })
                if (Ends(5, () => turned.Invoke(null, [point, point, from, to, 1.0, true])) is { } wrong) return $"{from} y {to}: {wrong}";
            var round = (System.Collections.ICollection)turned.Invoke(null, [point, point, 0.0, Math.Tau, 1.0, true])!;
            return Yes(round.Count > 90, $"una vuelta entera sale con {round.Count} puntos");
        });
        yield return ("plano-dice-qué-imágenes-coge", () =>
        {
            using var picture = new SkiaSharp.SKBitmap(4, 4);
            using var png = picture.Encode(SkiaSharp.SKEncodedImageFormat.Png, 90);
            // La biblioteca no escribe imágenes, así que se dibuja directamente.
            string folder = Path.GetDirectoryName(Temp("dni.png", png.ToArray()))!;
            Type kind = typeof(Drawings).Assembly.GetType("CalioPdf.Core.Creation.Cad.Painter")!;
            object painter = Activator.CreateInstance(kind, kind.GetConstructors()[0].GetParameters().Select(p => p.ParameterType == typeof(CadDocument) ? new CadDocument() : p.ParameterType == typeof(string) ? folder : p.ParameterType == typeof(CancellationToken) ? CancellationToken.None : (object?)null).ToArray())!;
            kind.GetMethod("Beside", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(painter, [@"C:\Users\otro\DNI.png"]);
            return Yes(((IEnumerable<string>)kind.GetProperty("Taken")!.GetValue(painter)!).Contains("dni.png", StringComparer.OrdinalIgnoreCase), "no apunta la imagen que ha cogido");
        });
        yield return ("imán-con-líneas-de-kilómetros", () =>
        {
            long before = GC.GetTotalAllocatedBytes();
            var map = new LineMap(Enumerable.Range(0, 60_000).Select(i => (-1e6, 1000.0 + i * 50, 1e6, 1000.0 + i * 50)).Append((-1e6, 200.0, 1e6, 200.0)).Append((100.0, 100.0, 100.0, 300.0)), 595, 842);
            if (GC.GetTotalAllocatedBytes() - before is > 200_000_000 and var used) return $"ha pedido {used / 1_000_000} MB";
            return Yes(map.Near(101, 201, 5) is { Kind: SnapKind.Cross, X: > 99.9 and < 100.1, Y: > 199.9 and < 200.1 }, $"no encuentra el cruce: {map.Near(101, 201, 5)}");
        });
        yield return ("recorte-repetido-en-miles-de-trazos", () =>
        {
            string clip = "50 50 m " + string.Concat(Enumerable.Range(0, 15_000).Select(i => $"{50 + i % 300} {50 + i * 7 % 300} l ")) + "h W n ";
            byte[] pdf = Page("q " + clip + string.Concat(Enumerable.Range(0, 6000).Select(i => $"{60 + i % 200} {60 + i / 30} 3 3 re f ")) + "Q");
            using PdfiumDocument d = PdfiumDocument.Open(pdf);
            long before = GC.GetTotalAllocatedBytes();
            int many = d.GetShapes(0).Count;
            return Yes(many == 6000 && GC.GetTotalAllocatedBytes() - before < 700_000_000, $"{many} trazos y {(GC.GetTotalAllocatedBytes() - before) / 1_000_000} MB");
        });
        yield return ("miles-de-degradados", () =>
        {
            byte[] pdf = Page(string.Concat(Enumerable.Repeat("/S1 sh ", 2000)), resources: "/Shading<</S1 6 0 R>>", more: "<</ShadingType 2/ColorSpace/DeviceRGB/Coords[0 0 400 400]/Extend[true true]/Function<</FunctionType 2/Domain[0 1]/C0[1 0 0]/C1[0 0 1]/N 1>>>>");
            using PdfiumDocument d = PdfiumDocument.Open(pdf);
            var shapes = d.GetShapes(0);
            long kept = shapes.Select(s => s.Image).OfType<PdfiumImage>().Distinct().Sum(i => (long)(i.Pixels?.Bgra.Length ?? 0));
            return Yes(kept < 1_200_000_000, $"guarda {kept / 1_000_000} MB");
        });

        // ───────────────────────── Office ─────────────────────────
        yield return ("office-disfrazado-de-otra-cosa", () =>
        {
            (string, string) doc = ("word/document.xml", $"<w:document {W}/>");
            if (Given("a.docx", Zip(("mimetype", "application/vnd.oasis.opendocument.text"), ("content.xml", "<a href='http://servidor/x'/>"), Types(("/word/document.xml", WordMain)), doc)) is not null) return "da por bueno uno de LibreOffice con otro nombre";
            if (Given("a.docx", Zip(Types(("/xl/workbook.xml", ExcelMain)), ("xl/workbook.xml", "<workbook/>"))) is not null) return "da por bueno un Excel con nombre de Word";
            if (Given("a.xlsb", Zip(Types(("/xl/workbook.bin", "application/vnd.ms-excel.sheet.binary.macroEnabled.main"), ("/xl/connections.bin", "application/vnd.ms-excel.connections")), ("xl/connections.bin", "servidor"))) is not null) return "da por bueno un .xlsb con conexiones";
            return Yes(Given("a.docx", Zip(Types(("/word/document.xml", WordMain)), doc)) is not null, "rechaza uno normal");
        });
        yield return ("office-campos-escondidos", () =>
        {
            string Field(string code) => $"<w:hdr {W}><w:r><w:fldChar w:fldCharType=\"begin\"/><w:instrText>{code}</w:instrText><w:fldChar w:fldCharType=\"end\"/></w:r></w:hdr>";
            // Con un comentario en medio, y en una pieza que dice ser otra cosa.
            foreach (var (code, kind) in new[] { ("INCLUDE<!-- a -->PICTURE \"http://servidor/x\"", WordMain), ("INCLUDEPICTURE \"http://servidor/x\"", "application/xml") })
                if (Given("a.docx", Zip(Types(("/word/document.xml", WordMain), ("/word/otra.xml", kind)), ("word/document.xml", $"<w:document {W}/>"), ("word/otra.xml", Field(code)))) is not { } all || all.Contains("servidor")) return $"se le queda «{code}» ({kind})";
            return null;
        });
        yield return ("office-enlace-que-usa-una-imagen", () =>
        {
            byte[] With(string body) => Zip(Types(("/word/document.xml", WordMain)), ("word/document.xml", $"<w:document {W} xmlns:r=\"{R}\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\">{body}</w:document>"),
                ("word/_rels/document.xml.rels", $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"r1\" Type=\"{R}/hyperlink\" Target=\"http://servidor/x\" TargetMode=\"External\"/></Relationships>"));
            if (Given("a.docx", With("<a:blip r:link=\"r1\"/>")) is not { } picture || picture.Contains("servidor")) return "la imagen conserva la dirección";
            return Yes(Given("a.docx", With("<w:hyperlink r:id=\"r1\"/>"))?.Contains("servidor") == true, "le quita la dirección a un enlace del texto");
        });
        yield return ("excel-fórmulas-que-llaman", () =>
        {
            string? all = Given("a.xlsx", Zip(Types(("/xl/workbook.xml", ExcelMain)), ("xl/workbook.xml", "<workbook/>"), ("xl/worksheets/sheet1.xml",
                "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><c><f>_xlfn.WEBSERVICE(\"http://servidor/\"&amp;A1)</f><v>7</v></c><c><f>_xlfn.IMAGE(\"http://servidor/x\")</f></c><c><f>SUM(B1:B9)</f></c></worksheet>")));
            return Yes(all is not null && !all.Contains("servidor") && all.Contains("SUM(B1:B9)") && all.Contains("<v>7</v>"), all ?? "lo rechaza");
        });
        yield return ("excel-antiguo-con-hoja-de-macros", () =>
        {
            byte[] Sheet(byte type) => [9, 8, 16, 0, .. new byte[16], 0x85, 0, 8, 0, 0, 0, 0, 0, 0, type, 1, 0, 0x0A, 0, 0, 0];
            foreach (var (name, data, bad) in new (string, byte[], bool)[] { ("normal", Ole("Workbook", Sheet(0)), false), ("de macros", Ole("Workbook", Sheet(1)), true), ("cifrado", Ole("Workbook", [9, 8, 0, 0, 0x2F, 0, 0, 0]), true),
                ("de Excel 4", [9, 4, 6, 0, 0, 0, 0x40, 0, 0, 0], true), ("web con otro nombre", "<html><table>"u8.ToArray(), false) })
                if (Programs.OldMacros(Temp("a.xls", data)) != bad) return $"{name}: dice que {(bad ? "no" : "sí")} lleva";
            return null;
        });
        yield return ("web-con-un-fichero-del-equipo", () =>
        {
            foreach (string bad in new[] { "<iframe src='file:///C:/Users/ana/claves.txt'>", "<iframe src='../claves.txt'>", "<object data='/etc/passwd'>", "<embed src='C:\\claves.txt'>", "<img src='\\\\203.0.113.5\\x'>", "<!DOCTYPE a [<!ENTITY b 'file:'>]><a/>", "<img src='fi\u0001le://servidor/x'>" })
                if (!Programs.NeedsTrust(Temp("a.html", Encoding.UTF8.GetBytes(bad)))) return $"no ve {bad}";
            return Yes(!Programs.NeedsTrust(Temp("a.html", "<iframe src='https://a.es/mapa'></iframe><img src='foto.png'>"u8.ToArray())), "pregunta por una normal");
        });

        // ───────────────────────── Correo ─────────────────────────
        yield return ("correo-que-tapa-la-cabecera", () =>
        {
            Type kind = typeof(Drawings).Assembly.GetType("CalioPdf.Core.Creation.MailBody")!;
            string Of(string html)
            {
                object body = Activator.CreateInstance(kind, html, new Dictionary<string, byte[]>())!;
                MethodInfo page = kind.GetMethod("Page")!;
                return (string)page.Invoke(body, ["Asunto", new (string, string)[] { ("De", "ana@ejemplo.es") }, Activator.CreateInstance(page.GetParameters()[2].ParameterType)])!;
            }
            foreach (string css in new[] { "html{padding-top:900px}", "}} html{padding-top:900px}", "/* } */ html{x:y}", "a:after{content:\"}}\"} html{x:y}", "a{content:'} html{x:y}", "@media print{html{x:y}" })
            {
                string all = Of($"<style>{css}</style><p>Hola</p>");
                int at = all.IndexOf("@scope (#correo){", StringComparison.Ordinal);
                if (at < 0) return $"no encierra «{css}»";
                string mine = all[at..all.IndexOf("</style>", at, StringComparison.Ordinal)];
                int depth = 0;
                for (int i = 0; i < mine.Length; i++) if ((depth += mine[i] == '{' ? 1 : mine[i] == '}' ? -1 : 0) == 0 && mine[i] == '}' && i < mine.Length - 1) return $"se sale con «{css}»: {mine}";
                if (depth != 0) return $"no cierra «{css}»: {mine}";
            }
            return Yes(Of("<style>body{color:red} p{margin:0}</style>").Contains(":scope{color:red}"), "pierde el estilo del cuerpo");
        });
        yield return ("correo-adjunto-que-se-hace-pasar-por-imagen", () =>
        {
            using var picture = new SkiaSharp.SKBitmap(4, 4);
            using var png = picture.Encode(SkiaSharp.SKEncodedImageFormat.Png, 90);
            string Part(string type, string name, byte[] data) => $"--x\r\nContent-Type: {type}; name=\"{name}\"\r\nContent-ID: <uno>\r\nContent-Transfer-Encoding: base64\r\n\r\n{Convert.ToBase64String(data)}\r\n";
            string mail = "From: ana@ejemplo.es\r\nSubject: x\r\nMIME-Version: 1.0\r\nContent-Type: multipart/related; boundary=x\r\n\r\n--x\r\nContent-Type: text/html\r\n\r\n<img src=\"cid:uno\">\r\n" + Part("image/png", "a.png", png.ToArray()) + Part("application/octet-stream", "programa.exe", "MZ-malo"u8.ToArray()) + "--x--\r\n";
            byte[] pdf = Importer.ToPdf(Temp("a.eml", Encoding.ASCII.GetBytes(mail)), Fonts, new ImportOptions()).Pdf;
            return Yes(Text(pdf).Contains("programa.exe"), "el programa no sale en la lista de adjuntos");
        });
        yield return ("correo-con-miles-de-adjuntos-iguales", () =>
        {
            string part = "--x\r\nContent-Type: application/octet-stream; name=\"a.bin\"\r\n\r\nz\r\n";
            string mail = "From: ana@ejemplo.es\r\nSubject: x\r\nMIME-Version: 1.0\r\nContent-Type: multipart/mixed; boundary=x\r\n\r\n" + string.Concat(Enumerable.Repeat(part, 3000)) + "--x--\r\n";
            return Ends(30, () => Importer.ToPdf(Temp("a.eml", Encoding.ASCII.GetBytes(mail)), Fonts, new ImportOptions()));
        });

        // ───────────────────────── Letras, lotes y carpeta vigilada ─────────────────────────
        yield return ("letra-que-pide-más-memoria-de-la-que-hay", () =>
        {
            byte[] font = [.. "ttcf"u8, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 16, 0, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, .. "glyf"u8, 0, 0, 0, 0, 0, 0, 0, 0, 0x7F, 0xFF, 0xFF, 0xF0];
            try { SfntInfo.Extract(font, 0); return "la da por buena"; }
            catch (ArgumentOutOfRangeException) { return null; }
        });
        yield return ("vigilada-no-repite-el-que-la-cerró", () =>
        {
            string folder = Directory.CreateTempSubdirectory("seguridad-").FullName, file = Path.Combine(folder, "a.pdf");
            File.WriteAllBytes(file, Page(Say("Hola")));
            var done = new Dictionary<string, string>();
            var watch = new FolderWatch(folder, done);
            watch.Ready();
            if (watch.Ready() is not [_]) return "no ve el fichero";
            watch.Start(file);
            // El programa se cierra aquí. Al volver, con lo apuntado:
            var again = new FolderWatch(folder, new(done));
            if (again.Broken() is not [_]) return "no sabe que se quedó a medias";
            again.Ready();
            if (again.Ready().Count > 0) return "lo vuelve a intentar";
            again.Again(file);
            return Yes(again.Ready().Count == 1, "si se pide, no lo repite");
        });
        yield return ("vigilada-no-abre-office-antiguo", () =>
        {
            string file = Temp("a.doc", [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, .. new byte[2000]]);
            string made = Batch.Run([file], [new BatchStep("comprimir", [])], Path.GetDirectoryName(file)!, Fonts, alone: true)[0].Message;
            return Yes(made.Contains("Si te fías"), $"dice «{made}»");
        });
    }

    /// <summary>Un fichero de los antiguos de Office con un solo contenido dentro.</summary>
    private static byte[] Ole(string name, byte[] data)
    {
        // Relleno hasta 4096: lo pequeño va en otra tabla. Sectores de 512: cabecera, tabla, carpeta y el contenido.
        int sectors = Math.Max(8, (data.Length + 511) / 512);
        byte[] all = new byte[512 * (3 + sectors)];
        void Put(int at, params byte[] what) => what.CopyTo(all, at);
        void Int(int at, int what) => BitConverter.TryWriteBytes(all.AsSpan(at), what);
        Put(0, 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1);
        Put(0x18, 0x3E, 0, 3, 0, 0xFE, 0xFF, 9, 0, 6, 0);
        Int(0x2C, 1); Int(0x30, 1); Int(0x38, 4096); Int(0x3C, -2); Int(0x44, -2);
        for (int i = 0; i < 109; i++) Int(0x4C + 4 * i, i == 0 ? 0 : -1);
        for (int i = 0; i < 128; i++) Int(512 + 4 * i, i == 0 ? -3 : i == 1 ? -2 : i < 2 + sectors - 1 ? i + 1 : i == 2 + sectors - 1 ? -2 : -1);
        void Entry(int n, string called, byte type, int child, int start, int size)
        {
            int at = 1024 + 128 * n;
            Encoding.Unicode.GetBytes(called).CopyTo(all, at);
            Put(at + 0x40, (byte)(2 * called.Length + 2), 0, type, 1);
            Int(at + 0x44, -1); Int(at + 0x48, -1); Int(at + 0x4C, child); Int(at + 0x74, start); Int(at + 0x78, size);
        }
        Entry(0, "Root Entry", 5, 1, -2, 0);
        Entry(1, name, 2, -1, 2, 512 * sectors);
        data.CopyTo(all, 1536);
        return all;
    }
}
