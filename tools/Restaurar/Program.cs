// Restaurar: en cada PDF cambia tres textos varias veces (letra, texto, tamaño, sitio), añade un objeto, inserta una página
// delante y comprueba que restaurar el primero deja la página como si nunca se hubiera tocado, sin perder lo demás.
// Uso: Restaurar <carpeta> [parte] [de cuántas]. Sale con 1 si algo queda mal.
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;

int part = args.Length > 1 ? int.Parse(args[1]) : 0, parts = args.Length > 2 ? int.Parse(args[2]) : 1;
var service = new TextEditService(new FontResolver(SystemFontIndex.Build()));
var overlays = new OverlayService(service.Fonts);
int tried = 0, exact = 0, refused = 0, wrong = 0, font = 0, fontExact = 0, fontRefused = 0, notChanged = 0, painted = 0, still = 0;
var files = Directory.EnumerateFiles(args[0], "*.pdf", SearchOption.AllDirectories).Order().Where((_, i) => i % parts == part).ToList();
foreach (string file in files)
{
    string name = Path.GetFileName(file);
    DocumentSession session;
    try { session = DocumentSession.Open(file); _ = session.Engine; if (!session.CanModify || session.PageCount > 400) { session.Dispose(); continue; } }
    catch (Exception) { continue; }
    using (session)
        try { Try(session, name); }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { Console.WriteLine($"-- {name}: {e.Message}"); }
}
Console.WriteLine($"== {files.Count} PDF · {tried} textos: {exact} exactos, {refused} rechazados, {wrong} MAL · volver a la fuente: {font}, {fontExact} exactos, {fontRefused} rechazados · {notChanged} no se dejaron editar · color: {painted}, {still} sin mover nada");
return wrong > 0 ? 1 : 0;

bool Edit(DocumentSession s, EditableBlock block, string text, TextFormat format)
{
    try
    {
        BlockStyle style = service.DescribeStyle(s.Engine, s.Fonts, block);
        EditOutcome done = service.Apply(s.Bytes, block, text, false, format);
        if (done.RowsChanged == 0) return false;
        s.Push(done.Document, new TextEdit(service, block, style, text, false, format));
        return true;
    }
    catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return false; }
}

// El bloque que ha quedado donde estaba otro, tras cambiarlo.
EditableBlock? At(DocumentSession s, int page, PdfContentBounds at, string text) =>
    s.GetBlocks(page).Where(b => b.Text.Replace("\n", "").Replace(" ", "").Contains(text.Replace("\n", "").Replace(" ", ""), StringComparison.Ordinal)
        && Math.Abs(b.Bounds.Top - at.Top) < 15).MinBy(b => Math.Abs(b.Bounds.Left - at.Left));

double Differs(byte[] a, byte[] b, int page)
{
    using PdfiumDocument x = PdfiumDocument.Open(a), y = PdfiumDocument.Open(b);
    if (x.PageCount != y.PageCount) return 1;
    return PageCheck.Compare(x, y, page, []).OutsideRatio;
}

