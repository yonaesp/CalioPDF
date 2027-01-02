// Fidelidad: cambia dos letras de sitio en textos de cada PDF (mismas letras, mismo ancho) y comprueba que la palabra conserva su letra,
// su tamaño y su ancho, y que ninguna otra se mueve ni cambia de letra. En las líneas con más de una letra («Fecha:» en negrita y su
// valor en normal) alarga además la primera palabra: lo de detrás se corre, pero cada tramo tiene que seguir con la suya.
// Con FIDELIDAD_FRASES=1 hace otra pasada: quita la segunda palabra, quita la primera y pasa la primera al final. No puede perderse ninguna letra.
// Con FIDELIDAD_CRECE=1, los textos crecen: la letra un 50 % mayor y dos palabras más al final. Dice cuántos se aceptan y cuántos se parten; no puede perderse ni una letra.
// Uso: Fidelidad <carpeta> [parte] [de cuántas]. Sale con 1 si algo queda mal. FIDELIDAD_DETALLE=1 enseña los textos.
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using KillerPdf.Engine.Documents;

int part = args.Length > 1 ? int.Parse(args[1]) : 0, parts = args.Length > 2 ? int.Parse(args[2]) : 1;
bool detail = Environment.GetEnvironmentVariable("FIDELIDAD_DETALLE") == "1";
var service = new TextEditService(new FontResolver(SystemFontIndex.Build()));
var count = new SortedDictionary<string, int>();
int bad = 0;
void Add(string what) => count[what] = count.GetValueOrDefault(what) + 1;
var files = Directory.EnumerateFiles(args[0], "*.pdf").Order().Where((_, i) => i % parts == part).ToList();
foreach (string file in files)
{
    string name = Path.GetFileName(file);
    try
    {
        using DocumentSession session = DocumentSession.Open(file);
        if (!session.CanModify) { Add("protegido"); continue; }
        if (Environment.GetEnvironmentVariable("FIDELIDAD_SOLO") is { Length: > 0 } only && !only.Split(',').Any(name.StartsWith)) continue;
        for (int page = 0; page < Math.Min(2, session.PageCount); page++)
            if (Environment.GetEnvironmentVariable("FIDELIDAD_CRECE") == "1") Grow(session, page, name); else if (Environment.GetEnvironmentVariable("FIDELIDAD_FRASES") == "1") Phrases(session, page, name); else Page(session, page, name);
    }
    catch (Exception e) when (e is not OutOfMemoryException) { Add("no se abre"); Console.WriteLine($"-- {name}: {e.GetType().Name} {e.Message}"); if (detail) Console.WriteLine(string.Join("\n", (e.StackTrace ?? "").Split('\n').Take(3)));
        if (detail)
            for (int page = 0; page < 2; page++)
                try { Console.WriteLine($"   bloques p{page + 1}: {TextEditService.GetBlocks(TextEditService.OpenDocument(File.ReadAllBytes(file)), page).Count}"); }
                catch (Exception x) { Console.WriteLine($"   bloques p{page + 1}: {x.GetType().Name} {x.Message}"); }
        if (detail)
            try { Console.WriteLine($"   con recuperación: {TextEditService.GetBlocks(PdfDocument.OpenWithCompatibilityRecovery(File.ReadAllBytes(file)), 0).Count}"); }
            catch (Exception x) { Console.WriteLine($"   con recuperación: {x.GetType().Name} {x.Message}"); }
    }
}
Console.WriteLine($"== {files.Count} PDF · " + string.Join(" · ", count.Select(c => $"{c.Key}: {c.Value}")));
return bad > 0 ? 1 : 0;

static string Font(PdfExtractedWord w) => w.Letters[0].FontName is { Length: > 7 } n && n[6] == '+' ? n[7..] : w.Letters[0].FontName;
static bool Mixed(TextRow row) => row.Words.Any(w => w.Font != row.Words[0].Font || Math.Abs(w.Size - row.Words[0].Size) > 0.02 * w.Size);

void Page(DocumentSession session, int page, string name)
{
    var blocks = session.GetBlocks(page).Where(b => b.Rows[0].Words.Count > 0 && Swapped(b.Rows[0].Words[0].Text) is not null).ToList();
    if (blocks.Count == 0) return;
    var mixed = blocks.Where(b => Mixed(b.Rows[0])).Take(5).ToList();
    var some = blocks.Where((_, i) => i % Math.Max(1, blocks.Count / 8) == 0).Take(8).Union(mixed).ToList();
    List<PdfExtractedWord> before = Words(session.Bytes, page);
    foreach (EditableBlock block in some)
    {
        WordBox first = block.Rows[0].Words[0];
        Try(session.Bytes, page, name, block, before, first, Swapped(first.Text)!, longer: false);
        if (mixed.Contains(block)) Try(session.Bytes, page, name, block, before, first, first.Text.Insert(1, first.Text[..1]), longer: true);
    }
}

