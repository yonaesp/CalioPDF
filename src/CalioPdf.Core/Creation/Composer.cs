using System.Text;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Overlay;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Fonts;

namespace CalioPdf.Core.Creation;

/// <summary>Maqueta bloques en páginas y escribe el PDF: con la letra incrustada, marcadores de los títulos y etiquetas de accesibilidad.</summary>
public sealed class Composer(FontResolver fonts, Sheet sheet)
{
    /// <summary>Lo más pequeño que no se parte entre dos páginas: una línea, una fila o una imagen.</summary>
    private sealed record Slice(double Height, double Before, double After, bool Keep, Action<Ink, double, double> Draw) { public IReadOnlyList<Slice> Repeat { get; init; } = []; }

    /// <summary>Un nodo de la estructura del documento (lo que lee un lector de pantalla).</summary>
    private sealed class Node(PdfStructureType type, string? alt = null)
    {
        public PdfStructureType Type { get; } = type;
        public string? Alt { get; } = alt;
        public List<Node> Children { get; } = [];
        public List<(int Page, int Id)> Marks { get; } = [];
        public Node Add(PdfStructureType type, string? alt = null) { var n = new Node(type, alt); Children.Add(n); return n; }
        public bool Used => Marks.Count > 0 || Children.Any(c => c.Used);
    }

    private sealed class Ink(int page)
    {
        public PdfContentStreamBuilder Content { get; } = new();
        public int Page { get; } = page;
        public List<(double X, double Y, double W, double H, string Uri)> Links { get; } = [];
        private Node? _open;
        private bool _any;
        private int _next;

        /// <summary>Lo que se pinte a partir de aquí es de ese nodo; sin nodo, es adorno.</summary>
        public PdfContentStreamBuilder On(Node? node)
        {
            if (_any && ReferenceEquals(node, _open)) return Content;
            Close();
            if (node is null) Content.BeginArtifact();
            else { node.Marks.Add((Page, _next)); Content.BeginMarkedContent(node.Type, _next++); }
            (_open, _any) = (node, true);
            return Content;
        }

        public void Close() { if (_any) Content.EndMarkedContent(); (_open, _any) = (null, false); }
    }

    private sealed record Piece(string Text, TrueTypeFont Font, double Size, Run Run, double Width);

    private readonly Dictionary<(string, bool, bool), TrueTypeFont> _faces = [];
    private readonly Dictionary<(string, bool, bool, string), TrueTypeFont?> _others = [];
    private readonly Dictionary<(TrueTypeFont, int), (bool Has, double Wide)> _glyphs = [];
    private readonly List<(string Title, int Level, int Page, double Top)> _titles = [];
    private readonly Node _root = new(PdfStructureType.Document);
    private Node? _list;
    private int _nested;

    private readonly List<(int Page, PdfContentBounds Zone, int GoTo)> _jumps = [];
    /// <summary>Dónde han quedado las filas con <see cref="GridRow.GoTo"/>, tras componer.</summary>
    public IReadOnlyList<(int Page, PdfContentBounds Zone, int GoTo)> Jumps => _jumps;

    public double Body => sheet.Width - sheet.Left - sheet.Right;

