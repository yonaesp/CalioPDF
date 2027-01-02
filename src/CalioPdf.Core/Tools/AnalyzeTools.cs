using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Parsing;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Tools;

/// <summary>De qué está hecho el documento: en qué se va el tamaño, qué fuentes usa y qué imágenes lleva.</summary>
public static class AnalyzeTools
{
    public static IEnumerable<DocumentTool> All() =>
    [
        new("analizar", T("Comprobar"), T("Analizar el documento"), "Info", T("En qué se va el tamaño, qué fuentes usa y qué lleva dentro"), Run)
            { Words = T("tamaño peso ocupa espacio fuentes imágenes versión auditar"), Accept = T("Analizar") },
        new("imprenta", T("Comprobar"), T("Comprobar para la imprenta"), "Print", T("Avisa de lo que suele dar problemas al imprimir: fotos con pocos puntos, fuentes que faltan, colores, sangrado y rayas finas"), Press)
        {
            Words = T("comprobación previa preflight sangrado cmyk resolución ppp tintas pantone copistería"), Accept = T("Comprobar"),
            Fields = [new("ppp", T("Puntos por pulgada que hacen falta"), FieldKind.Number, "200") { Min = 72, Max = 1200, Step = 50 }, new("sangrado", T("Sangrado que pide la imprenta (mm)"), FieldKind.Number, "3") { Max = 20 }]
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
            i.Progress?.Invoke(T($"Página {p + 1} de {count}"));
            foreach (var (w, h, dpi) in render.GetImageSizes(p)) if (w > 60 && h > 60 && dpi > 1 && dpi < least * 0.98) poor[p] = Math.Min(poor.GetValueOrDefault(p, dpi), dpi);
            foreach (var (name, inside) in PageInfo.Fonts(document, p)) if (!inside) loose.Add(name);
            var scale = new Stack<double>(); double now = 1;
            if (ScreenColors(document, pages[p].Resources, reader.ReadInstructions(p), [], 0)) screen.Add(p);
            foreach (var ins in reader.ReadInstructions(p))
                switch (ins.Operator)
                {
                    case "q": scale.Push(now); break;
                    case "Q": if (scale.TryPop(out double old)) now = old; break;
                    case "cm" when ins.Operands.Count == 6: now *= Math.Sqrt(Math.Abs(Number(ins.Operands[0]) * Number(ins.Operands[3]) - Number(ins.Operands[1]) * Number(ins.Operands[2]))); break;
                    case "k" or "K": press.Add(p); break;
                    case "w" when Number(ins.Operands.FirstOrDefault()) * now < 0.2: thin.Add(p); break;
                }
            if (Get(document, pages[p].Resources, "ExtGState") is PdfDictionary states && states.Any(s => Resolve(document, s.Value) is PdfDictionary g && (Number(Get(document, g, "ca"), 1) < 1 || Number(Get(document, g, "CA"), 1) < 1 || Get(document, g, "SMask") is PdfDictionary))) clear.Add(p);
            PdfPageBoxBounds trim = boxes[p].TrimBox, full = boxes[p].BleedBox;
            if (new[] { trim.Left - full.Left, trim.Bottom - full.Bottom, full.Right - trim.Right, full.Top - trim.Top }.Min() < bleed - 0.5) short_.Add(p);
        }
        Rate(T("Fotos con puntos de sobra"), poor.Count == 0, T($"Hay imágenes con menos de {least:0} ppp{On(poor.Keys)}; la peor, a {(poor.Count > 0 ? poor.Values.Min() : 0):0}. Se verán borrosas."));
        Rate(T("Fuentes dentro del PDF"), loose.Count == 0, T($"Faltan {string.Join(", ", loose.Take(8))}{(loose.Count > 8 ? "…" : "")}. «Guardar como PDF/A» las mete dentro."));
        Rate(T("Colores de imprenta"), screen.Count == 0, T($"Hay colores de pantalla (RGB){On(screen)}{(press.Count > 0 ? T(", mezclados con otros de imprenta (CMYK)") : "")}. La imprenta los convertirá, y los muy vivos salen más apagados."));
        if (bleed > 0) Rate(T("Sangrado"), short_.Count == 0, T($"{(short_.Count == count ? T("No tiene") : T("Falta en algunas páginas") + On(short_))}. Solo hace falta si el color llega hasta el borde del papel."));
        Rate(T("Rayas que se ven"), thin.Count == 0, T($"Hay rayas de menos de 0,2 puntos{On(thin)}: en papel casi no se ven."));
        var sizes = Enumerable.Range(0, count).GroupBy(p => PageInfo.Size(render.GetGeometry(p).Displayed.Width, render.GetGeometry(p).Displayed.Height)).OrderByDescending(g => g.Count()).ToList();
        Rate(T("Todas las páginas miden igual"), sizes.Count == 1, string.Join("; ", sizes.Take(4).Select(g => $"{g.Key}: {(g.Count() == 1 ? T("1 página") : T($"{g.Count()} páginas"))}")) + ".");
        var rows = new List<(string, string)>(wrong);
        if (right.Count > 0) rows.Add((T("Bien"), string.Join(", ", right.Select((r, n) => n == 0 ? r : Inside(r))) + "."));
        List<string> inks = [];
        try { inks = [.. PdfPrintProductionReport.Inspect(document).Colorants.Where(c => !c.IsProcess).Select(c => c.Name)]; }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { rows.Add((T("Tintas especiales"), T("No se ha podido mirar: el PDF nombra un color que no trae."))); }
        if (inks.Count > 0) rows.Add((T("Tintas especiales"), string.Join(", ", inks.Take(10)) + T(". Cada una es una plancha más.")));
        if (clear.Count > 0) rows.Add((T("Transparencias"), T($"Las hay{On(clear)}. Una imprenta actual no tiene problema con ellas.")));
        if (count % 4 != 0 && count > 4) rows.Add((T("Para un cuadernillo"), T($"Con {count} páginas quedarán {4 - count % 4} en blanco: se imprime de cuatro en cuatro.")));
        return new ToolResult(null, wrong.Count == 0 ? T("Todo bien para la imprenta.") : wrong.Count == 1 ? T("1 cosa que mirar antes de mandarlo a la imprenta.") : T($"{wrong.Count} cosas que mirar antes de mandarlo a la imprenta.")) { Report = rows };
    }

