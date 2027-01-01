using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;

namespace CalioPdf.Core.Compare;

public enum ChangeKind { Added, Removed, Replaced, Look }

/// <summary>Un cambio entre dos versiones: dónde está en cada una (en el espacio de usuario de su página) y qué decía.</summary>
public sealed record Change(ChangeKind Kind, string Before, string After)
{
    public IReadOnlyList<(int Page, PdfContentBounds Box)> Old { get; init; } = [];
    public IReadOnlyList<(int Page, PdfContentBounds Box)> New { get; init; } = [];
    /// <summary>Lo quitado no está en la versión nueva: aquí va el sitio donde estaría.</summary>
    public (int Page, double X, double Y)? At { get; init; }
}

/// <summary>Las páginas que se enseñan juntas: la antigua y la nueva; null si en esa versión no está.</summary>
public sealed record PagePair(int? Old, int? New);

public sealed record Comparison(IReadOnlyList<PagePair> Pages, IReadOnlyList<Change> Changes, bool OldHasText, bool NewHasText)
{
    /// <summary>Páginas de la versión nueva que han cambiado tanto de medidas que su aspecto no se ha podido comparar.</summary>
    public IReadOnlyList<int> NotLooked { get; init; } = [];
    /// <summary>Hojas enteras corridas, o a otro tamaño: se han comparado ya encajadas. Página de la versión nueva y cuántos milímetros; null si lo que cambia es el tamaño.</summary>
    public IReadOnlyList<(int Page, double? Millimetres)> Shifted { get; init; } = [];
}

/// <summary>Compara dos PDF: el texto, palabra a palabra y de corrido (lo que pasa a la página siguiente no cuenta como cambio), y el aspecto de lo que no es texto.</summary>
public static class DocumentComparer
{
    /// <param name="Box">En el espacio de usuario de la página.</param>
    /// <param name="Seen">Como se ve, con la página ya derecha: «a la derecha» y «encima» solo valen ahí.</param>
    private sealed record Token(string Text, string Key, int Page, PdfContentBounds Box, PdfContentBounds Seen);

    /// <param name="oldBytes">El fichero de <paramref name="old"/>: con él, una hoja que esté corrida entera se encaja antes de comparar su aspecto.</param>
    public static Comparison Compare(PdfiumDocument old, PdfiumDocument now, bool ignoreCase, bool look, CancellationToken cancel, Action<string>? progress = null, byte[]? oldBytes = null)
    {
        progress?.Invoke(T("Leyendo los dos documentos"));
        List<Token> a = Tokens(old, ignoreCase, cancel), b = Tokens(now, ignoreCase, cancel);
        progress?.Invoke(T("Comparando el texto"));
        int[] match = Match(a, b, cancel);
        List<PagePair> pairs = Pair(a, b, match, old, now, cancel);
        List<Change> changes = Changes(a, b, match);
        var skipped = new List<int>();
        var shifted = new List<(int, double?)>();
        if (look)
        {
            // Dónde está el texto que ha cambiado: ahí el aspecto no añade nada.
            ILookup<int, PdfContentBounds> gone = changes.SelectMany(c => c.Old).ToLookup(o => o.Page, o => o.Box), fresh = changes.SelectMany(c => c.New).ToLookup(n => n.Page, n => n.Box);
            changes.AddRange(Swapped(a, b, match));
            for (int i = 0; i < pairs.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                if (pairs[i] is not { Old: { } p, New: { } q }) continue;
                progress?.Invoke(T($"Mirando el aspecto: {i + 1} de {pairs.Count}"));
                PdfContentBounds[] goneHere = [.. gone[p]], freshHere = [.. fresh[q]];
                List<Change> seen = Look(old, p, now, q, goneHere, freshHere, cancel, out bool looked, out int zones);
                // En un plano, unas pocas zonas ya pueden ser todas sus rayas. En una página de texto no se pierde el tiempo: encajar cuesta uno o dos segundos.
                bool plan = now.GetGeometry(q).Displayed is var (pw, ph) && Math.Max(pw, ph) > 1000;
                if (oldBytes is not null && (zones > MostZones || !looked || plan && zones > 2) && Fitted(old, oldBytes, p, now, q, goneHere, freshHere, looked ? zones : int.MaxValue, cancel) is { } fitted)
                {
                    seen = [.. seen.Where(c => c.Before.Length > 0), .. fitted.Changes];
                    looked = true;
                    shifted.Add((q, fitted.Millimetres));
                }
                changes.AddRange(seen);
                if (!looked) skipped.Add(q);
            }
        }
        return new Comparison(pairs, [.. changes.OrderBy(c => Order(c, pairs))], a.Count > 0, b.Count > 0) { NotLooked = skipped, Shifted = shifted };
    }