    public byte[] Build(IReadOnlyList<Block> blocks, CancellationToken cancel = default)
    {
        var pages = new List<Ink> { new(0) };
        double floor = sheet.Bottom, y = sheet.Height - sheet.Top, room = y - floor;
        IReadOnlyList<Slice> repeat = [];
        double gap = 0;
        bool fresh = true;
        foreach (Block block in blocks)
        {
            cancel.ThrowIfCancellationRequested();
            if (block is NewPage) { if (!fresh || pages.Count == 1) Next(); continue; }
            List<Slice> slices = Slices(block, Body, _root, room);
            for (int i = 0; i < slices.Count; i++)
            {
                Slice s = slices[i];
                if ((i & 255) == 0) cancel.ThrowIfCancellationRequested();
                // Una cabecera que ocupa media página no se repite: no dejaría sitio a las filas.
                repeat = s.Repeat.Sum(r => r.Height) > (sheet.Height - sheet.Top - floor) / 3 ? [] : s.Repeat;
                double need = s.Height;
                for (int k = i; k < slices.Count - 1 && slices[k].Keep; k++) need += slices[k].After + slices[k + 1].Height;
                // Un título no se queda solo al pie: con él va, al menos, algo de lo que sigue.
                if (slices[^1].Keep && i == 0) need += sheet.Size * 4;
                double above = fresh ? 0 : Math.Max(gap, s.Before);
                if (!fresh && y - above - need < floor - 0.01) { Next(); above = 0; if (i > 0) foreach (Slice r in repeat) { r.Draw(pages[^1], sheet.Left, y); y -= r.Height; } }
                y -= above;
                s.Draw(pages[^1], sheet.Left, y);
                (y, gap, fresh) = (y - s.Height, s.After, false);
            }
        }
        if (pages.Count > 1 && fresh) pages.RemoveAt(pages.Count - 1);

        var builder = new PdfDocumentBuilder().SetMetadata(new PdfDocumentMetadata { Title = sheet.Title, Author = sheet.Author, Language = sheet.Language, Producer = Brand.Name, Creator = Brand.Name });
        for (int p = 0; p < pages.Count; p++)
        {
            Ink ink = pages[p];
            if (sheet.Head?.Invoke(p + 1, pages.Count) is { } head) Furniture(ink, head, sheet.Height - sheet.Top * 0.45, false);
            if (sheet.Foot?.Invoke(p + 1, pages.Count) is { } foot) Furniture(ink, foot, sheet.Bottom * 0.72, false);
            ink.Close();
            builder.AddPage(sheet.Width, sheet.Height, ink.Content);
        }
        foreach (Ink ink in pages)
            foreach (var l in ink.Links) builder.AddUriLink(ink.Page, l.X, l.Y, l.W, l.H, l.Uri, contents: l.Uri);
        var levels = new Stack<int>();
        foreach (var t in _titles)
        {
            while (levels.Count > 0 && levels.Peek() >= t.Level) levels.Pop();
            builder.AddBookmark(t.Title, t.Page, levels.Count, new PdfBookmarkOptions { Destination = PdfDestination.At(top: Math.Min(sheet.Height, t.Top + 6)) });
            levels.Push(t.Level);
        }
        if (_root.Used) Emit(_root, 0);
        return builder.Build();

        void Next() { pages.Add(new Ink(pages.Count)); (y, gap, fresh) = (sheet.Height - sheet.Top, 0, true); }

        void Emit(Node n, int level)
        {
            Limits.Deep();
            if (!n.Used) return;
            if (n.Children.Count == 0 && n.Marks.Count == 1) { builder.AddStructureElement(n.Type, n.Marks[0].Page, n.Marks[0].Id, level, n.Alt); return; }
            builder.AddStructureContainer(n.Type, level, n.Alt);
            foreach (var m in n.Marks) builder.AddStructureElement(PdfStructureType.Span, m.Page, m.Id, level + 1);
            foreach (Node c in n.Children) Emit(c, level + 1);
        }
    }

    /// <summary>Lo que mide de alto un bloque con ese ancho.</summary>
    public double Measure(Block block, double width) => Slices(block, width, new Node(PdfStructureType.Division), double.MaxValue).Sum(s => s.Height + s.After);

    private void Furniture(Ink ink, IReadOnlyList<Block> blocks, double y, bool tagged)
    {
        foreach (Block b in blocks)
            foreach (Slice s in Slices(b, Body, tagged ? _root : null, double.MaxValue)) { s.Draw(ink, sheet.Left, y); y -= s.Height + s.After; }
    }

