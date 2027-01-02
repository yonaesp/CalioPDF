using CalioPdf.Core.Compare;
using CalioPdf.Core.Creation;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Editing;
using KillerPdf.Engine.Fonts;

namespace CalioPdf.Core.Tools;

/// <summary>Comparar dos versiones de un PDF.</summary>
public static class CompareTools
{
    private const string Red = "#E5484D", Green = "#2E9E63", Amber = "#E08A00", Blue = "#1473E6";

    public static IEnumerable<DocumentTool> All() =>
    [
        new("comparar", T("Comprobar"), T("Comparar dos PDF"), "Compare", T("Busca qué ha cambiado entre una versión anterior y este documento"), Compare)
        {
            Words = T("comparar diferencias cambios versiones anterior distinto revisión"), Accept = T("Comparar"),
            Fields =
            [
                new("otro", T("Versión anterior"), FieldKind.File) { Extensions = ["pdf"] },
                new("resultado", T("Cómo se enseña"), FieldKind.Choice, "informe") { Choices = [("informe", T("En un informe, lado a lado")), ("marcar", T("Con marcas en este documento"))] },
                new("aspecto", T("Comparar también las imágenes y los dibujos"), FieldKind.Check, "sí"),
                new("mayúsculas", T("No distinguir mayúsculas de minúsculas"), FieldKind.Check, "no"),
            ]
        },
        new("superponer", T("Comprobar"), T("Superponer dos planos"), "Layers", T("La revisión anterior en rojo y esta en azul, una encima de otra: lo que sigue igual sale negro"), Overlay)
        {
            Words = T("planos revisión comparar colores encima capas"), Accept = T("Superponer"),
            Fields =
            [
                new("otro", T("Versión anterior"), FieldKind.File) { Extensions = ["pdf"] },
                new("encajar", T("Si un plano está corrido"), FieldKind.Choice, "sí") { Choices = [("sí", T("Encajarlo solo")), ("no", T("Dejarlo como está"))] },
                new("leyenda", T("Poner en una esquina qué es cada color"), FieldKind.Check, "sí"),
            ]
        },
    ];

    private static string Count(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n:N0} {many}";