    /// <summary>Qué página de una versión es cada una de la otra, por su texto o por lo que se parecen.</summary>
    /// <param name="together">Una quitada y otra nueva seguidas se dan por la misma, aunque no se parezcan.</param>
    public static IReadOnlyList<PagePair> Pairs(PdfiumDocument old, PdfiumDocument now, CancellationToken cancel, bool together = true)
    {
        List<Token> a = Tokens(old, true, cancel), b = Tokens(now, true, cancel);
        return Pair(a, b, Match(a, b, cancel), old, now, cancel, together);
    }

    /// <summary>Las palabras de una página, como se ven.</summary>
    internal static IEnumerable<(int Page, string Text, PdfContentBounds Seen)> Words(PdfiumDocument document, CancellationToken cancel) => Tokens(document, false, cancel).Select(t => (t.Page, t.Text, t.Seen));

    /// <summary>Palabras que siguen en la página pero se han cambiado el sitio entre ellas: la que estaba debajo está ahora encima, o la de la izquierda a la derecha. El texto leído de corrido es el
    /// mismo (un PDF lo guarda en el orden que quiere), y así dos importes cambiados de renglón pasaban por iguales. Lo que baja o pasa de línea porque se ha añadido algo antes conserva su orden.</summary>
    private static IEnumerable<Change> Swapped(List<Token> a, List<Token> b, int[] match)
    {
        int last = -1, found = 0;
        for (int i = 0; i < a.Count && found < 200; i++)
        {
            if (match[i] < 0) continue;
            int before = last;
            last = i;
            if (before < 0 || a[before].Page != a[i].Page || b[match[before]].Page != b[match[i]].Page) continue;
            PdfContentBounds u = a[before].Seen, v = a[i].Seen, x = b[match[before]].Seen, y = b[match[i]].Seen;
            bool Over(PdfContentBounds p, PdfContentBounds q) => p.Bottom >= q.Top - 0.3 * q.Height && p.Left < q.Right && q.Left < p.Right;
            bool Beside(PdfContentBounds p, PdfContentBounds q) => p.Right <= q.Left + 0.5 && Math.Abs(p.Bottom - q.Bottom) < 0.5 * Math.Max(p.Height, q.Height);
            if (!(Over(u, v) && Over(y, x) || Over(v, u) && Over(x, y) || Beside(u, v) && Beside(y, x) || Beside(v, u) && Beside(x, y))) continue;
            found++;
            yield return new Change(ChangeKind.Look, "", "") { Old = [(a[before].Page, a[before].Box), (a[i].Page, a[i].Box)], New = [(b[match[before]].Page, b[match[before]].Box), (b[match[i]].Page, b[match[i]].Box)] };
        }
    }

    private static double Order(Change c, List<PagePair> pairs)
    {
        var (page, box) = c.New.Count > 0 ? c.New[0] : c.Old[0];
        int at = pairs.FindIndex(p => (c.New.Count > 0 ? p.New : p.Old) == page);
        return at * 100_000.0 - box.Top;
    }

    private static List<Token> Tokens(PdfiumDocument document, bool ignoreCase, CancellationToken cancel)
    {
        var tokens = new List<Token>();
        for (int page = 0; page < document.PageCount; page++)
        {
            cancel.ThrowIfCancellationRequested();
            var word = new List<(PageLetter Letter, PdfContentBounds At)>();
            PageGeometry g = document.GetGeometry(page);
            Pdf.Affine? turn = g.Rotation % 4 == 0 ? null : Upright(g);
            void Flush()
            {
                if (word.Count == 0) return;
                string text = Plain(string.Concat(word.Select(l => l.Letter.Text)));
                var box = new PdfContentBounds(word.Min(l => l.Letter.Left), word.Min(l => l.Letter.Bottom), word.Max(l => l.Letter.Right), word.Max(l => l.Letter.Top));
                tokens.Add(new Token(text, ignoreCase ? text.ToLowerInvariant() : text, page, box, turn is { } to ? Moved(to, box) : box));
                word.Clear();
            }
            foreach (PageLetter l in document.GetText(page).Letters)
            {
                if (!l.HasBox || string.IsNullOrWhiteSpace(l.Text)) { Flush(); continue; }
                // Un salto de línea sin espacio, o un hueco de columna.
                var at = new PdfContentBounds(l.Left, l.Bottom, l.Right, l.Top);
                if (turn is { } upright) at = Moved(upright, at);
                if (word.Count > 0 && word[^1].At is var last && (at.Left < last.Left - at.Height || at.Left - last.Right > at.Height * 0.8 || Math.Abs(at.Bottom - last.Bottom) > at.Height)) Flush();
                word.Add((l, at));
            }
            Flush();
        }
        return tokens;
    }