    // El nodo nulo es un adorno: no entra en la estructura.
    private List<Slice> Slices(Block block, double width, Node? parent, double room)
    {
        Limits.Deep();
        if (block is not Words { Mark: not null }) _list = null;
        switch (block)
        {
            case Words w: return Text(w, width, parent);
            case Grid g:
                // Cada tabla de dentro es un nivel más al medir, al dibujar y al escribir el fichero.
                if (++_nested > 60) throw new NotSupportedException(T("lleva demasiadas tablas unas dentro de otras."));
                try { return Table(g, width, parent, room); }
                finally { _nested--; }
            case Picture p:
            {
                double k = Math.Min(1, Math.Min(width / p.Width, room / p.Height)), pw = p.Width * k, ph = p.Height * k;
                Node? node = parent?.Add(PdfStructureType.Figure, p.Alt);
                return [new Slice(ph, p.Before, p.After, false, (ink, x, y) => ink.On(node).DrawImage(p.Image, x + Shift(p.Align, width - pw), y - ph, pw, ph))];
            }
            case Drawing d:
            {
                Node? node = d.Alt is null ? null : parent?.Add(PdfStructureType.Figure, d.Alt);
                return [new Slice(d.Height, d.Before, d.After, false, (ink, x, y) =>
                {
                    PdfContentStreamBuilder c = ink.On(node).SaveState().Transform(1, 0, 0, 1, x + Shift(d.Align, width - d.Width), y - d.Height);
                    d.Draw(c);
                    c.RestoreState();
                })];
            }
            case Line l:
                return [new Slice(l.Width, l.Before, l.After, false, (ink, x, y) => Fill(ink.On(null), l.Color).Rectangle(x, y - l.Width, width, l.Width).Fill())];
            default: return [];
        }
    }

    private static double Shift(TextAlign align, double spare) => align switch { TextAlign.Center => spare / 2, TextAlign.Right => spare, _ => 0 };

    private static PdfContentStreamBuilder Fill(PdfContentStreamBuilder c, string color)
    {
        PdfRgbColor rgb = OverlayService.Rgb(color);
        return c.SetFillRgb(rgb.Red, rgb.Green, rgb.Blue);
    }

    // ---------- texto ----------

    private double SizeOf(Words w) => w.Size > 0 ? w.Size : w.Heading switch { 0 => sheet.Size, 1 => sheet.Size * 1.8, 2 => sheet.Size * 1.45, 3 => sheet.Size * 1.2, _ => sheet.Size * 1.05 };

    private List<Slice> Text(Words w, double width, Node? parent)
    {
        double size = SizeOf(w), pad = w.Fill is null ? 0 : 8, hang = w.Mark is null ? 0 : Math.Max(size * 1.35, Wide(w.Mark, size) + size * 0.4), bar = w.Bar is null ? 0 : 12;
        double left = w.Indent + pad + hang + bar, before = w.Before > 0 ? w.Before : w.Heading switch { 0 => 0, 1 => size * 0.7, _ => size * 0.8 };
        bool strong = w.Bold || w.Heading > 0;
        List<List<Piece>> lines = Break([.. w.Runs.Select(r => strong ? r with { Bold = true } : r)], size, Math.Max(size, width - left - pad));
        Node? node = null, label = null;
        if (parent is not null)
        {
            if (w.Mark is not null)
            {
                _list ??= parent.Add(PdfStructureType.List);
                Node item = _list.Add(PdfStructureType.ListItem);
                (label, node) = (item.Add(PdfStructureType.Label), item.Add(PdfStructureType.ListBody));
            }
            else node = parent.Add(w.Heading is > 0 and < 7 ? PdfStructureType.Heading1 + (w.Heading - 1) : PdfStructureType.Paragraph);
        }
        var slices = new List<Slice>();
        string title = string.Concat(w.Runs.Select(r => r.Text)).Trim();
        for (int i = 0; i < lines.Count; i++)
        {
            List<Piece> line = lines[i];
            bool first = i == 0, last = i == lines.Count - 1;
            double tall = line.Count == 0 ? size : Math.Max(size * 0.7, line.Max(p => p.Size)), extra = (first ? pad * 0.75 : 0), below = last ? pad * 0.75 : 0, high = tall * w.Leading + extra + below;
            slices.Add(new Slice(high, first ? before : 0, last ? w.After : 0, w.Keep || w.Heading > 0 || lines.Count > 3 && (first || i == lines.Count - 2), (ink, x, y) =>
            {
                if (w.Fill is { } fill) Fill(ink.On(null), fill).Rectangle(x + w.Indent, y - high - (last ? 0 : 0.3), width - w.Indent, high + (last ? 0 : 0.3)).Fill();
                if (w.Bar is { } color) Fill(ink.On(null), color).Rectangle(x + w.Indent, y - high - (last ? 0 : 0.3), 2.5, high + (last ? 0 : 0.3)).Fill();
                double ascent = line.Count == 0 ? 0.8 : line.Max(p => p.Font.Ascender / (double)p.Font.UnitsPerEm), descent = line.Count == 0 ? 0.2 : line.Max(p => -p.Font.Descender / (double)p.Font.UnitsPerEm);
                double at = y - extra - ((w.Leading - ascent - descent) / 2 + ascent) * tall;
                if (first && w.Heading > 0 && node is not null && title.Length > 0) _titles.Add((title, w.Heading, ink.Page, y));
                if (first && w.Mark is { } mark)
                {
                    double mx = x + left - size * 0.4 - Wide(mark, size);
                    foreach (Piece m in Pieces(new Run(mark), size)) { Show(ink, label, m, mx, at, w.Color); mx += m.Width; }
                }
                double px = x + left + Shift(w.Align, width - left - pad - line.Sum(p => p.Width));
                foreach (Piece p in line) { Show(ink, node, p, px, at, w.Color); px += p.Width; }
            }));
        }
        return slices;
    }