void Phrases(DocumentSession session, int page, string name)
{
    var blocks = session.GetBlocks(page).Where(b => b.Rows[0].Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 3 && b.Rows[0].Text.Length >= 10).ToList();
    var some = blocks.Where(b => Mixed(b.Rows[0])).Take(5).Union(blocks.Where((_, i) => i % Math.Max(1, blocks.Count / 5) == 0).Take(5)).ToList();
    static string Letters(string of) => string.Concat(of.Normalize(System.Text.NormalizationForm.FormKD).Where(char.IsLetterOrDigit).Order());
    string PageLetters(byte[] bytes) => Letters(string.Concat(new PdfPageContentReader(TextEditService.OpenDocument(bytes)).Read(page).Letters.Select(l => l.Value)));
    string before = PageLetters(session.Bytes);
    foreach (EditableBlock whole in some)
    {
        // La línea sola, aunque esté en un párrafo: así no se reparte el texto en otras líneas.
        TextRow row = whole.Rows[0];
        var block = new EditableBlock(page, row.Bounds, [row], null) { Over = whole.Over };
        string[] w = row.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var (kind, text, gone) in new[] { ("quitar la 2.ª", string.Join(' ', w.Where((_, i) => i != 1)), w[1]), ("quitar la 1.ª", string.Join(' ', w.Skip(1)), w[0]), ("1.ª al final", string.Join(' ', w.Skip(1).Append(w[0])), "") })
        {
            EditOutcome done;
            try { done = service.Apply(session.Bytes, block, text); }
            catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { Add($"{kind} rechazado"); if (detail) Console.WriteLine($"   rechazo {name} p{page + 1} {kind} «{row.Text}»: {e.Message}"); continue; }
            string after = PageLetters(done.Document);
            int missing = before.Length - Letters(gone).Length - after.Length;
            var rows = TextEditService.GetBlocks(TextEditService.OpenDocument(done.Document), page).SelectMany(b => b.Rows).Select(r => string.Join(' ', r.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries))).ToList();
            string fault = missing > 0 ? $"SE PIERDEN {missing} letras" : rows.Contains(text) ? "" : rows.Any(r => Letters(r) == Letters(text)) ? "otro orden o espacios" : "otro recuadro";
            Add(fault.Length == 0 ? $"{kind} bien" : missing > 0 ? $"{kind} PIERDE" : $"{kind} regular ({fault})");
            if (missing > 0) bad++;
            if (fault.Length > 0 && (detail || missing > 0)) Console.WriteLine($"{(missing > 0 ? "MAL" : "   regular")} {kind} {name} p{page + 1}: {fault} · quería «{text}» · hay «{rows.MaxBy(r => r.Zip(text).TakeWhile(c => c.First == c.Second).Count())}»");
        }
    }
}