    /// <summary>«ﬁ» es «fi», pero «10²» no es «102» ni «½» es «1⁄2».</summary>
    private static string Plain(string text) => !text.Any(c => char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.OtherNumber) ? text.Normalize(System.Text.NormalizationForm.FormKC)
        : string.Concat(text.Select(c => char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.OtherNumber || char.IsSurrogate(c) ? c.ToString() : c.ToString().Normalize(System.Text.NormalizationForm.FormKC)));

    /// <summary>Con qué palabra de <paramref name="b"/> se corresponde cada una de <paramref name="a"/>, o -1. Primero se buscan los tramos que solo salen una vez en cada lado
    /// (así aguanta documentos largos y páginas cambiadas de sitio) y, entre ellos, la coincidencia más larga.</summary>
    private static int[] Match(List<Token> a, List<Token> b, CancellationToken cancel)
    {
        var match = new int[a.Count];
        Array.Fill(match, -1);
        var ids = new Dictionary<string, int>();
        int[] x = [.. a.Select(t => Id(t.Key))], y = [.. b.Select(t => Id(t.Key))];
        int Id(string key) => ids.TryGetValue(key, out int id) ? id : ids[key] = ids.Count;
        var work = new Stack<(int A0, int A1, int B0, int B1, int Size)>();
        work.Push((0, x.Length, 0, y.Length, 5));
        while (work.Count > 0)
        {
            cancel.ThrowIfCancellationRequested();
            var (a0, a1, b0, b1, size) = work.Pop();
            while (a0 < a1 && b0 < b1 && x[a0] == y[b0]) match[a0++] = b0++;
            while (a0 < a1 && b0 < b1 && x[a1 - 1] == y[b1 - 1]) match[--a1] = --b1;
            int n = a1 - a0, m = b1 - b0;
            if (n == 0 || m == 0) continue;
            if ((long)n * m <= 4_000_000) { Longest(a0, a1, b0, b1); continue; }
            if (size == 0) continue; // dos trozos enormes sin nada en común
            var anchors = Anchors(a0, a1, b0, b1, size);
            if (anchors.Count == 0) { work.Push((a0, a1, b0, b1, size - 1)); continue; }
            int pa = a0, pb = b0;
            foreach (var (i, j) in anchors) { work.Push((pa, i, pb, j, size)); for (int k = 0; k < size; k++) match[i + k] = j + k; (pa, pb) = (i + size, j + size); }
            work.Push((pa, a1, pb, b1, size));
        }
        return match;

        List<(int A, int B)> Anchors(int a0, int a1, int b0, int b1, int size)
        {
            Dictionary<long, int> Once(int[] v, int from, int to)
            {
                var seen = new Dictionary<long, int>();
                for (int i = from; i + size <= to; i++)
                {
                    long h = 17;
                    for (int k = 0; k < size; k++) h = h * 1_000_003 + v[i + k];
                    seen[h] = seen.ContainsKey(h) ? -1 : i;
                }
                return seen;
            }
            var right = Once(y, b0, b1);
            var pairs = Once(x, a0, a1).Where(p => p.Value >= 0 && right.TryGetValue(p.Key, out int j) && j >= 0 && x.AsSpan(p.Value, size).SequenceEqual(y.AsSpan(j, size))).Select(p => (A: p.Value, B: right[p.Key])).OrderBy(p => p.A).ToList();
            // La sucesión creciente más larga: lo que se ha cambiado de sitio queda fuera.
            var tails = new List<int>();
            var before = new int[pairs.Count];
            for (int i = 0; i < pairs.Count; i++)
            {
                int lo = 0, hi = tails.Count;
                while (lo < hi) { int mid = (lo + hi) / 2; if (pairs[tails[mid]].B < pairs[i].B) lo = mid + 1; else hi = mid; }
                before[i] = lo > 0 ? tails[lo - 1] : -1;
                if (lo == tails.Count) tails.Add(i); else tails[lo] = i;
            }
            var chosen = new List<(int A, int B)>();
            for (int i = tails.Count > 0 ? tails[^1] : -1; i >= 0; i = before[i]) chosen.Add(pairs[i]);
            chosen.Reverse();
            var kept = new List<(int A, int B)>();
            foreach (var c in chosen) if (kept.Count == 0 || c.A >= kept[^1].A + size && c.B >= kept[^1].B + size) kept.Add(c);
            return kept;
        }

        void Longest(int a0, int a1, int b0, int b1)
        {
            int n = a1 - a0, m = b1 - b0;
            var table = new ushort[(n + 1) * (m + 1)];
            for (int i = n - 1; i >= 0; i--)
                for (int j = m - 1; j >= 0; j--)
                    table[i * (m + 1) + j] = x[a0 + i] == y[b0 + j] ? (ushort)(table[(i + 1) * (m + 1) + j + 1] + 1) : Math.Max(table[(i + 1) * (m + 1) + j], table[i * (m + 1) + j + 1]);
            for (int i = 0, j = 0; i < n && j < m;)
                if (x[a0 + i] == y[b0 + j]) match[a0 + i++] = b0 + j++;
                else if (table[(i + 1) * (m + 1) + j] >= table[i * (m + 1) + j + 1]) i++;
                else j++;
        }
    }