    private void Show(Ink ink, Node? node, Piece p, double x, double y, string? color)
    {
        if (p.Text.Trim().Length > 0)
        {
            Fill(ink.On(node), p.Run.Color ?? color ?? (p.Run.Link is null ? sheet.Color : "#1F5FBF")).BeginText().SetFont(p.Font, p.Size).MoveText(x, y).ShowUnicodeText(p.Text).EndText();
            if (p.Run.Underline || p.Run.Link is not null) ink.Content.Rectangle(x, y - p.Size * 0.14, p.Width, p.Size * 0.05).Fill();
            if (p.Run.Strike) ink.Content.Rectangle(x, y + p.Size * 0.24, p.Width, p.Size * 0.06).Fill();
        }
        if (p.Run.Link is { } link && Uri.TryCreate(link, UriKind.Absolute, out Uri? uri) && uri.Scheme is "http" or "https" or "mailto") ink.Links.Add((x, y - p.Size * 0.25, p.Width, p.Size * 1.15, uri.AbsoluteUri));
    }

    private double Wide(string text, double size) => Pieces(new Run(text), size).Sum(p => p.Width);

    /// <summary>Parte el texto en líneas que caben. Un «\n» salta de línea; una palabra más ancha que el hueco se parte.</summary>
    private List<List<Piece>> Break(IReadOnlyList<Run> runs, double size, double width)
    {
        var lines = new List<List<Piece>> { new() };
        double used = 0;
        foreach (Run run in runs)
        {
            string[] rows = run.Text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\t", "    ").Split('\n');
            for (int n = 0; n < rows.Length; n++)
            {
                if (n > 0) NewLine();
                foreach (string word in Split(rows[n]))
                {
                    List<Piece> pieces = [.. Pieces(run with { Text = word }, size)];
                    double all = pieces.Sum(p => p.Width), bare = all - (word.EndsWith(' ') && pieces.Count > 0 ? Wide(pieces[^1], word.Length - word.TrimEnd(' ').Length) : 0);
                    if (used > 0 && used + bare > width + 0.01 && !(run.Mono && word.Trim().Length == 0)) NewLine();
                    if (used == 0 && lines.Count > 1 && !run.Mono && word.Trim().Length == 0 && n == 0) continue;
                    if (bare > width) foreach (Piece p in pieces) Letters(p);
                    else { lines[^1].AddRange(pieces); used += all; }
                }
            }
        }
        return [.. lines.Select(Join)];

        void NewLine() { lines.Add([]); used = 0; }

        void Letters(Piece p)
        {
            var part = new StringBuilder();
            double w = 0;
            foreach (Rune r in p.Text.EnumerateRunes())
            {
                double one = Glyph(p.Font, r.Value).Wide * p.Size;
                if (used + w + one > width && used + w > 0) { Flush(); NewLine(); }
                part.Append(r); w += one;
            }
            Flush();
            void Flush() { if (part.Length > 0) { lines[^1].Add(p with { Text = part.ToString(), Width = w }); used += w; part.Clear(); w = 0; } }
        }
    }