void Grow(DocumentSession session, int page, string name)
{
    static string Letters(string of) => string.Concat(of.Normalize(System.Text.NormalizationForm.FormKD).Where(char.IsLetterOrDigit).Order());
    string PageLetters(byte[] bytes) => Letters(string.Concat(new PdfPageContentReader(TextEditService.OpenDocument(bytes)).Read(page).Letters.Select(l => l.Value)));
    var blocks = session.GetBlocks(page).Where(b => b.Rows.Count == 1 && b.Rows[0].Text.Count(char.IsLetter) >= 5).ToList();
    var some = blocks.Where((_, i) => i % Math.Max(1, blocks.Count / 6) == 0).Take(6).ToList();
    if (some.Count == 0) return;
    string before = PageLetters(session.Bytes);
    foreach (EditableBlock block in some)
    {
        string more = block.Text + " " + string.Join(' ', block.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2));
        foreach (var (what, text, format) in new[] { ("letra mayor", block.Text, new TextFormat { Size = Math.Round(block.FontSize * 1.5, 1) }), ("dos palabras más", more, TextFormat.None) })
        {
            EditOutcome done;
            // Si a la derecha no hay sitio, que se rechace o salte de línea es lo suyo: se cuenta aparte.
            double size = format.Size ?? block.FontSize, wide = (block.Bounds.Right - block.Bounds.Left) * size / block.FontSize * text.Length / block.Text.Length;
            PdfPageContent seen = new PdfPageContentReader(TextEditService.OpenDocument(session.Bytes)).Read(page);
            double free = Math.Min(TextEditService.FreeRight(session.Bytes, page, block.Rows[0], size), seen.Words.Where(w => w.BoundingBox.Left >= block.Bounds.Right - 0.5 && w.BoundingBox.Top > block.Bounds.Bottom + 1 && w.BoundingBox.Bottom < block.Bounds.Top - 1).Select(w => w.BoundingBox.Left - 2).DefaultIfEmpty(1e6).Min());
            string kind = (block.Bounds.Left + wide <= free ? "con sitio, " : "sin sitio, ") + what;
            try { done = service.Apply(session.Bytes, block, text, format: format); }
            catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { Add($"{kind}: rechazado"); Add($"   {kind} · {e.Message[..Math.Min(70, e.Message.Length)]}"); if (detail) Console.WriteLine($"   rechazo {name} p{page + 1} {kind} «{block.Text}»: {e.Message}"); continue; }
            string after = PageLetters(done.Document), want = Letters(before + (text.Length > block.Text.Length ? text[block.Text.Length..] : ""));
            bool lost = after.Length < want.Length;
            bool whole = TextEditService.GetBlocks(TextEditService.OpenDocument(done.Document), page).SelectMany(b => b.Rows).Any(r => Letters(r.Text) == Letters(text));
            Add($"{kind}: {(lost ? "PIERDE" : whole ? "bien" : "partido o junto a otro")}");
            if (lost) bad++;
            if (lost || !whole && detail) Console.WriteLine($"{(lost ? "MAL" : "   partido")} {kind} {name} p{page + 1} «{text}»: {want.Length - after.Length} letras menos");
        }
    }
}

static List<PdfExtractedWord> Words(byte[] bytes, int page) =>
    [.. new PdfPageContentReader(TextEditService.OpenDocument(bytes)).Read(page).Words.Where(w => w.Text.Trim().Length > 0 && w.Letters.Count > 0)];

static string? Swapped(string w)
{
    for (int i = w.Length - 2; i >= 0; i--)
        if (w[i] != w[i + 1] && char.IsLetterOrDigit(w[i]) && char.IsLetterOrDigit(w[i + 1])) return w[..i] + w[i + 1] + w[i] + w[(i + 2)..];
    return null;
}