    private static ToolResult Compare(ToolInput i)
    {
        byte[] previous = i.Pdf("otro");
        Open(previous).Dispose(); // si está dañada o pide contraseña, se dice aquí
        previous = Flat(previous, out bool oldFlat);
        byte[] current = Flat(i.Bytes, out bool newFlat);
        string unseen = oldFlat && newFlat ? "" : T(" Ojo: hay comentarios o casillas que no se han podido comparar.");
        string name = Path.GetFileName(i.Text("otro"));
        Comparison c;
        using PdfiumDocument old = Open(previous), now = PdfiumDocument.Open(current);
        c = DocumentComparer.Compare(old, now, i.On("mayúsculas"), i.On("aspecto"), i.Cancel, i.Progress, previous);
        string scanned = c.OldHasText && c.NewHasText ? "" : T(" No hay texto en ") + (c.OldHasText ? T("este documento") : c.NewHasText ? T("la versión anterior") : T("ninguno de los dos")) + T(": pasa antes «Reconocer texto (OCR)» para compararlo.");
        int added = c.Pages.Count(p => p.Old is null), removed = c.Pages.Count(p => p.New is null);
        if (c.NotLooked.Count > 0) unseen += T($" Ojo: {(c.NotLooked.Count == 1 ? T($"la página {c.NotLooked[0] + 1} ha cambiado de medidas y su aspecto no se ha comparado") : T($"{c.NotLooked.Count} páginas han cambiado de medidas y su aspecto no se ha comparado"))}: solo su texto.");
        if (c.Shifted.Count > 0)
        {
            double far = c.Shifted.Max(s => s.Millimetres ?? 0);
            unseen += " " + Count(c.Shifted.Count, T("página estaba corrida entera, o a otro tamaño, y se ha comparado ya encajada"), T("páginas estaban corridas enteras, o a otro tamaño, y se han comparado ya encajadas")) + (far > 0 ? T($" (hasta {far:0.0} mm)") : "") + ".";
        }
        bool same = true;
        if (c.Changes.Count == 0 && added + removed == 0 && !(same = SameUnseen(i.Pdf("otro"), i.Bytes))) unseen += T(" Pero cambia algo que no se ve en ellas: lo que dice una nota, adónde va un enlace, un adjunto o una acción.");
        // Lo que se ha pedido no mirar no se puede dar por igual.
        if (c.Changes.Count == 0 && added + removed == 0 && (!i.On("aspecto") || i.On("mayúsculas")))
            return new ToolResult(null, T("El texto es el mismo.") + (i.On("mayúsculas") ? T(" Puede cambiar alguna mayúscula: se ha pedido no distinguirlas.") : "") + (i.On("aspecto") ? "" : T(" Las imágenes y los dibujos no se han comparado.")) + unseen + scanned);
        if (c.Changes.Count == 0 && added + removed == 0) return new ToolResult(null, (oldFlat && newFlat && same && c.Shifted.Count == 0 ? T("Los dos documentos son iguales.") : T("No hay diferencias en las páginas.")) + unseen + scanned);
        string message = $"{Count(c.Changes.Count, T("cambio"), T("cambios"))}{(added > 0 ? $", {Count(added, T("página nueva"), T("páginas nuevas"))}" : "")}{(removed > 0 ? $", {Count(removed, T("página quitada"), T("páginas quitadas"))}" : "")}.{scanned}" + unseen;
        if (i.Text("resultado") == "marcar") return Mark(i, c, name, message);
        i.Progress?.Invoke(T("Haciendo el informe"));
        byte[] sheets = SideBySide(c, old, now, previous, current, i.Fonts, name, i.Name, i.Cancel);
        byte[] summary = Summary(c, name, i.Name, i.Fonts, message, i.Cancel);
        byte[] all = PageOperations.Combine([summary, sheets]);
        int first;
        using (PdfiumDocument s = PdfiumDocument.Open(summary)) first = s.PageCount;
        var marks = new List<PdfBookmarkOutlineItem> { new() { Title = T("Resumen"), Level = 0, PageIndex = 0, Destination = PdfDestination.At(null, null), IsOpen = true } };
        for (int p = 0; p < c.Pages.Count; p++)
            if (c.Changes.Count(x => On(x, c.Pages[p])) is > 0 and var n || c.Pages[p].Old is null || c.Pages[p].New is null)
                marks.Add(new() { Title = c.Pages[p] is { Old: null, New: { } q } ? T($"Página {q + 1}: nueva") : c.Pages[p] is { New: null, Old: { } o } ? T($"Página {o + 1} de la anterior: quitada") : T($"Página {c.Pages[p].New + 1}: {Count(c.Changes.Count(x => On(x, c.Pages[p])), T("cambio"), T("cambios"))}"),
                    Level = 0, PageIndex = first + p, Destination = PdfDestination.At(null, null) });
        return new ToolResult(InfoTools.SetBookmarks(all, marks), message) { OpensNew = true, Title = T("Comparación") };
    }

    private static ToolResult Overlay(ToolInput i)
    {
        byte[] previous = i.Pdf("otro");
        using PdfiumDocument old = Open(previous), now = PdfiumDocument.Open(i.Bytes);
        i.Progress?.Invoke(T("Emparejando las hojas"));
        var (pairs, _) = SheetPairs.Match(old, Labels(previous, old.PageCount), now, Labels(i.Bytes, now.PageCount), i.Cancel);
        var sheets = new List<OverlaySheet>();
        int moved = 0, unsure = 0;
        double farthest = 0;
        foreach (PagePair p in pairs)
        {
            i.Cancel.ThrowIfCancellationRequested();
            Affine fit = Affine.Identity;
            if (p is { Old: { } o, New: { } n } && i.Text("encajar") != "no")
            {
                i.Progress?.Invoke(T($"Encajando las hojas: {sheets.Count + 1} de {pairs.Count}"));
                (fit, AlignResult how) = Alignment.Find(old, o, now, n, i.Cancel);
                if (how == AlignResult.Unsure) unsure++;
                if (how == AlignResult.Moved) { moved++; if (fit.A == 1) farthest = Math.Max(farthest, Math.Sqrt(fit.E * fit.E + fit.F * fit.F) / 72 * 25.4); }
            }
            sheets.Add(new OverlaySheet(p.Old, p.New, fit));
        }
        i.Progress?.Invoke(T("Haciendo la superposición"));
        byte[] made = RevisionOverlay.Build(previous, i.Bytes, sheets);
        if (i.On("leyenda")) made = Legend(made, Path.GetFileName(i.Text("otro")), i.Name, i.Fonts);
        // Cada hoja, con el nombre de la suya.
        IReadOnlyList<string>? names = Labels(i.Bytes, now.PageCount), gone = Labels(previous, old.PageCount);
        if (names is not null) made = PageLabels.Set(made, sheets.Select((s, k) => (k, s)).ToDictionary(s => s.k, s => s.s.New is { } n ? names[n] : gone?[s.s.Old!.Value] ?? T($"Antes {s.s.Old + 1}")));
        int both = sheets.Count(s => s is { Old: not null, New: not null }), added = sheets.Count(s => s.Old is null), removed = sheets.Count(s => s.New is null);
        string[] said = [.. new[]
        {
            Count(both, T("plano superpuesto"), T("planos superpuestos")),
            moved > 0 ? farthest > 0 ? T($"{Count(moved, T("estaba corrido y se ha encajado", "plano"), T("estaban corridos y se han encajado", "plano"))} (hasta {farthest:0.0} mm)") : Count(moved, T("estaba corrido y se ha encajado", "plano"), T("estaban corridos y se han encajado", "plano")) : "",
            unsure > 0 ? T($"{unsure} sin encajar, porque no se parecen lo bastante") : "",
            added > 0 ? Count(added, T("plano nuevo"), T("planos nuevos")) : "", removed > 0 ? Count(removed, T("plano que ya no está"), T("planos que ya no están")) : ""
        }.Where(s => s.Length > 0)];
        return new ToolResult(made, string.Join("; ", said) + "." + (both > 0 ? T(" Si alguno no casa, botón derecho › «Encajar con dos puntos».") : "")) { OpensNew = true, Title = T("Superposición") };
    }