    private double Wide(Piece last, int spaces) => last.Text.EndsWith(' ') ? Glyph(last.Font, ' ').Wide * last.Size * spaces : 0;

    /// <summary>Los trozos seguidos con el mismo formato, en uno; sin los espacios del final de la línea.</summary>
    private List<Piece> Join(List<Piece> line)
    {
        var joined = new List<Piece>();
        foreach (Piece p in line)
            if (joined.Count > 0 && ReferenceEquals(joined[^1].Font, p.Font) && joined[^1].Size == p.Size && joined[^1].Run with { Text = "" } == p.Run with { Text = "" })
                joined[^1] = joined[^1] with { Text = joined[^1].Text + p.Text, Width = joined[^1].Width + p.Width };
            else joined.Add(p);
        if (joined.Count > 0 && joined[^1] is { Text: var t } end && t.EndsWith(' '))
        {
            string kept = t.TrimEnd(' ');
            joined[^1] = end with { Text = kept, Width = end.Width - Wide(end, t.Length - kept.Length) };
        }
        return joined;
    }

    /// <summary>Palabras, cada una con sus espacios detrás; un guion o una barra también dejan partir.</summary>
    private static IEnumerable<string> Split(string text)
    {
        int from = 0;
        for (int i = 1; i <= text.Length; i++)
            if (i == text.Length || text[i - 1] == ' ' && text[i] != ' ' || text[i - 1] is '-' or '/' && char.IsLetter(text[i]) && i - from > 3) { yield return text[from..i]; from = i; }
    }

    // ---------- letra ----------

    /// <summary>Un trozo con la letra que lo puede escribir: si a la elegida le falta un signo, ese signo va con otra.</summary>
    private IEnumerable<Piece> Pieces(Run run, double size)
    {
        double s = size * run.Scale * (run.Mono ? 0.92 : 1);
        TrueTypeFont main = Face(run);
        var part = new StringBuilder();
        TrueTypeFont now = main;
        double wide = 0;
        foreach (Rune raw in run.Text.EnumerateRunes())
        {
            Rune r = raw;
            if (Rune.IsControl(r) || r.Value is 0xFEFF or 0x200B or 0x00AD || r.Value is >= 0xFE00 and <= 0xFE0F) continue;
            TrueTypeFont font = Rune.IsWhiteSpace(r) && part.Length > 0 ? now : main;
            if (Rune.IsWhiteSpace(r)) r = new Rune(' ');
            else if (!Glyph(main, r.Value).Has && Symbol(r.Value) is { } plain && Glyph(main, plain).Has) (font, r) = (main, new Rune(plain));
            else if (!Glyph(main, r.Value).Has) { if (Other(run, r.ToString()) is { } other) font = other; else (font, r) = (main, new Rune('?')); }
            if (!ReferenceEquals(font, now) && part.Length > 0) { yield return new Piece(part.ToString(), now, s, run, wide); part.Clear(); wide = 0; }
            now = font;
            part.Append(r);
            wide += Glyph(font, r.Value).Wide * s;
        }
        if (part.Length > 0) yield return new Piece(part.ToString(), now, s, run, wide);
    }

    private (bool Has, double Wide) Glyph(TrueTypeFont font, int code)
    {
        if (_glyphs.TryGetValue((font, code), out var known)) return known;
        ushort glyph = font.GetGlyphId(code);
        return _glyphs[(font, code)] = (glyph != 0 && (code == ' ' || GlyphOutlines.HasOutline(font, glyph) != false), font.GetAdvanceWidth(glyph) / (double)font.UnitsPerEm);
    }

    private TrueTypeFont Face(Run run)
    {
        string family = run.Mono ? sheet.Mono : sheet.Family;
        if (_faces.TryGetValue((family, run.Bold, run.Italic), out TrueTypeFont? known)) return known;
        return _faces[(family, run.Bold, run.Italic)] = (fonts.Find(family, run.Bold, run.Italic, "aeiou1") ?? fonts.Resolve(new FontRequest(family, run.Bold, run.Italic, "aeiou1"), null)
            ?? throw new NotSupportedException(T("no hay ninguna fuente que pueda escribir este texto."))).Font;
    }