    /// <summary>Hay algo en RGB: un color, una foto o lo de dentro de un grupo. Un gris escrito en RGB no cuenta.</summary>
    private static bool ScreenColors(PdfDocument document, PdfDictionary resources, IEnumerable<PdfContentInstruction> content, HashSet<PdfStream> seen, int depth)
    {
        Limits.Deep();
        bool stroke = false, fill = false;
        bool Space(PdfObject? named) => named is PdfName name && Rgb(document, Get(document, resources, "ColorSpace") is PdfDictionary own && Get(document, own, name.ValueAsLatin1()) is { } known ? known : name, 0);
        bool Colored(PdfContentInstruction ins) => ins.Operands.Count == 3 && ins.Operands.Select(o => Number(o)).Distinct().Count() > 1;
        foreach (PdfContentInstruction ins in content)
            switch (ins.Operator)
            {
                case "rg" or "RG" when Colored(ins): return true;
                case "cs": fill = Space(ins.Operands.FirstOrDefault()); break;
                case "CS": stroke = Space(ins.Operands.FirstOrDefault()); break;
                case "sc" or "scn" when fill && Colored(ins): return true;
                case "SC" or "SCN" when stroke && Colored(ins): return true;
                case "Do" when ins.Operands is [PdfName drawn] && Get(document, resources, "XObject") is PdfDictionary objects && Get(document, objects, drawn.ValueAsLatin1()) is PdfStream item && seen.Add(item):
                    string kind = Get(document, item.Dictionary, "Subtype") is PdfName type ? type.ValueAsLatin1() : "";
                    if (kind == "Image" && Get(document, item.Dictionary, "ColorSpace") is { } space && (space is PdfName ? Space(space) : Rgb(document, space, 0))) return true;
                    if (kind != "Form" || depth > 8) break;
                    try { if (ScreenColors(document, Get(document, item.Dictionary, "Resources") as PdfDictionary ?? resources, [.. PdfContentStreamReader.Read(KillerPdf.Engine.Filters.PdfStreamDecoder.Decode(item))], seen, depth + 1)) return true; }
                    catch (Exception e) when (e is FormatException or NotSupportedException or InvalidOperationException) { }
                    break;
            }
        return false;
    }

    private static bool Rgb(PdfDocument document, PdfObject? space, int depth) => depth < 4 && Resolve(document, space) switch
    {
        PdfName name => name.ValueAsLatin1() is "DeviceRGB" or "CalRGB" or "RGB",
        PdfArray { Count: > 1 } parts when Resolve(document, parts[0]) is PdfName kind => kind.ValueAsLatin1() switch
        {
            "CalRGB" => true,
            "ICCBased" => Resolve(document, parts[1]) is PdfStream profile && Number(Get(document, profile.Dictionary, "N")) == 3,
            "Indexed" => Rgb(document, parts[1], depth + 1),
            _ => false
        },
        _ => false
    };