    private static List<Change> Changes(List<Token> a, List<Token> b, int[] match)
    {
        var changes = new List<Change>();
        int i = 0, j = 0;
        while (i < a.Count || j < b.Count)
        {
            if (i < a.Count && match[i] == j) { i++; j++; continue; }
            int i0 = i, j0 = j;
            while (true)
            {
                while (i < a.Count && match[i] < 0) i++;
                int stop = i < a.Count ? match[i] : b.Count;
                j = Math.Max(j, stop);
                // Una sola palabra corta igual entre dos cambios («de», «la») no los separa: se leen mejor juntos.
                if (i < a.Count && a[i].Text.Length <= 3 && i + 1 < a.Count && match[i + 1] < 0 && (i > i0 || j > j0) && a[i].Page == a[i0].Page) { i++; j++; continue; }
                break;
            }
            Token[] gone = [.. a.Skip(i0).Take(i - i0)], fresh = [.. b.Skip(j0).Take(j - j0)];
            if (gone.Length == 0 && fresh.Length == 0) break;
            changes.Add(new Change(gone.Length == 0 ? ChangeKind.Added : fresh.Length == 0 ? ChangeKind.Removed : ChangeKind.Replaced, Join(gone), Join(fresh)) 
            {
                Old = Boxes(gone), New = Boxes(fresh),
                At = fresh.Length > 0 || b.Count == 0 ? null : j0 > 0 && (j0 == b.Count || b[j0].Page != b[j0 - 1].Page) ? (b[j0 - 1].Page, b[j0 - 1].Box.Right + 2, b[j0 - 1].Box.Bottom) : (b[j0].Page, b[j0].Box.Left - 9, b[j0].Box.Top - 4)
            });
        }
        return changes;

        static string Join(Token[] t) => string.Join(' ', t.Select(w => w.Text));
        static List<(int, PdfContentBounds)> Boxes(Token[] t)
        {
            var boxes = new List<(int Page, PdfContentBounds Box)>();
            foreach (Token w in t)
                if (boxes.Count > 0 && boxes[^1] is var (page, last) && page == w.Page && Math.Abs(last.Bottom - w.Box.Bottom) < last.Height * 0.5 && w.Box.Left >= last.Left && w.Box.Left - last.Right < last.Height * 1.5)
                    boxes[^1] = (page, new PdfContentBounds(last.Left, Math.Min(last.Bottom, w.Box.Bottom), Math.Max(last.Right, w.Box.Right), Math.Max(last.Top, w.Box.Top)));
                else boxes.Add((w.Page, w.Box));
            return boxes;
        }
    }

    private static List<PagePair> Pair(List<Token> a, List<Token> b, int[] match, PdfiumDocument old, PdfiumDocument now, CancellationToken cancel, bool together = true)
    {
        int oldPages = old.PageCount, newPages = now.PageCount;
        if ((long)oldPages * newPages > 9_000_000) throw new NotSupportedException(T("son demasiadas páginas para compararlas todas a la vez. Divide antes los documentos en partes."));
        var shared = new double[oldPages, newPages];
        for (int i = 0; i < a.Count; i++) if (match[i] >= 0) shared[a[i].Page, b[match[i]].Page]++;
        // Sin texto que las relacione (escaneos, planos), por lo que se parecen a la vista.
        var oldWords = new int[oldPages]; foreach (Token t in a) oldWords[t.Page]++;
        var newWords = new int[newPages]; foreach (Token t in b) newWords[t.Page]++;
        byte[]?[] oldLooks = [.. oldWords.Select((n, p) => n < 5 ? Seen(old, p) : null)], newLooks = [.. newWords.Select((n, q) => n < 5 ? Seen(now, q) : null)];
        byte[] Seen(PdfiumDocument document, int page) { cancel.ThrowIfCancellationRequested(); return Small(document, page); }
        if ((long)oldLooks.Count(l => l is not null) * newLooks.Count(l => l is not null) > 1_000_000) throw new NotSupportedException(T("son demasiadas páginas para compararlas todas a la vez. Divide antes los documentos en partes."));
        for (int p = 0; p < oldPages; cancel.ThrowIfCancellationRequested(), p++)
            for (int q = 0; q < newPages; q++)
                if (oldLooks[p] is { } u && newLooks[q] is { } v) shared[p, q] = Alike(u, v) is > 0.8 and var s ? 5 * s - Math.Abs(p - q) * 0.001 : 0;
                else if (shared[p, q] < 0.15 * Math.Min(oldWords[p], newWords[q])) shared[p, q] = 0;
        var best = new double[oldPages + 1, newPages + 1];
        for (int p = oldPages - 1; p >= 0; p--)
            for (int q = newPages - 1; q >= 0; q--)
                best[p, q] = Math.Max(shared[p, q] > 0 ? shared[p, q] + best[p + 1, q + 1] : 0, Math.Max(best[p + 1, q], best[p, q + 1]));
        var pairs = new List<PagePair>();
        int x = 0, y = 0;
        while (x < oldPages || y < newPages)
        {
            if (x < oldPages && y < newPages && shared[x, y] > 0 && best[x, y] <= shared[x, y] + best[x + 1, y + 1] + 1e-9) pairs.Add(new PagePair(x++, y++));
            else if (x < oldPages && (y >= newPages || best[x + 1, y] >= best[x, y + 1])) pairs.Add(new PagePair(x++, null));
            else pairs.Add(new PagePair(null, y++));
        }
        if (!together) return pairs;
        // Una página quitada seguida de una nueva: han cambiado enteras, se enseñan juntas.
        for (int i = 0; i + 1 < pairs.Count; i++)
        {
            int k = i;
            while (k < pairs.Count && pairs[k].New is null) k++;
            int gone = k - i, n = 0;
            while (gone > 0 && k + n < pairs.Count && pairs[k + n].Old is null && n < gone) n++;
            if (gone == 0 || n == 0) continue;
            var joined = Enumerable.Range(0, n).Select(m => new PagePair(pairs[i + m].Old, pairs[k + m].New)).Concat(pairs.Skip(i + n).Take(gone - n)).ToList();
            pairs.RemoveRange(i, gone + n);
            pairs.InsertRange(i, joined);
            i += joined.Count - 1;
        }
        return pairs;
    }