    private static IReadOnlyList<string>? Labels(byte[] bytes, int count)
    {
        try { return PageLabels.Read(TextEditService.OpenDocument(bytes), count); }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return null; }
    }

    private static byte[] Legend(byte[] made, string oldName, string newName, FontResolver fonts)
    {
        TrueTypeFont letter = (fonts.Resolve(new FontRequest("Arial", true, false, "Antes Ahora 0123456789"), null) ?? throw new ToolError(T("no hay ninguna fuente instalada."))).Font;
        var drawings = PageMarks.Sizes(TextEditService.OpenDocument(made)).Select((size, page) =>
        {
            var draw = new PdfContentStreamBuilder();
            double size1 = Math.Clamp(Math.Min(size.Width, size.Height) / 90, 6, 14), y = size.Height - size1 * 1.6, x = size1;
            foreach (var (text, color) in new[] { (T($"Antes: {oldName}"), RevisionOverlay.Before), (T($"Ahora: {newName}"), RevisionOverlay.After) })
            {
                string shown = text.Length > 70 ? text[..69] + "…" : text;
                double wide = shown.EnumerateRunes().Sum(r => letter.GetAdvanceWidth(letter.GetGlyphId(r.Value))) * size1 / letter.UnitsPerEm;
                draw.SetFillGray(1).Rectangle(x - size1 * 0.3, y - size1 * 0.35, wide + size1 * 0.6, size1 * 1.3).Fill()
                    .SetFillRgb(color.R, color.G, color.B).BeginText().SetFont(letter, size1).SetTextMatrix(1, 0, 0, 1, x, y).ShowUnicodeText(shown).EndText();
                x += wide + size1 * 1.4;
            }
            return new PageMarks.Drawing(page, size.Width, size.Height, draw);
        }).ToList();
        return PageMarks.Apply(made, "leyenda", drawings, behind: false);
    }

    private static PdfiumDocument Open(byte[] bytes)
    {
        try { return PdfiumDocument.Open(bytes); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { throw new ToolError(T("no se puede abrir la versión anterior: está dañada o pide contraseña.")); }
    }

    /// <summary>Con los comentarios y las casillas en la propia página: así se comparan y salen en el informe.</summary>
    private static byte[] Flat(byte[] bytes, out bool done)
    {
        done = true;
        try
        {
            byte[] flat = ProtectTools.Flat(bytes, true, true, out _, out int skipped);
            done = skipped == 0;
            return flat;
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or FormatException) { done = false; return bytes; }
    }

    private static bool SameUnseen(byte[] before, byte[] after)
    {
        var nobody = new HashSet<string>();
        try { return UnseenParts.Read(TextEditService.OpenDocument(before), nobody, notes: true) is { } a && UnseenParts.Read(TextEditService.OpenDocument(after), nobody, notes: true) is { } b && a.SetEquals(b); }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return false; }
    }

    private static bool On(Change c, PagePair p) => c.New.Any(b => b.Page == p.New) || c.Old.Any(b => b.Page == p.Old);

    private static string Color(ChangeKind kind) => kind switch { ChangeKind.Added => Green, ChangeKind.Removed => Red, ChangeKind.Replaced => Amber, _ => Blue };

    private static string Says(ChangeKind kind) => kind switch { ChangeKind.Added => T("Añadido"), ChangeKind.Removed => T("Quitado"), ChangeKind.Replaced => T("Cambiado"), _ => T("Aspecto") };

    // ───────────────────────── Marcas en el documento ─────────────────────────

    private static ToolResult Mark(ToolInput i, Comparison c, string name, string message)
    {
        string author = T($"Comparación con {name}");
        var notes = new List<CommentExchange.Comment>();
        foreach (Change x in c.Changes)
        {
            if (x.New.Count == 0)
            {
                if (x.At is not { } at) continue;
                notes.Add(new(at.Page, new PdfContentBounds(at.X, at.Y, at.X + 18, at.Y + 18), new OverlaySpec { Kind = OverlayKind.Note, Text = T($"Quitado: {x.Before}"), Color = Red }, author, []));
                continue;
            }
            foreach (var page in x.New.GroupBy(b => b.Page))
            {
                PdfContentBounds[] boxes = [.. page.Select(b => b.Box)];
                var box = new PdfContentBounds(boxes.Min(b => b.Left), boxes.Min(b => b.Bottom), boxes.Max(b => b.Right), boxes.Max(b => b.Top));
                string text = x.Kind switch { ChangeKind.Added => T("Añadido"), ChangeKind.Replaced => T($"Antes: {x.Before}"), _ => x.Before.Length > 0 ? T($"La página medía {x.Before}") : T("Aquí ha cambiado una imagen o un dibujo") };
                notes.Add(new(page.Key, box, x.Kind == ChangeKind.Look
                    ? new OverlaySpec { Kind = OverlayKind.Rectangle, Text = text, Color = Blue, Stroke = 1.5 }
                    : new OverlaySpec { Kind = OverlayKind.Highlight, Text = text, Color = x.Kind == ChangeKind.Added ? "#9BE7B8" : "#FFD27A", Quads = [.. boxes.Select(b => new[] { b.Left, b.Bottom, b.Right, b.Top })] }, author, []));
            }
        }
        if (notes.Count > 400) throw new ToolError(T($"hay {notes.Count} cambios: son demasiados para marcarlos uno a uno. Elige el informe."));
        var (document, placed, _) = CommentExchange.Apply(new OverlayService(i.Fonts), i.Bytes, notes, i.Cancel);
        return ToolResult.Of(document, T($"{message} {Count(placed, T("marca puesta"), T("marcas puestas"))}: están en el panel de comentarios."));
    }

    // ───────────────────────── Informe ─────────────────────────

    private const double Head = 26, Gap = 14;

    private static byte[] SideBySide(Comparison c, PdfiumDocument old, PdfiumDocument now, byte[] previous, byte[] current, FontResolver fonts, string oldName, string newName, CancellationToken cancel)
    {
        TrueTypeFont letter = (fonts.Resolve(new FontRequest("Arial", true, false, "Antes Ahora 0123456789"), null) ?? throw new ToolError(T("no hay ninguna fuente instalada."))).Font;
        var paper = new PdfDocumentBuilder();
        var sizes = new List<(double A, double B, double H)>();
        foreach (PagePair p in c.Pages)
        {
            var a = p.Old is { } o ? old.GetGeometry(o).Displayed : (0, 0);
            var b = p.New is { } n ? now.GetGeometry(n).Displayed : (0, 0);
            double wa = a.Item1 > 0 ? a.Item1 : b.Item1, wb = b.Item1 > 0 ? b.Item1 : a.Item1, h = Math.Max(a.Item2, b.Item2);
            sizes.Add((wa, wb, h));
            var draw = new PdfContentStreamBuilder().SetFillRgb(0.93, 0.94, 0.95).Rectangle(0, 0, wa + wb + Gap, h + Head).Fill().SetFillGray(1);
            draw.Rectangle(0, h - a.Item2, wa, a.Item2 > 0 ? a.Item2 : h).Fill().Rectangle(wa + Gap, h - b.Item2, wb, b.Item2 > 0 ? b.Item2 : h).Fill();
            Title(draw, 8, p.Old is { } x ? T($"Antes · {oldName} · página {x + 1}") : T("No estaba en la versión anterior"), wa - 16);
            Title(draw, wa + Gap + 8, p.New is { } y ? T($"Ahora · {newName} · página {y + 1}") : T("Ya no está"), wb - 16);
            paper.AddPage(wa + wb + Gap, h + Head, draw);

            void Title(PdfContentStreamBuilder d, double left, string text, double room)
            {
                double Wide(string t) => t.EnumerateRunes().Sum(r => letter.GetAdvanceWidth(letter.GetGlyphId(r.Value))) * 10.0 / letter.UnitsPerEm;
                while (text.Length > 12 && Wide(text) > room) text = text[..^2].TrimEnd('…') + "…";
                d.SetFillRgb(0.2, 0.22, 0.25).BeginText().SetFont(letter, 10).SetTextMatrix(1, 0, 0, 1, left, h + 9).ShowUnicodeText(text).EndText();
            }
        }
        byte[] bytes = paper.Build();
        bytes = Bring(bytes, previous, [.. c.Pages.Select((p, k) => (Page: k, Source: p.Old)).Where(p => p.Source is not null).Select(p => (p.Page, p.Source!.Value))],
            k => Affine.Translate(0, sizes[k].H - old.GetGeometry(c.Pages[k].Old!.Value).Displayed.Height));
        bytes = Bring(bytes, current, [.. c.Pages.Select((p, k) => (Page: k, Source: p.New)).Where(p => p.Source is not null).Select(p => (p.Page, p.Source!.Value))],
            k => Affine.Translate(sizes[k].A + Gap, sizes[k].H - now.GetGeometry(c.Pages[k].New!.Value).Displayed.Height));

        var marks = new List<PageMarks.Drawing>();
        ILookup<int, int> olds = c.Changes.SelectMany((x, n) => x.Old.Select(b => (b.Page, n))).Distinct().ToLookup(b => b.Page, b => b.n), news = c.Changes.SelectMany((x, n) => x.New.Select(b => (b.Page, n))).Distinct().ToLookup(b => b.Page, b => b.n);
        for (int k = 0; k < c.Pages.Count; cancel.ThrowIfCancellationRequested(), k++)
        {
            var (wa, wb, h) = sizes[k];
            var draw = new PdfContentStreamBuilder();
            bool any = false;
            var taken = new List<(double Side, double Y, double End)>();
            foreach (int n in (c.Pages[k].Old is { } was ? olds[was] : []).Union(c.Pages[k].New is { } then ? news[then] : []).Order().Take(3000))
            {
                Change x = c.Changes[n];
                Side(x.Old.Where(b => b.Page == c.Pages[k].Old), old, 0, x.Kind == ChangeKind.Replaced ? Amber : x.Kind == ChangeKind.Look ? Blue : Red);
                Side(x.New.Where(b => b.Page == c.Pages[k].New), now, wa + Gap, x.Kind == ChangeKind.Replaced ? Amber : x.Kind == ChangeKind.Look ? Blue : Green);

                void Side(IEnumerable<(int Page, PdfContentBounds Box)> boxes, PdfiumDocument from, double shift, string color)
                {
                    bool first = true;
                    foreach (var (page, box) in boxes)
                    {
                        PageGeometry g = from.GetGeometry(page);
                        var (ax, ay) = DocumentComparer.Shown(g, box.Left, box.Bottom);
                        var (bx, by) = DocumentComparer.Shown(g, box.Right, box.Top);
                        double l = Math.Min(ax, bx) + shift - 1, r = Math.Max(ax, bx) + shift + 1, top = h - Math.Min(ay, by) + 1, bottom = h - Math.Max(ay, by) - 1;
                        var rgb = OverlayService.Rgb(color);
                        any = true;
                        if (x.Kind == ChangeKind.Look) draw.SaveState().SetStrokeRgb(rgb.Red, rgb.Green, rgb.Blue).SetLineWidth(1.5).Rectangle(l, bottom, r - l, top - bottom).Stroke().RestoreState();
                        else draw.SaveState().SetOpacity(0.3).SetFillRgb(rgb.Red, rgb.Green, rgb.Blue).Rectangle(l, bottom, r - l, top - bottom).Fill().RestoreState();
                        if (!first) continue;
                        first = false;
                        // El número del cambio, el mismo que en el resumen, en el margen y a su altura: encima taparía letras.
                        string label = (n + 1).ToString();
                        double wide = 3.8 * label.Length + 4, y = Math.Clamp((top + bottom) / 2 - 4.5, 0, h - 9), left = shift + 3;
                        foreach (var t in taken.Where(t => t.Side == shift && Math.Abs(t.Y - y) < 10).OrderBy(t => t.End)) left = Math.Max(left, t.End + 1.5);
                        taken.Add((shift, y, left + wide));
                        draw.SetFillRgb(rgb.Red, rgb.Green, rgb.Blue).Rectangle(left, y, wide, 9).Fill().SetFillGray(1).BeginText().SetFont(letter, 6.5).SetTextMatrix(1, 0, 0, 1, left + 2, y + 2.2).ShowUnicodeText(label).EndText();
                    }
                }
            }
            if (any) marks.Add(new PageMarks.Drawing(k, wa + wb + Gap, h + Head, draw));
        }
        return PageMarks.Apply(bytes, "comparación", marks, behind: false, replace: false);

        static byte[] Bring(byte[] target, byte[] from, List<(int Page, int Source)> pages, Func<int, Affine> fit) => pages.Count == 0 ? target
            : PageMarks.Place(TextEditService.OpenDocument(target), TextEditService.OpenDocument(from), pages, "comparación", false, n => fit(pages[n].Page));
    }

    private static byte[] Summary(Comparison c, string oldName, string newName, FontResolver fonts, string message, CancellationToken cancel)
    {
        int Of(ChangeKind kind) => c.Changes.Count(x => x.Kind == kind);
        static GridCell Head(string t) => new(t, bold: true);
        const int Most = 500;
        var blocks = new List<Block>
        {
            new Words(T("Comparación de documentos")) { Heading = 1 },
            new Words([new Run(T("Antes: ")) { Bold = true }, new Run(oldName)]) { After = 2 },
            new Words([new Run(T("Ahora: ")) { Bold = true }, new Run(newName)]) { After = 2 },
            new Words([new Run(T("Fecha: ")) { Bold = true }, new Run(LongDayAndTime(DateTime.Now))]) { After = 10 },
            new Words(message) { After = 10 },
            new Grid([new GridRow([Head(T("Añadido")), Head(T("Quitado")), Head(T("Cambiado")), Head(T("Imágenes y dibujos")), Head(T("Páginas nuevas")), Head(T("Páginas quitadas"))]) { Fill = "#E8ECF2" },
                new GridRow([Number(Of(ChangeKind.Added), Green), Number(Of(ChangeKind.Removed), Red), Number(Of(ChangeKind.Replaced), Amber), Number(Of(ChangeKind.Look), Blue), Number(c.Pages.Count(p => p.Old is null), Green), Number(c.Pages.Count(p => p.New is null), Red)])]) { After = 14 },
        };
        var rows = new List<GridRow> { new([Head(T("N.º")), Head(T("Página")), Head(T("Cambio")), Head(T("Antes")), Head(T("Ahora"))]) { Fill = "#E8ECF2" } };
        foreach (var (x, n) in c.Changes.Take(Most).Select((x, n) => (x, n)))
            rows.Add(new([Small($"{n + 1}"), Small(x.New.Count > 0 ? $"{x.New[0].Page + 1}" : T($"{x.Old[0].Page + 1} (antes)")), Small(Says(x.Kind), Color(x.Kind)), Small(Short(x.Before)), Small(x.Kind == ChangeKind.Look && x.After.Length == 0 ? T("Se ve distinto") : Short(x.After))]));
        if (c.Changes.Count > 0) blocks.Add(new Grid(rows) { Header = 1, Widths = [0.6, 1.1, 1.2, 4, 4] });
        if (c.Changes.Count > Most) blocks.Add(new Words(T($"Y {c.Changes.Count - Most:N0} cambios más, señalados en las páginas que siguen.")));
        return new Composer(fonts, new Sheet { Title = T("Comparación de documentos"), Foot = (p, t) => t == 1 ? [] : [new Words($"{p} / {t}") { Size = 8.5, Align = TextAlign.Center, Color = "#6B7280" }] }).Build(blocks, cancel);

        static GridCell Number(int n, string color) => new($"{n:N0}", TextAlign.Center, true, n > 0 ? color : "#6B7280");
        static GridCell Small(string t, string? color = null) => new([new Words(t) { Size = 9, Color = color, Bold = color is not null, After = 0 }]);
        static string Short(string t) => t.Length > 300 ? t[..300].TrimEnd() + "…" : t;
    }
}