    private static readonly string[] Spare = ["Segoe UI Symbol", "Segoe UI", "Segoe UI Emoji", "Arial", "Microsoft YaHei", "MS Gothic", "Yu Gothic", "Malgun Gothic", "Nirmala UI", "DejaVu Sans", "Liberation Sans"];

    private TrueTypeFont? Other(Run run, string sign)
    {
        if (_others.TryGetValue((sheet.Family, run.Bold, run.Italic, sign), out TrueTypeFont? known)) return known;
        TrueTypeFont? found = Spare.Select(f => fonts.Find(f, run.Bold, run.Italic, sign)?.Font).FirstOrDefault(f => f is not null)
            ?? fonts.Resolve(new FontRequest(sheet.Family, run.Bold, run.Italic, sign), null)?.Font;
        return _others[(sheet.Family, run.Bold, run.Italic, sign)] = found;
    }

    // ---------- tablas ----------

    private List<Slice> Table(Grid g, double width, Node? parent, double room)
    {
        int columns = g.Rows.Count == 0 ? 0 : g.Rows.Max(r => r.Cells.Sum(c => c.Span));
        if (columns == 0) return [];
        double[] wide = Widths(g, columns, width);
        // Una tabla sin rayas es solo una forma de colocar: no se cuenta como tabla a quien la oye leer.
        bool real = g.Lines is not null;
        Node? table = real ? parent?.Add(PdfStructureType.Table) : parent;
        var slices = new List<Slice>();
        for (int r = 0; r < g.Rows.Count; r++)
        {
            GridRow row = g.Rows[r];
            bool head = r < g.Header, last = r == g.Rows.Count - 1, first = r == 0;
            Node? line = real ? table?.Add(PdfStructureType.TableRow) : table;
            var cells = new List<(double X, double W, GridCell Cell, List<Slice> Slices)>();
            double x = 0;
            int at = 0;
            foreach (GridCell cell in row.Cells)
            {
                double w = wide.Skip(at).Take(cell.Span).Sum();
                Node? node = real ? line?.Add(head ? PdfStructureType.TableHeaderCell : PdfStructureType.TableDataCell) : line;
                _list = null;
                cells.Add((x, w, cell, [.. cell.Blocks.SelectMany(b => Slices(head && b is Words t ? t with { Bold = true } : b, Math.Max(4, w - 2 * g.Pad), node, room - 2 * g.Pad))]));
                _list = null;
                (x, at) = (x + w, at + cell.Span);
            }
            // Una fila más alta que la página se reparte entre varias.
            List<List<(double X, double W, GridCell Cell, List<Slice> Slices)>> parts = [];
            while (parts.Count == 0 || cells.Any(c => c.Slices.Count > 0))
            {
                var part = new List<(double, double, GridCell, List<Slice>)>();
                for (int c = 0; c < cells.Count; c++)
                {
                    double h = 0;
                    int n = 0;
                    while (n < cells[c].Slices.Count && (n == 0 || h + cells[c].Slices[n].Height <= room - 2 * g.Pad)) { h += High(cells[c].Slices[n], n == 0); n++; }
                    part.Add((cells[c].X, cells[c].W, cells[c].Cell, cells[c].Slices[..n]));
                    cells[c] = cells[c] with { Slices = cells[c].Slices[n..] };
                }
                parts.Add(part);
            }
            for (int k = 0; k < parts.Count; k++)
            {
                var part = parts[k];
                double tall = part.Max(c => c.Slices.Select((s, i) => High(s, i == 0)).Sum()) + 2 * g.Pad;
                bool end = last && k == parts.Count - 1;
                slices.Add(new Slice(tall, first && k == 0 ? g.Before : 0, end ? g.After : 0, head, (ink, left, y) =>
                {
                    if (row.GoTo is { } to) _jumps.Add((ink.Page, new(left, y - tall, left + width, y), to));
                    foreach (var c in part)
                        if ((c.Cell.Fill ?? row.Fill) is { } fill) Fill(ink.On(null), fill).Rectangle(left + c.X, y - tall, c.W, tall).Fill();
                    if (g.Lines is { } color)
                    {
                        Fill(ink.On(null), color);
                        ink.Content.Rectangle(left, y - tall - 0.25, width, 0.5).Rectangle(left, y - 0.25, width, 0.5);
                        if (!g.Open) { ink.Content.Rectangle(left - 0.25, y - tall, 0.5, tall); foreach (var c in part) ink.Content.Rectangle(left + c.X + c.W - 0.25, y - tall, 0.5, tall); }
                        ink.Content.Fill();
                    }
                    foreach (var c in part)
                    {
                        double cy = y - g.Pad;
                        for (int i = 0; i < c.Slices.Count; i++) { if (i > 0) cy -= c.Slices[i].Before; c.Slices[i].Draw(ink, left + c.X + g.Pad, cy); cy -= c.Slices[i].Height + c.Slices[i].After; }
                    }
                }) { Repeat = head ? [] : [.. slices.Take(g.Header)] });
            }
        }
        // La cabecera repetida es un adorno: ya se ha leído una vez.
        if (g.Header > 0 && parent is not null && slices.Count > g.Header)
        {
            List<Slice> again = Table(g with { Rows = [.. g.Rows.Take(g.Header)], Widths = wide }, width, null, room);
            for (int i = g.Header; i < slices.Count; i++) slices[i] = slices[i] with { Repeat = again };
        }
        return slices;

        static double High(Slice s, bool first) => s.Height + s.After + (first ? 0 : s.Before);
    }