    /// <summary>La página en 40 × 40 puntos grises.</summary>
    private static byte[] Small(PdfiumDocument document, int page)
    {
        const int Side = 40;
        var (w, h) = document.GetGeometry(page).Displayed;
        PageBitmap map = document.Render(page, 400 / Math.Max(w, h));
        var sums = new long[Side * Side]; var counts = new int[Side * Side];
        for (int y = 0; y < map.Height; y++)
            for (int x = 0; x < map.Width; x++)
            {
                int at = y * map.Stride + x * 4, to = y * Side / map.Height * Side + x * Side / map.Width;
                sums[to] += (map.Bgra[at] + map.Bgra[at + 1] + map.Bgra[at + 2]) / 3; counts[to]++;
            }
        return [.. sums.Select((v, i) => (byte)(v / Math.Max(1, counts[i])))];
    }

    /// <summary>De 0 a 1, cuánto coincide la tinta de dos páginas en pequeño. Dos páginas en blanco son iguales.</summary>
    private static double Alike(byte[] a, byte[] b)
    {
        double same = 0, all = 0;
        for (int i = 0; i < a.Length; i++) { int x = 255 - a[i], y = 255 - b[i]; same += Math.Min(x, y); all += Math.Max(x, y); }
        return all < a.Length * 0.2 ? 1 : same / all;
    }

    /// <summary>Lo que se ve distinto y no es texto: fotos, dibujos, sellos, rayas.</summary>
    /// <param name="gone">Dónde está, en cada una, el texto que ya se cuenta como cambiado.</param>
    /// <param name="looked">Falso si la página ha cambiado tanto de medidas que no se puede poner una encima de la otra.</param>
    private const int MostZones = 25;

    /// <summary>La hoja antigua, encajada en la nueva y vuelta a comparar; null si no estaba corrida o si así no se parecen más. Se coloca en vectores: mover lo ya pintado redondea a puntos enteros,
    /// y todas las rayas saldrían distintas.</summary>
    private static (List<Change> Changes, double? Millimetres)? Fitted(PdfiumDocument old, byte[] oldBytes, int p, PdfiumDocument now, int q, PdfContentBounds[] gone, PdfContentBounds[] fresh, int zones, CancellationToken cancel)
    {
        var (fit, how) = Alignment.Find(old, p, now, q, cancel);
        if (how != AlignResult.Moved) return null;
        PageGeometry g = old.GetGeometry(p);
        Pdf.Affine there = Upright(g).Then(fit), back = there.Inverse();
        using PdfiumDocument sheet = PdfiumDocument.Open(RevisionOverlay.Placed(oldBytes, p, fit, now.GetGeometry(q).Displayed));
        List<Change> found = Look(sheet, 0, now, q, [.. gone.Select(b => Moved(there, b))], fresh, cancel, out _, out int left, 1);
        if (left >= zones) return null;
        return ([.. found.Select(c => c with { Old = [.. c.Old.Select(o => (p, Moved(back, o.Box)))] })], fit.A == 1 ? Math.Sqrt(fit.E * fit.E + fit.F * fit.F) / 72 * 25.4 : null);
    }

