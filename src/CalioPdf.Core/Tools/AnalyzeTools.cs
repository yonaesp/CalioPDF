using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Objects;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Tools;

/// <summary>De qué está hecho el documento: en qué se va el tamaño, qué fuentes usa y qué imágenes lleva.</summary>
public static class AnalyzeTools
{
    public static IEnumerable<DocumentTool> All() =>
    [
        new("analizar", "Comprobar", "Analizar el documento", "Info", "En qué se va el tamaño, qué fuentes usa y qué lleva dentro", Run)
            { Words = "tamaño peso ocupa espacio fuentes imágenes versión auditar", Accept = "Analizar" },
        new("imprenta", "Comprobar", "Comprobar para la imprenta", "Print", "Avisa de lo que suele dar problemas al imprimir: fotos con pocos puntos, fuentes que faltan, colores, sangrado y rayas finas", Press)
        {
            Words = "comprobación previa preflight sangrado cmyk resolución ppp tintas pantone copistería", Accept = "Comprobar",
            Fields = [new("ppp", "Puntos por pulgada que hacen falta", FieldKind.Number, "200") { Min = 72, Max = 1200, Step = 50 }, new("sangrado", "Sangrado que pide la imprenta (mm)", FieldKind.Number, "3") { Max = 20 }]
        }
    ];

    // ───────────────────────── Imprenta ─────────────────────────