    /// <summary>El ancho de cada columna: lo que pide su texto; si no cabe todo, ceden las más anchas, nunca por debajo de su palabra más larga.</summary>
    private double[] Widths(Grid g, int columns, double width)
    {
        if (g.Widths is { } given) { double sum = given.Sum(); return [.. given.Select(w => w * width / sum)]; }
        double[] least = new double[columns], best = new double[columns];
        foreach (GridRow row in g.Rows.Take(400))
        {
            int at = 0;
            foreach (GridCell cell in row.Cells)
            {
                if (cell.Span == 1)
                    foreach (Block b in cell.Blocks)
                    {
                        double extra = 2 * g.Pad + 0.5;
                        if (b is Picture p) best[at] = Math.Max(best[at], p.Width + extra);
                        if (b is not Words w) continue;
                        double size = SizeOf(w);
                        foreach (Run run in w.Runs)
                            foreach (string word in run.Text.Split([' ', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)) least[at] = Math.Max(least[at], Wide(word, size) * 1.08 + extra);
                        best[at] = Math.Max(best[at], string.Concat(w.Runs.Select(r => r.Text)).Split('\n').Max(l => Wide(l, size)) * 1.08 + extra);
                    }
                at += cell.Span;
            }
        }
        for (int i = 0; i < columns; i++) { least[i] = Math.Min(Math.Max(least[i], 14), width / columns * 1.6); best[i] = Math.Max(best[i], least[i]); }
        if (best.Sum() <= width) { double spare = (width - best.Sum()) / best.Sum(); return [.. best.Select(b => b * (1 + spare))]; }
        if (least.Sum() >= width) return [.. least.Select(l => l * width / least.Sum())];
        double give = (width - least.Sum()) / (best.Sum() - least.Sum());
        return [.. least.Select((l, i) => l + (best[i] - l) * give)];
    }

    /// <summary>Las viñetas de Symbol y Wingdings llegan con el código propio de esa letra (U+F0B7), que las demás no tienen: se ponen con su signo normal.</summary>
    private static int? Symbol(int code) => code switch
    {
        0xF0B7 or 0xF06C or 0xF09F or 0xF0A7 or 0xF06E => '•',
        0xF0A8 or 0xF06F or 0xF071 or 0xF072 => '◦',
        0xF0FC or 0xF0FE => '✓',
        0xF0FB or 0xF0FD => '✗',
        0xF0D8 or 0xF0D2 or 0xF076 => '›',
        0xF0E0 or 0xF0E8 or 0xF0AE => '→',
        0xF02D or 0xF0BE => '–',
        >= 0xF020 and <= 0xF0FF => '•',
        _ => null,
    };
}