    /// <summary>De la página a como se ve, con el origen abajo a la izquierda, en puntos.</summary>
    private static Pdf.Affine Upright(PageGeometry g) => Pdf.Affine.Translate(-g.CropLeft, -g.CropBottom).Then(Tools.PageMarks.Upright(g.Width, g.Height, g.Rotation * 90));

    private static PdfContentBounds Moved(Pdf.Affine m, PdfContentBounds b)
    {
        var (ax, ay) = m.Map(b.Left, b.Bottom);
        var (bx, by) = m.Map(b.Right, b.Top);
        return new PdfContentBounds(Math.Min(ax, bx), Math.Min(ay, by), Math.Max(ax, bx), Math.Max(ay, by));
    }

    /// <param name="zones">Cuántas zonas han cambiado; con más de <see cref="MostZones"/> se da por cambiada la página entera.</param>
    /// <param name="loose">A cuántos píxeles puede estar lo mismo sin contar como cambio.</param>
    private static List<Change> Look(PdfiumDocument old, int p, PdfiumDocument now, int q, PdfContentBounds[] gone, PdfContentBounds[] fresh, CancellationToken cancel, out bool looked, out int zones, byte loose = 0)
    {
        zones = 0;
        PageGeometry g = old.GetGeometry(p), h = now.GetGeometry(q);
        var (w, t) = g.Displayed;
        var found = new List<Change>();
        // Cuánto baja cada una para que coincidan sus esquinas de abajo, que es desde donde mide un PDF.
        double downG = 0, downH = 0;
        looked = true;
        if (Math.Abs(w - h.Displayed.Width) > 2 || Math.Abs(t - h.Displayed.Height) > 2)
        {
            found.Add(new Change(ChangeKind.Look, $"{w / 72 * 2.54:0.0} × {t / 72 * 2.54:0.0} cm", $"{h.Displayed.Width / 72 * 2.54:0.0} × {h.Displayed.Height / 72 * 2.54:0.0} cm")
                { Old = [(p, new(g.CropLeft, g.CropTop - 12, g.CropLeft + 12, g.CropTop))], New = [(q, new(h.CropLeft, h.CropTop - 12, h.CropLeft + 12, h.CropTop))] });
            looked = g.Rotation == 0 && h.Rotation == 0 && Math.Abs(g.CropLeft - h.CropLeft) < 0.5 && Math.Abs(g.CropBottom - h.CropBottom) < 0.5 && Math.Max(w, h.Displayed.Width) < 1.25 * Math.Min(w, h.Displayed.Width) && Math.Max(t, h.Displayed.Height) < 1.25 * Math.Min(t, h.Displayed.Height);
            if (!looked) return found;
            double tall = Math.Max(t, h.Displayed.Height);
            (downG, downH) = (tall - t, tall - h.Displayed.Height);
            (w, t) = (Math.Max(w, h.Displayed.Width), tall);
        }
        double scale = Math.Min(1.4, 3200 / Math.Max(w, t));
        PageBitmap x = Framed(old.Render(p, scale), downG), y = Framed(now.Render(q, scale), downH);
        PageBitmap Framed(PageBitmap m, double down)
        {
            if (found.Count == 0) return m;
            var frame = new PageBitmap((int)Math.Ceiling(w * scale), (int)Math.Ceiling(t * scale), new byte[(int)Math.Ceiling(w * scale) * (int)Math.Ceiling(t * scale) * 4]);
            Array.Fill(frame.Bgra, (byte)255);
            int skip = (int)Math.Round(down * scale);
            for (int row = 0; row < m.Height && row + skip < frame.Height; row++) m.Bgra.AsSpan(row * m.Stride, Math.Min(m.Stride, frame.Stride)).CopyTo(frame.Bgra.AsSpan((row + skip) * frame.Stride));
            return frame;
        }
        int width = Math.Min(x.Width, y.Width), height = Math.Min(x.Height, y.Height);
        const int Cell = 8;
        int cols = (width + Cell - 1) / Cell, rows = (height + Cell - 1) / Cell;
        // Una letra que sigue ahí, movida menos de punto y medio (pasa al volver a hacer el PDF), no es un cambio: se admite que se vea corrida. Pero si no se ve igual,
        // el texto no lo dice y hay que avisar. Las demás letras ya las cuenta el texto.
        PageLetter[] mine = [.. old.GetText(p).Letters.Where(l => l.HasBox && !string.IsNullOrWhiteSpace(l.Text))], theirs = [.. now.GetText(q).Letters.Where(l => l.HasBox && !string.IsNullOrWhiteSpace(l.Text))];
        double[] mineNear = Nearest(mine, g, theirs, h, downG - downH), theirsNear = Nearest(theirs, h, mine, g, downH - downG);
        // En una página escaneada, el texto es una capa que no se ve: que se haya corrido no explica nada de lo que cambie en la foto.
        bool scan = Photo(old, p, g) || Photo(now, q, h);
        static bool Photo(PdfiumDocument d, int page, PageGeometry of) => d.GetObjects(page).Any(i => i.Type == 3 && (i.Right - i.Left) * (i.Top - i.Bottom) > 0.6 * of.Width * of.Height);
        long marked = 0;
        var slack = new byte[cols * rows];
        Array.Fill(slack, loose);
        var under = new bool[cols * rows];
        foreach (var (letters, near, geometry, down, told) in new[] { (mine, mineNear, g, downG, gone), (theirs, theirsNear, h, downH, fresh) })
            for (int n = 0; n < letters.Length; n++)
            {
                if (n % 1000 == 0) cancel.ThrowIfCancellationRequested();
                PageLetter l = letters[n];
                var (ax, ay) = Shown(geometry, l.Left, l.Bottom);
                var (bx, by) = Shown(geometry, l.Right, l.Top);
                (ay, by) = (ay + down, by + down);
                bool same = near[n] <= 1.5;
                if (!same && scan && !told.Any(b => (l.Left + l.Right) / 2 is var mx && (l.Bottom + l.Top) / 2 is var my && mx >= b.Left && mx <= b.Right && my >= b.Bottom && my <= b.Top)) continue;
                // Con un millón de letras del tamaño de la página no acabaría.
                if ((marked += (long)((Math.Abs(bx - ax) * scale / Cell + 2) * (Math.Abs(by - ay) * scale / Cell + 2))) > 20_000_000) break;
                byte nearby = near[n] * scale < 0.05 ? (byte)0 : (byte)Math.Clamp(Math.Ceiling(near[n] * scale), 1, 3);
                for (int cy = Math.Max(0, (int)((Math.Min(ay, by) - 1) * scale / Cell)); cy <= Math.Min(rows - 1, (int)((Math.Max(ay, by) + 1) * scale / Cell)); cy++)
                    for (int cx = Math.Max(0, (int)((Math.Min(ax, bx) - 1) * scale / Cell)); cx <= Math.Min(cols - 1, (int)((Math.Max(ax, bx) + 1) * scale / Cell)); cx++)
                        if (!same) under[cy * cols + cx] = true; else slack[cy * cols + cx] = Math.Max(slack[cy * cols + cx], nearby);
            }
        bool Far(PageBitmap m, int at, PageBitmap n, int i, int j) =>
            Math.Abs(m.Bgra[at] - n.Bgra[j * n.Stride + i * 4]) + Math.Abs(m.Bgra[at + 1] - n.Bgra[j * n.Stride + i * 4 + 1]) + Math.Abs(m.Bgra[at + 2] - n.Bgra[j * n.Stride + i * 4 + 2]) > 90;
        // Ese punto no está en la otra ni cerca. Al correrse una letra, su borde pasa por todos los grises que hay entre los de alrededor: por eso se mira que quede entre ellos.
        bool Lost(PageBitmap m, PageBitmap n, int i, int j, int around, int by = 30)
        {
            for (int c = 0; c < 3; c++)
            {
                int low = 255, high = 0, here = m.Bgra[j * m.Stride + i * 4 + c];
                for (int b = Math.Max(0, j - around); b <= Math.Min(height - 1, j + around); b++)
                    for (int a = Math.Max(0, i - around); a <= Math.Min(width - 1, i + around); a++)
                    {
                        int there = n.Bgra[b * n.Stride + a * 4 + c];
                        (low, high) = (Math.Min(low, there), Math.Max(high, there));
                    }
                if (here < low - by || here > high + by) return true;
            }
            return false;
        }
        var different = new bool[cols * rows];
        for (int cy = 0; cy < rows; cancel.ThrowIfCancellationRequested(), cy++)
            for (int cx = 0; cx < cols; cx++)
            {
                int strong = 0;
                for (int j = cy * Cell; j < Math.Min(height, (cy + 1) * Cell); j++)
                    for (int i = cx * Cell; i < Math.Min(width, (cx + 1) * Cell); i++)
                    {
                        if (!Far(x, j * x.Stride + i * 4, y, i, j)) continue;
                        if (slack[cy * cols + cx] is > 0 and var around && !Lost(x, y, i, j, around) && !Lost(y, x, i, j, around)) continue;
                        strong++;
                    }
                different[cy * cols + cx] = strong >= 4;
            }
        // Donde hay letras que han cambiado ya lo dice el texto; pero un dibujo que pasa por debajo sigue siendo el mismo dibujo.
        for (int at = 0; at < under.Length; at++) under[at] &= different[at];
        int before = found.Count;
        var seen = new bool[cols * rows];
        for (int start = 0; start < different.Length; start++)
        {
            if (!different[start] || under[start] || seen[start]) continue;
            var queue = new Queue<int>([start]);
            seen[start] = true;
            int l = cols, r = -1, u = rows, d = -1, n = 0, sure = 0;
            while (queue.Count > 0)
            {
                int at = queue.Dequeue(), cx = at % cols, cy = at / cols;
                (l, r, u, d) = (Math.Min(l, cx), Math.Max(r, cx), Math.Min(u, cy), Math.Max(d, cy));
                if (!under[at]) { n++; if (n < 3) sure += Sure(cx, cy); }
                // Con un hueco de hasta dos cuadros sigue siendo el mismo dibujo.
                for (int j = Math.Max(0, cy - 3); j <= Math.Min(rows - 1, cy + 3); j++)
                    for (int i = Math.Max(0, cx - 3); i <= Math.Min(cols - 1, cx + 3); i++)
                        if (different[j * cols + i] && !seen[j * cols + i] && (!under[at] && !under[j * cols + i] || Math.Abs(i - cx) <= 1 && Math.Abs(j - cy) <= 1)) { seen[j * cols + i] = true; queue.Enqueue(j * cols + i); }
            }
            // Uno o dos cuadros sueltos pueden ser el borde de una raya que se pinta un pelo más allá; pero si hay puntos que en la otra no están ni al lado, es una coma, un signo o una cifra.
            if (n < 3 && sure < 4) continue;
            double x0 = l * Cell / scale, x1 = (r + 1) * Cell / scale, y0 = u * Cell / scale, y1 = (d + 1) * Cell / scale;
            found.Add(new Change(ChangeKind.Look, "", "") { Old = [(p, User(g, x0, y0 - downG, x1, y1 - downG))], New = [(q, User(h, x0, y0 - downH, x1, y1 - downH))] });
        }
        // Demasiados trozos: ha cambiado el fondo entero.
        zones = found.Count - before;
        if (zones <= MostZones) return found;
        found.RemoveRange(before, found.Count - before);
        found.Add(new Change(ChangeKind.Look, "", "") { Old = [(p, new(g.CropLeft, g.CropBottom, g.CropRight, g.CropTop))], New = [(q, new(h.CropLeft, h.CropBottom, h.CropRight, h.CropTop))] });
        return found;

        int Sure(int cx, int cy)
        {
            int many = 0;
            // Un palo fino corrido un quinto de punto se reparte entre dos columnas y se queda en la mitad de negro: donde hay letras corridas, solo cuenta lo que en la otra no está ni a medias.
            int by = slack[cy * cols + cx] > 0 ? 140 : 30;
            for (int j = cy * Cell; j < Math.Min(height, (cy + 1) * Cell); j++)
                for (int i = cx * Cell; i < Math.Min(width, (cx + 1) * Cell); i++)
                    if (Far(x, j * x.Stride + i * 4, y, i, j) && (Lost(x, y, i, j, 1, by) || Lost(y, x, i, j, 1, by))) many++;
            return many;
        }
    }