    private static ToolResult Press(ToolInput i)
    {
        PdfDocument document = TextEditService.OpenDocument(i.Bytes);
        using PdfiumDocument render = PdfiumDocument.Open(i.Bytes);
        var wrong = new List<(string, string)>();
        var right = new List<string>();
        void Rate(string name, bool good, string problem) { if (good) right.Add(name); else wrong.Add((name, problem)); }
        int count = render.PageCount;
        double least = i.Number("ppp", 200), bleed = i.Number("sangrado", 3) * 72 / 25.4;

        var poor = new SortedDictionary<int, double>();
        var loose = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
        var screen = new SortedSet<int>(); var press = new SortedSet<int>(); var thin = new SortedSet<int>(); var short_ = new SortedSet<int>(); var clear = new SortedSet<int>();
        var reader = new PdfPageContentReader(document);
        var boxes = PdfPageBoxInformation.Read(document);
        IReadOnlyList<PageNode> pages = Pages(document);
        for (int p = 0; p < count; p++)
        {
            i.Cancel.ThrowIfCancellationRequested();
            i.Progress?.Invoke($"Página {p + 1} de {count}");
            foreach (var (w, h, dpi) in render.GetImageSizes(p)) if (w > 60 && h > 60 && dpi > 1 && dpi < least * 0.98) poor[p] = Math.Min(poor.GetValueOrDefault(p, dpi), dpi);
            foreach (var (name, inside) in PageInfo.Fonts(document, p)) if (!inside) loose.Add(name);
            var scale = new Stack<double>(); double now = 1;
            foreach (var ins in reader.ReadInstructions(p))
                switch (ins.Operator)
                {
                    case "q": scale.Push(now); break;
                    case "Q": if (scale.TryPop(out double old)) now = old; break;
                    case "cm" when ins.Operands.Count == 6: now *= Math.Sqrt(Math.Abs(Number(ins.Operands[0]) * Number(ins.Operands[3]) - Number(ins.Operands[1]) * Number(ins.Operands[2]))); break;
                    case "rg" or "RG" when ins.Operands.Count == 3 && ins.Operands.Select(o => Number(o)).Distinct().Count() > 1: screen.Add(p); break;
                    case "k" or "K": press.Add(p); break;
                    case "w" when Number(ins.Operands.FirstOrDefault()) * now < 0.2: thin.Add(p); break;
                }
            if (Get(document, pages[p].Resources, "ExtGState") is PdfDictionary states && states.Any(s => Resolve(document, s.Value) is PdfDictionary g && (Number(Get(document, g, "ca"), 1) < 1 || Number(Get(document, g, "CA"), 1) < 1 || Get(document, g, "SMask") is PdfDictionary))) clear.Add(p);
            PdfPageBoxBounds trim = boxes[p].TrimBox, full = boxes[p].BleedBox;
            if (new[] { trim.Left - full.Left, trim.Bottom - full.Bottom, full.Right - trim.Right, full.Top - trim.Top }.Min() < bleed - 0.5) short_.Add(p);
        }
        Rate("Fotos con puntos de sobra", poor.Count == 0, $"Hay imágenes con menos de {least:0} ppp{On(poor.Keys)}; la peor, a {(poor.Count > 0 ? poor.Values.Min() : 0):0}. Se verán borrosas.");
        Rate("Fuentes dentro del PDF", loose.Count == 0, $"Faltan {string.Join(", ", loose.Take(8))}{(loose.Count > 8 ? "…" : "")}. «Guardar como PDF/A» las mete dentro.");
        Rate("Colores de imprenta", screen.Count == 0, $"Hay colores de pantalla (RGB){On(screen)}{(press.Count > 0 ? ", mezclados con otros de imprenta (CMYK)" : "")}. La imprenta los convertirá, y los muy vivos salen más apagados.");
        if (bleed > 0) Rate("Sangrado", short_.Count == 0, $"{(short_.Count == count ? "No tiene" : "Falta en algunas páginas" + On(short_))}. Solo hace falta si el color llega hasta el borde del papel.");
        Rate("Rayas que se ven", thin.Count == 0, $"Hay rayas de menos de 0,2 puntos{On(thin)}: en papel casi no se ven.");
        var sizes = Enumerable.Range(0, count).GroupBy(p => PageInfo.Size(render.GetGeometry(p).Displayed.Width, render.GetGeometry(p).Displayed.Height)).OrderByDescending(g => g.Count()).ToList();
        Rate("Todas las páginas miden igual", sizes.Count == 1, string.Join("; ", sizes.Take(4).Select(g => $"{g.Key}: {(g.Count() == 1 ? "1 página" : $"{g.Count()} páginas")}")) + ".");
        var rows = new List<(string, string)>(wrong);
        if (right.Count > 0) rows.Add(("Bien", string.Join(", ", right.Select((r, n) => n == 0 ? r : char.ToLower(r[0]) + r[1..])) + "."));
        List<string> inks = [];
        try { inks = [.. PdfPrintProductionReport.Inspect(document).Colorants.Where(c => !c.IsProcess).Select(c => c.Name)]; }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { rows.Add(("Tintas especiales", "No se ha podido mirar: el PDF nombra un color que no trae.")); }
        if (inks.Count > 0) rows.Add(("Tintas especiales", string.Join(", ", inks.Take(10)) + ". Cada una es una plancha más."));
        if (clear.Count > 0) rows.Add(("Transparencias", $"Las hay{On(clear)}. Una imprenta actual no tiene problema con ellas."));
        if (count % 4 != 0 && count > 4) rows.Add(("Para un cuadernillo", $"Con {count} páginas quedarán {4 - count % 4} en blanco: se imprime de cuatro en cuatro."));
        return new ToolResult(null, wrong.Count == 0 ? "Todo bien para la imprenta." : wrong.Count == 1 ? "1 cosa que mirar antes de mandarlo a la imprenta." : $"{wrong.Count} cosas que mirar antes de mandarlo a la imprenta.") { Report = rows };
    }

    internal static string On(IEnumerable<int> pages)
    {
        int[] all = [.. pages.Distinct().Order()];
        return all.Length == 0 ? "" : all.Length == 1 ? $" (página {all[0] + 1})" : $" (páginas {string.Join(", ", all.Take(8).Select(p => p + 1))}{(all.Length > 8 ? "…" : "")})";
    }

    // ───────────────────────── Tamaño ─────────────────────────