    internal static string On(IEnumerable<int> pages)
    {
        int[] all = [.. pages.Distinct().Order()];
        return all.Length == 0 ? "" : all.Length == 1 ? T($" (página {all[0] + 1})") : T($" (páginas {string.Join(", ", all.Take(8).Select(p => p + 1))}{(all.Length > 8 ? "…" : "")})");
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
        int broken = 0;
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
                catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { broken++; continue; }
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
            (T("Tamaño"), T($"{Size(total)} · {render.PageCount} {(render.PageCount == 1 ? T("página") : T("páginas"))} · {Size(total / Math.Max(1, render.PageCount))} por página")),
            (T("Se va en"), string.Join("\n", sizes.Where(p => p.Value * 200 > total).OrderByDescending(p => p.Value).Select(p => $"{T(p.Key)}: {Size(p.Value)} ({100.0 * p.Value / total:0} %)"))),
        };
        if (pictures.Count > 0)
            rows.Add((T("Imágenes"), $"{pictures.Count}. " + (pictures.Count == 1 ? T("Mide ") : T("Las mayores: ")) + string.Join(" · ", pictures.OrderByDescending(p => p.Bytes).Take(3).Select(p => $"{p.Width} × {p.Height} ({Size(p.Bytes)})"))));

        var fonts = new SortedDictionary<string, bool>(StringComparer.CurrentCultureIgnoreCase);
        for (int p = 0; p < render.PageCount; p++)
            foreach (var (name, inside) in PageInfo.Fonts(document, p)) fonts[name] = inside && fonts.GetValueOrDefault(name, true);
        if (fonts.Count > 0)
        {
            string[] loose = [.. fonts.Where(f => !f.Value).Select(f => f.Key)];
            rows.Add((T("Fuentes"), $"{fonts.Count}: " + string.Join(", ", fonts.Keys.Take(12)) + (fonts.Count > 12 ? "…" : "")));
            if (loose.Length > 0) rows.Add((T("Fuentes que no van dentro"), string.Join(", ", loose.Take(12)) + T(". En otro equipo se puede ver distinto.")));
        }
        var paper = Enumerable.Range(0, render.PageCount).Select(p => render.GetGeometry(p).Displayed).GroupBy(d => PageInfo.Size(d.Width, d.Height)).OrderByDescending(g => g.Count()).ToList();
        rows.Add((T("Papel"), string.Join("\n", paper.Take(4).Select(g => paper.Count == 1 ? g.Key : T($"{g.Key} ({g.Count()} pág.)"))) + (paper.Count > 4 ? T($"\ny {paper.Count - 4} más") : "")));
        int scans = Enumerable.Range(0, render.PageCount).Count(p => !render.GetText(p).Letters.Any(l => l.HasBox) && Ocr.OcrService.ImageCover(render, p) > 0.5);
        if (scans > 0) rows.Add((T("Páginas escaneadas sin texto"), T($"{scans}. «Reconocer texto (OCR)» las hace buscables.")));
        var extras = new List<string>();
        if (Access.Tagger.IsTagged(document)) extras.Add(T("etiquetas de accesibilidad"));
        if (Get(document, root, "AcroForm") is PdfDictionary form && Get(document, form, "Fields") is PdfArray { Count: > 0 }) extras.Add(T("formulario"));
        if (sizes.ContainsKey("Adjuntos")) extras.Add(T("ficheros adjuntos"));
        if (Get(document, root, "OCProperties") is not null) extras.Add(T("capas"));
        if (Get(document, root, "Outlines") is PdfDictionary outlines && outlines.ContainsKey(N("First"))) extras.Add(T("marcadores"));
        if (code || sizes.ContainsKey("Código") || Get(document, root, "Names") is PdfDictionary names && Get(document, names, "JavaScript") is not null) extras.Add(T("código (JavaScript)"));
        if (i.Bytes.AsSpan().IndexOf("/ByteRange"u8) >= 0) extras.Add(T("firma con certificado"));
        if (extras.Count > 0) rows.Add((T("Lleva"), string.Join(", ", extras)));
        if (broken > 0) rows.Add((T("Sin mirar"), T($"{broken} {(broken == 1 ? T("parte mal escrita") : T("partes mal escritas"))}: puede llevar algo que aquí no sale.")));
        string version = Get(document, root, "Version") is PdfName newer ? newer.ValueAsLatin1() : System.Text.Encoding.Latin1.GetString(i.Bytes, 0, Math.Min(12, i.Bytes.Length)).Split('-').ElementAtOrDefault(1)?.Trim() ?? "";
        if (version.Length >= 3) rows.Add((T("Versión de PDF"), version[..3]));
        string advice = sizes.GetValueOrDefault("Imágenes") > total / 2 && total > 1_000_000 ? T(" Casi todo son imágenes: «Comprimir» puede dejarlo en mucho menos.") : "";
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