void Try(byte[] source, int page, string name, EditableBlock block, List<PdfExtractedWord> before, WordBox word, string neu, bool longer)
{
    string kind = longer ? "alargar" : "cambiar", text = neu + block.Text[word.Text.Length..];
    EditOutcome done;
    try { done = service.Apply(source, block, text); }
    catch (Exception e) when (TextEditService.IsEngineRefusal(e))
    {
        Add($"{kind} rechazado");
        if (detail) Console.WriteLine($"   rechazo {name} p{page + 1} «{word.Text}»: {e.Message}");
        return;
    }
    if (Environment.GetEnvironmentVariable("FIDELIDAD_VOLCAR") is { Length: > 0 } dump) File.WriteAllBytes(Path.Combine(dump, $"{count.Values.Sum()}-{name}"), done.Document);
    List<PdfExtractedWord> after = Words(done.Document, page);
    var faults = new List<string>();
    bool Same(PdfContentBounds a, PdfContentBounds b, double margin) => Math.Abs(a.Left - b.Left) <= margin && Math.Abs(a.Bottom - b.Bottom) <= margin;
    PdfExtractedWord? old = before.FirstOrDefault(w => w.Text.Trim() == word.Text && Same(w.BoundingBox, word.Bounds, 0.1));
    PdfExtractedWord? now = after.Where(w => w.Text.Trim() == neu && Math.Abs(w.BoundingBox.Bottom - word.Bounds.Bottom) < 3).MinBy(w => Math.Abs(w.BoundingBox.Left - word.Bounds.Left));
    if (old is null) return;
    if (now is null)
    {
        faults.Add("no se encuentra lo escrito");
        if (detail)
            foreach (byte[] doc in new[] { source, done.Document })
                Console.WriteLine("   letras: " + string.Join(" ", new PdfPageContentReader(TextEditService.OpenDocument(doc)).Read(page).Letters
                    .Where(l => Math.Abs(l.StartBaseLine.Y - old.Letters[0].StartBaseLine.Y) < 1 && l.StartBaseLine.X > word.Bounds.Left - 3 && l.StartBaseLine.X < word.Bounds.Right + 30)
                    .Select(l => $"{(l.Value == " " ? "␣" : l.Value)}{l.StartBaseLine.X:0.0}-{l.EndBaseLine.X:0.0}")));
    }
    if (now is not null)
    {
        if (Font(now) != Font(old)) faults.Add($"letra {Font(old)} → {Font(now)} ({done.Match})");
        if (Math.Abs(now.Letters[0].PointSize - old.Letters[0].PointSize) > 0.05) faults.Add($"tamaño {old.Letters[0].PointSize:0.##} → {now.Letters[0].PointSize:0.##}");
        double was = old.Letters[^1].EndBaseLine.X - old.Letters[0].StartBaseLine.X, wide = now.Letters[^1].EndBaseLine.X - now.Letters[0].StartBaseLine.X;
        if (!longer && Math.Abs(wide - was) > Math.Max(0.35, was * 0.015)) faults.Add($"ancho {was:0.0} → {wide:0.0}");
        double moved = now.Letters[0].StartBaseLine.X - old.Letters[0].StartBaseLine.X;
        if (Math.Abs(moved) > 0.5) faults.Add($"empieza {moved:+0.0;-0.0} pt");
    }
    // Lo demás: en su sitio y con su letra. Al alargar, lo de la misma línea se corre.
    var pool = after.Where(w => !ReferenceEquals(w, now)).ToList();
    int movedCount = 0, fontCount = 0, lost = 0; double most = 0;
    string sample = "";
    foreach (PdfExtractedWord w in before)
    {
        if (ReferenceEquals(w, old)) continue;
        bool line = Math.Abs(w.BoundingBox.Bottom - word.Bounds.Bottom) < word.Size * 0.6 && w.BoundingBox.Left >= word.Bounds.Right - 1 && w.BoundingBox.Right <= block.Bounds.Right + 1;
        PdfExtractedWord? twin = pool.Where(p => p.Text == w.Text && Math.Abs(p.BoundingBox.Bottom - w.BoundingBox.Bottom) < 2).MinBy(p => Math.Abs(p.BoundingBox.Left - w.BoundingBox.Left)); // cada palabra se compara con la suya: mismo texto, mismo margen
        if (twin is null || Math.Abs(twin.BoundingBox.Left - w.BoundingBox.Left) > 60) 
        {
            lost++;
            sample = $"{w.Text} [{w.BoundingBox.Left:0.0}-{w.BoundingBox.Right:0.0}] → " + string.Join(" | ", after.Where(p => Math.Abs(p.BoundingBox.Bottom - w.BoundingBox.Bottom) < 3
                && p.BoundingBox.Right > w.BoundingBox.Left - 40 && p.BoundingBox.Left < w.BoundingBox.Right + 40).Select(p => $"{p.Text} [{p.BoundingBox.Left:0.0}-{p.BoundingBox.Right:0.0}]"));
            continue;
        }
        double by = Math.Abs(twin.BoundingBox.Left - w.BoundingBox.Left);
        if (by > 0.5 && !(longer && line)) { movedCount++; if (by > most) { most = by; sample = w.Text; } }
        if (Font(twin) != Font(w)) { fontCount++; sample = $"{w.Text}: {Font(w)} → {Font(twin)} en {twin.BoundingBox.Left:0.0} (antes {w.BoundingBox.Left:0.0})"; }
        pool.Remove(twin);
    }
    if (lost > 0) faults.Add($"{lost} palabras perdidas");
    if (movedCount > 0) faults.Add($"{movedCount} movidas, hasta {most:0.0} pt");
    if (fontCount > 0) faults.Add($"{fontCount} con otra letra");
    // Volver a pulsar el texto tiene que abrir el mismo recuadro, con el texto nuevo.
    var again = TextEditService.GetBlocks(TextEditService.OpenDocument(done.Document), page);
    if (!again.Any(o => o.Text == text))
    {
        EditableBlock? near = again.Where(o => o.Bounds.Bottom < word.Bounds.Top && o.Bounds.Top > word.Bounds.Bottom).MinBy(o => Math.Abs(o.Bounds.Left - block.Bounds.Left));
        string Flat(string t) => string.Concat(t.Where(c => !char.IsWhiteSpace(c)));
        faults.Add(near is not null && Flat(near.Text) == Flat(text) ? "otros espacios" : "otro recuadro");
        if (detail) sample += $" ¦ quería «{text.Split('\n')[0]}», queda «{near?.Text.Split('\n')[0]}»";
    }
    if (faults.Count == 0) { Add($"{kind} bien"); return; }
    Add($"{kind} MAL"); bad++;
    Console.WriteLine($"MAL {kind} {name} p{page + 1} {(block.Paragraph is null ? "línea" : "párrafo")} {Font(old)} {old.Letters[0].PointSize:0.#}: {string.Join(" · ", faults)}" + (detail ? $" · «{word.Text}» … «{sample}»" : ""));
}