    /// <summary>De cada letra, a cuántos puntos está la misma en la otra página; muy lejos, si no está.</summary>
    private static double[] Nearest(PageLetter[] letters, PageGeometry of, PageLetter[] others, PageGeometry at, double down)
    {
        const double Step = 2;
        static (string, int, int) Key(string text, double x, double y) => (text, (int)Math.Floor(x / Step), (int)Math.Floor(y / Step));
        var there = others.Select(l => (l.Text, At: Shown(at, l.Left, l.Bottom))).ToLookup(l => Key(l.Text, l.At.X, l.At.Y), l => l.At);
        return [.. letters.Select(l =>
        {
            var (x, y) = Shown(of, l.Left, l.Bottom);
            y += down;
            var (text, kx, ky) = Key(l.Text, x, y);
            double best = 99;
            for (int i = kx - 1; i <= kx + 1; i++)
                for (int j = ky - 1; j <= ky + 1; j++)
                    foreach (var (ox, oy) in there[(text, i, j)].Take(50)) best = Math.Min(best, Math.Max(Math.Abs(ox - x), Math.Abs(oy - y)));
            return best;
        })];
    }

    /// <summary>De la página a como se ve, con el origen arriba a la izquierda, en puntos.</summary>
    internal static (double X, double Y) Shown(PageGeometry g, double x, double y)
    {
        var (ux, uy) = Upright(g).Map(x, y);
        return (ux, g.Displayed.Height - uy);
    }

    private static PdfContentBounds User(PageGeometry g, double x0, double y0, double x1, double y1)
    {
        Pdf.Affine back = Upright(g).Inverse();
        double t = g.Displayed.Height;
        var (ax, ay) = back.Map(x0, t - y0);
        var (bx, by) = back.Map(x1, t - y1);
        return new PdfContentBounds(Math.Min(ax, bx), Math.Min(ay, by), Math.Max(ax, bx), Math.Max(ay, by));
    }
}