void Try(DocumentSession session, string name)
{
    int page = 0;
    var blocks = session.GetBlocks(page).Where(b => b.Text.Count(char.IsLetter) >= 4).ToList();
    if (blocks.Count < 3) return;
    EditableBlock a = blocks[blocks.Count / 3], c = blocks[^1];
    var serif = new TextFormat { Family = "Liberation Serif" };

    // Cambiar solo el color no puede mover ni una letra.
    byte[] red = service.Apply(session.Bytes, a, a.Text, false, new TextFormat { Color = new PdfRgbColor(1, 0, 0) }).Document;
    using (PdfiumDocument x = PdfiumDocument.Open(session.Bytes), y = PdfiumDocument.Open(red))
    {
        var before = x.GetChars(page).Where(c => c.Char > ' ').OrderBy(c => c.Left).ThenBy(c => c.Bottom).ToList(); var after = y.GetChars(page).Where(c => c.Char > ' ').OrderBy(c => c.Left).ThenBy(c => c.Bottom).ToList();
        painted++;
        if (before.Count == after.Count && before.Zip(after).All(p => p.First.Char == p.Second.Char && Math.Abs(p.First.Left - p.Second.Left) < 0.02 && Math.Abs(p.First.Bottom - p.Second.Bottom) < 0.02)) still++;
        else
        {
            var moved = before.Zip(after).Where(z => z.First.Char != z.Second.Char || Math.Abs(z.First.Left - z.Second.Left) >= 0.02 || Math.Abs(z.First.Bottom - z.Second.Bottom) >= 0.02).ToList();
            string why = $"{before.Count} letras y {after.Count}; {moved.Count} distintas, la primera {moved.FirstOrDefault()}";
            try { PageSurgeon.PaintText(session.Bytes, page, [.. a.Rows.Select(r => r.Bounds)], new PdfRgbColor(1, 0, 0)); }
            catch (Exception e) { why = e.Message; }
            Console.WriteLine($"   {name}: el color mueve letras de «{Cut(a.Text)}»: {why}");
        }
    }
    if (!Edit(session, a, a.Text, serif)) { notChanged++; return; }
    tried++;
    if (At(session, page, a.Bounds, a.Text) is not { } a1 || session.HistoryOf(a1) is null)
    { wrong++; Console.WriteLine($"MAL {name}: no encuentra el rastro de «{Cut(a.Text)}»"); return; }

    // Volver a la fuente de antes, cambiando a la vez el color.
    byte[] onlyColor;
    try { onlyColor = service.Apply(session.Bytes.Length > 0 ? Original(session) : [], a, a.Text, false, new TextFormat { Color = new PdfRgbColor(1, 0, 0) }).Document; }
    catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { onlyColor = []; }
    if (onlyColor.Length > 0)
    {
        font++;
        try
        {
            BlockStyle now = service.DescribeStyle(session.Engine, session.Fonts, a1);
            DocumentVersion back = DocumentSession.BuildRestored(session.HistoryOf(a1)!, onlyFont: true,
                new TextEdit(service, a1, now, a1.Text, false, new TextFormat { Family = "x", OriginalFont = true, Color = new PdfRgbColor(1, 0, 0) }));
            double off = Differs(onlyColor, back.Bytes, page);
            if (off < 1e-6) fontExact++;
            else { wrong++; Console.WriteLine($"MAL {name}: al volver a la fuente cambia un {off:P3}"); }
        }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { fontRefused++; Console.WriteLine($"   {name}: fuente, {e.Message}"); }
    }

    // Otros cambios por medio, en el mismo texto y en otros.
    if (!Edit(session, a1, a1.Text, new TextFormat { Size = a.FontSize * 0.8, Color = new PdfRgbColor(0, 0.4, 0) })) return;
    bool other = At(session, page, c.Bounds, c.Text) is { } c1 && Edit(session, c1, c1.Text, serif with { Underline = true });
    int rotation = session.Render.GetGeometry(page).Rotation;
    var box = new PdfContentBounds(40, 40, 120, 80);
    var spec = new OverlaySpec { Kind = OverlayKind.Rectangle, Color = "#C00000", Stroke = 2 };
    byte[] Draw(byte[] b) => overlays.Add(b, 0, rotation, box, spec, null, "prueba");
    session.Push(Draw(session.Bytes), new OtherChange(Draw));
    OverlayItem item = OverlayService.Read(session.Engine).Last(i => i.PageIndex == 0 && i.Spec?.Kind == OverlayKind.Rectangle);
    var to = new PdfContentBounds(60, 60, 140, 100);
    byte[] Shift(byte[] b) => overlays.Move(b, item, rotation, to);
    session.Push(Shift(session.Bytes), new OtherChange(Shift));
    byte[] Blank(byte[] b) => PageOperations.InsertBlank(b, 0, 0);
    session.Push(Blank(session.Bytes), new OtherChange(Blank) { MovesPages = true });

    // Lo que tiene que quedar: lo mismo, sin haber tocado nunca el primer texto.
    byte[] expected = Original(session);
    if (other)
    {
        EditableBlock c0 = TextEditService.FindAgain(expected, c)!;
        expected = service.Apply(expected, c0, c0.Text, false, serif with { Underline = true }).Document;
    }
    expected = Blank(overlays.Add(expected, 0, rotation, to, spec, null, "prueba"));

    page = 1;
    if (At(session, page, a.Bounds, a.Text) is not { } last || session.HistoryOf(last) is not { } history)
    { wrong++; Console.WriteLine($"MAL {name}: pierde el rastro de «{Cut(a.Text)}» tras varios cambios"); return; }
    try
    {
        DocumentVersion restored = DocumentSession.BuildRestored(history);
        if (!session.Restore(history, restored)) throw new NotSupportedException("la versión ya no es la actual");
        double off = Differs(expected, session.Bytes, page);
        bool clean = history.OriginalText == a.Text && At(session, page, a.Bounds, a.Text) is { } back && session.HistoryOf(back) is null;
        if (off < 1e-6 && clean) exact++;
        else { wrong++; Console.WriteLine($"MAL {name}: difiere un {off:P3}{(clean ? "" : ", y el texto no figura como restaurado")}"); }
    }
    catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { refused++; Console.WriteLine($"   {name}: {e.Message}"); }
}

static string Cut(string text) => text.Length > 40 ? text[..40] + "…" : text;

byte[] Original(DocumentSession s)
{
    int back = 0;
    while (s.Undo()) back++;
    byte[] bytes = s.Bytes;
    while (back-- > 0) s.Redo();
    return bytes;
}