    private static ToolResult Run(ToolInput i)
    {
        PdfDocument document = TextEditService.OpenDocument(i.Bytes);
        using PdfiumDocument render = PdfiumDocument.Open(i.Bytes);
        var root = Get(document, document.Trailer, "Root") as PdfDictionary ?? Dict();
        var sizes = new Dictionary<string, long>();
        var pictures = new List<(long Bytes, int Width, int Height)>();
        var seen = new HashSet<int>();
        bool code = false;
        var waiting = new Stack<(PdfObject Item, string Kind)>();
        waiting.Push((document.Trailer, ""));
        while (waiting.TryPop(out var next))
        {
            i.Cancel.ThrowIfCancellationRequested();
            PdfObject? item = next.Item;
            if (item is PdfIndirectReference reference)
            {
                if (!seen.Add(reference.ObjectNumber)) continue;
                try { item = Resolve(document, reference); }
                catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { continue; }
            }
            if (item is PdfArray list) { foreach (PdfObject child in list) waiting.Push((child, next.Kind)); continue; }
            PdfDictionary? facts = item is PdfStream s ? s.Dictionary : item as PdfDictionary;
            if (facts is null) continue;
            if (item is PdfStream stream)
            {
                string kind = Kind(document, facts, next.Kind);
                sizes[kind] = sizes.GetValueOrDefault(kind) + stream.EncodedData.Length;
                if (kind == "Imágenes") pictures.Add((stream.EncodedData.Length, (int)Number(Get(document, facts, "Width")), (int)Number(Get(document, facts, "Height"))));
            }
            // El código puede ir como texto suelto, sin ser un flujo aparte.
            code |= facts.ContainsKey(N("JS")) || Get(document, facts, "S") is PdfName does && does.ValueAsLatin1() == "JavaScript";
            foreach (var entry in facts)
                waiting.Push((entry.Value, entry.Key.ValueAsLatin1() switch
                {
                    "FontFile" or "FontFile2" or "FontFile3" or "ToUnicode" => "Fuentes",
                    "Contents" => "Texto y dibujos", "AP" => "Comentarios y formularios", "EmbeddedFiles" or "EF" => "Adjuntos",
                    "SMask" or "Mask" => "Imágenes", "StructTreeRoot" => "Etiquetas", "JS" => "Código", "Thumb" => "Miniaturas", "Metadata" => "Datos del documento", "DestOutputProfile" => "Color", _ => next.Kind is "Adjuntos" or "Comentarios y formularios" ? next.Kind : ""
                }));
        }
        long total = i.Bytes.Length;
        sizes["Lo demás"] = Math.Max(0, sizes.GetValueOrDefault("Lo demás") + total - sizes.Values.Sum());
        var rows = new List<(string, string)>
        {
            ("Tamaño", $"{Size(total)} · {render.PageCount} {(render.PageCount == 1 ? "página" : "páginas")} · {Size(total / Math.Max(1, render.PageCount))} por página"),
            ("Se va en", string.Join("\n", sizes.Where(p => p.Value * 200 > total).OrderByDescending(p => p.Value).Select(p => $"{p.Key}: {Size(p.Value)} ({100.0 * p.Value / total:0} %)"))),
        };
        if (pictures.Count > 0)
            rows.Add(("Imágenes", $"{pictures.Count}. " + (pictures.Count == 1 ? "Mide " : "Las mayores: ") + string.Join(" · ", pictures.OrderByDescending(p => p.Bytes).Take(3).Select(p => $"{p.Width} × {p.Height} ({Size(p.Bytes)})"))));

        var fonts = new SortedDictionary<string, bool>(StringComparer.CurrentCultureIgnoreCase);
        for (int p = 0; p < render.PageCount; p++)
            foreach (var (name, inside) in PageInfo.Fonts(document, p)) fonts[name] = inside && fonts.GetValueOrDefault(name, true);
        if (fonts.Count > 0)
        {
            string[] loose = [.. fonts.Where(f => !f.Value).Select(f => f.Key)];
            rows.Add(("Fuentes", $"{fonts.Count}: " + string.Join(", ", fonts.Keys.Take(12)) + (fonts.Count > 12 ? "…" : "")));
            if (loose.Length > 0) rows.Add(("Fuentes que no van dentro", string.Join(", ", loose.Take(12)) + ". En otro equipo se puede ver distinto."));
        }
        var paper = Enumerable.Range(0, render.PageCount).Select(p => render.GetGeometry(p).Displayed).GroupBy(d => PageInfo.Size(d.Width, d.Height)).OrderByDescending(g => g.Count()).ToList();
        rows.Add(("Papel", string.Join("\n", paper.Take(4).Select(g => paper.Count == 1 ? g.Key : $"{g.Key} ({g.Count()} pág.)")) + (paper.Count > 4 ? $"\ny {paper.Count - 4} más" : "")));
        int scans = Enumerable.Range(0, render.PageCount).Count(p => !render.GetText(p).Letters.Any(l => l.HasBox) && Ocr.OcrService.ImageCover(render, p) > 0.5);
        if (scans > 0) rows.Add(("Páginas escaneadas sin texto", $"{scans}. «Reconocer texto (OCR)» las hace buscables."));
        var extras = new List<string>();
        if (Access.Tagger.IsTagged(document)) extras.Add("etiquetas de accesibilidad");
        if (Get(document, root, "AcroForm") is PdfDictionary form && Get(document, form, "Fields") is PdfArray { Count: > 0 }) extras.Add("formulario");
        if (sizes.ContainsKey("Adjuntos")) extras.Add("ficheros adjuntos");
        if (Get(document, root, "OCProperties") is not null) extras.Add("capas");
        if (Get(document, root, "Outlines") is PdfDictionary outlines && outlines.ContainsKey(N("First"))) extras.Add("marcadores");
        if (code || sizes.ContainsKey("Código") || Get(document, root, "Names") is PdfDictionary names && Get(document, names, "JavaScript") is not null) extras.Add("código (JavaScript)");
        if (i.Bytes.AsSpan().IndexOf("/ByteRange"u8) >= 0) extras.Add("firma con certificado");
        if (extras.Count > 0) rows.Add(("Lleva", string.Join(", ", extras)));
        string version = Get(document, root, "Version") is PdfName newer ? newer.ValueAsLatin1() : System.Text.Encoding.Latin1.GetString(i.Bytes, 0, Math.Min(12, i.Bytes.Length)).Split('-').ElementAtOrDefault(1)?.Trim() ?? "";
        if (version.Length >= 3) rows.Add(("Versión de PDF", version[..3]));
        string advice = sizes.GetValueOrDefault("Imágenes") > total / 2 && total > 1_000_000 ? " Casi todo son imágenes: «Comprimir» puede dejarlo en mucho menos." : "";
        return new ToolResult(null, $"{Size(total)}.{advice}") { Report = rows };
    }

    private static string Kind(PdfDocument document, PdfDictionary facts, string from)
    {
        string type = (Get(document, facts, "Type") as PdfName)?.ValueAsLatin1() ?? "", subtype = (Get(document, facts, "Subtype") as PdfName)?.ValueAsLatin1() ?? "";
        if (from is "Adjuntos" or "Miniaturas") return from;
        if (subtype == "Image") return "Imágenes";
        if (type is "ObjStm" or "XRef") return "Lo demás";
        if (from.Length > 0) return from;
        return subtype == "Form" || facts.ContainsKey(N("PatternType")) || facts.ContainsKey(N("ShadingType")) ? "Texto y dibujos" : subtype is "Type1C" or "CIDFontType0C" or "OpenType" ? "Fuentes" : "Lo demás";
    }

    private static string Size(long bytes) => bytes < 1000 ? $"{bytes} bytes" : bytes < 1_000_000 ? $"{bytes / 1000.0:N0} KB" : $"{bytes / 1e6:N1} MB";
}
