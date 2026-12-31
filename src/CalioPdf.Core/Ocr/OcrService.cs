using System.Collections.Concurrent;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using CalioPdf.Core.Tools;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Editing;
using KillerPdf.Engine.Fonts;
using SkiaSharp;

namespace CalioPdf.Core.Ocr;

public sealed record OcrSettings(IReadOnlyList<string> Languages)
{
    /// <summary>También las páginas que ya tienen texto (se quita la capa de un reconocimiento anterior).</summary>
    public bool All { get; init; }
    /// <summary>El texto pasa a ser texto de la página, y no una capa invisible sobre la imagen.</summary>
    public bool Editable { get; init; }
    public bool Straighten { get; init; } = true;
    public bool Sparse { get; init; }
}

/// <summary>Lo que ha salido: el documento, cuántas páginas y palabras, y las palabras dudosas para repasarlas.</summary>
public sealed record OcrOutcome(byte[] Document, int Pages, int Words, int Editable, int Turned, int Straightened, double Confidence, IReadOnlyList<(int Page, string Text, double Confidence)> Doubtful);

/// <summary>Reconoce el texto de las páginas escaneadas y lo deja buscable (una capa invisible sobre la imagen) o editable.</summary>
public static class OcrService
{
    /// <summary>¿Es una página sin texto que leer, o una imagen con un sello o un pie de unas pocas palabras?</summary>
    public static bool NeedsText(PdfiumDocument render, int page)
    {
        int letters = render.GetText(page).Letters.Count(l => l.HasBox && !string.IsNullOrWhiteSpace(l.Text));
        if (letters >= 300) return false;
        double covered = ImageCover(render, page);
        // Con muy pocas letras vale cualquier dibujo: hay planos y folletos con el texto pasado a trazos.
        return letters < 25 ? covered > 0.02 || render.GetObjects(page).Any(o => o.Type is 2 or 5) : covered > 0.6;
    }

    /// <summary>Qué parte de la página ocupan sus imágenes: algunos escáneres la cortan en tiras.</summary>
    public static double ImageCover(PdfiumDocument render, int page)
    {
        PageGeometry g = render.GetGeometry(page);
        double sum = 0;
        foreach (PdfiumObject o in render.GetObjects(page))
        {
            if (o.Type != 3) continue;
            double w = Math.Min(g.CropRight, o.Right) - Math.Max(g.CropLeft, o.Left), h = Math.Min(g.CropTop, o.Top) - Math.Max(g.CropBottom, o.Bottom);
            if (w > 0 && h > 0) sum += w * h / (g.Width * g.Height);
        }
        return Math.Min(1, sum);
    }

    private sealed class Read(int page)
    {
        public int Page { get; } = page;
        public int Turn;
        public double Skew;
        public int Width, Height;
        public List<OcrWord> Words = [];
        public PdfScanTextPageAnalysis? Analysis;
        public byte[]? Background;
        public PdfScanTextFace? Face;
    }

    public static OcrOutcome Run(byte[] source, IReadOnlyList<int> pages, OcrSettings settings, FontResolver fonts, CancellationToken cancel, Action<string>? progress)
    {
        byte[] bytes = source;
        int[] wanted;
        using (PdfiumDocument first = PdfiumDocument.Open(source)) wanted = settings.All ? [.. pages] : [.. pages.Where(p => NeedsText(first, p))];
        if (wanted.Length == 0) return new OcrOutcome(source, 0, 0, 0, 0, 0, 0, []);
        bytes = HiddenText.Remove(bytes, wanted).Bytes;

        (string Code, byte[] Model)[] models = [.. settings.Languages.Select(l => (l, OcrLanguages.Load(l, progress, cancel)))];
        PdfDocument document = TextEditService.OpenDocument(bytes);
        IReadOnlyList<bool> scans = PdfScanTextAnalyzer.ReadScannedPages(document, cancel);
        IReadOnlyList<PdfScanTextFace> faces = settings.Editable ? Faces(fonts) : [];
        using PdfiumDocument render = PdfiumDocument.Open(bytes);
        var annotated = PdfAccess.Pages(document).Select(p => PdfAccess.Get(document, p.Dictionary, "Annots") is KillerPdf.Engine.Objects.PdfArray { Count: > 0 }).ToArray();
        var engines = new ConcurrentBag<OcrEngine>();
        var reads = new ConcurrentBag<Read>();
        int done = 0;
        progress?.Invoke(wanted.Length == 1 ? T("Leyendo la página") : T($"Leyendo {wanted.Length} páginas"));
        try
        {
            // Dos páginas a la vez en un equipo de 4 núcleos: cada una ocupa unos 100 MB y no conviene dejar el equipo sin respiro.
            Parallel.ForEach(wanted, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 4), CancellationToken = cancel }, page =>
            {
                if (!engines.TryTake(out OcrEngine? engine)) engine = new OcrEngine(models);
                try { reads.Add(ReadPage(engine, render, page, settings, scans[page], settings.Straighten && scans[page] && !annotated[page], faces, cancel)); }
                finally { engines.Add(engine); }
                progress?.Invoke(T($"Leídas {Interlocked.Increment(ref done)} de {wanted.Length} páginas"));
            });
        }
        catch (AggregateException ex) when (ex.InnerExceptions.OfType<OperationCanceledException>().Any()) { throw new OperationCanceledException(cancel); }
        catch (AggregateException ex) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerExceptions[0]).Throw(); }
        finally { foreach (OcrEngine engine in engines) engine.Dispose(); }

        progress?.Invoke(T("Escribiendo el texto"));
        Read[] all = [.. reads.OrderBy(r => r.Page)];
        // Primero, las páginas derechas; después, el texto, que ya está medido sobre ellas.
        foreach (var turn in all.Where(r => r.Turn != 0 && r.Skew == 0).GroupBy(r => r.Turn))
            for (int i = 0; i < (turn.Key == 3 ? 1 : turn.Key); i++) bytes = PageOperations.Rotate(bytes, [.. turn.Select(r => r.Page)], turn.Key != 3);
        if (all.Where(r => r.Skew != 0).ToArray() is { Length: > 0 } tilted)
            bytes = PdfPageTransformer.Transform(TextEditService.OpenDocument(bytes), tilted.ToDictionary(r => r.Page, r => Straight(render.GetGeometry(r.Page), r.Turn, r.Skew)));

        var covers = new Dictionary<string, TrueTypeFont?>();
        TrueTypeFont? Letter(string word)
        {
            if (covers.TryGetValue(word, out TrueTypeFont? known)) return known;
            return covers[word] = (fonts.Resolve(new FontRequest("Arial", false, false, word), null))?.Font;
        }
        int editable = 0, words = 0;
        if (all.Where(r => r.Analysis is not null).ToArray() is { Length: > 0 } rewritten)
        {
            PdfScanTextResult result = PdfScanTextWriter.Write(TextEditService.OpenDocument(bytes),
                [.. rewritten.Select(r => new PdfScanTextPage(r.Page, r.Analysis!, PdfImage.FromJpeg(r.Background!), r.Face!))], Letter);
            bytes = result.Document;
            editable = result.ReplacedWords;
            words += result.ReplacedWords + result.SearchableWords;
        }
        if (all.Any(r => r.Analysis is null && r.Words.Count > 0))
        {
            var byPage = all.Where(r => r.Analysis is null).ToDictionary(r => r.Page);
            PdfOcrPixelPage[] sheets = [.. Enumerable.Range(0, render.PageCount).Select(p => byPage.TryGetValue(p, out Read? r)
                ? new PdfOcrPixelPage(r.Width, r.Height, [.. r.Words.Select(Word)]) : new PdfOcrPixelPage(1, 1, []))];
            PdfOcrSearchableTextResult result = PdfOcrSearchableTextWriter.Write(TextEditService.OpenDocument(bytes), sheets, Letter);
            bytes = result.Document;
            words += result.WrittenWords;
        }
        OcrWord[] sure = [.. all.SelectMany(r => r.Words)];
        return new OcrOutcome(bytes, all.Length, words, editable, all.Count(r => r.Turn != 0), all.Count(r => r.Skew != 0),
            sure.Length == 0 ? 0 : sure.Sum(w => w.Confidence * w.Text.Length) / sure.Sum(w => w.Text.Length),
            [.. all.SelectMany(r => r.Words.Where(w => w.Confidence < 0.6 && w.Text.Count(char.IsLetterOrDigit) > 1).Select(w => (r.Page, w.Text, w.Confidence)))]);
    }

    /// <summary>Lee la parte de una página que se ve en la zona, dada en fracciones (0 a 1) del ancho y del alto. El documento no cambia.</summary>
    public static string ReadArea(PdfiumDocument render, int page, (double Left, double Top, double Right, double Bottom) zone, IReadOnlyList<string> languages, CancellationToken cancel)
    {
        const int Dpi = 300;
        (string Code, byte[] Model)[] models = [.. languages.Select(l => (l, OcrLanguages.Load(l, null, cancel)))];
        using SKBitmap map = ScanImage.Page(render, page, Dpi);
        int dpi = Math.Max(72, (int)Math.Round(map.Width / render.GetGeometry(page).Displayed.Width * 72));
        // Se lee un poco más de lo marcado y se queda lo que tiene el centro dentro: una palabra cortada por el borde se leería mal.
        int around = dpi / 4;
        int left = Math.Clamp((int)(zone.Left * map.Width) - around, 0, map.Width - 1), top = Math.Clamp((int)(zone.Top * map.Height) - around, 0, map.Height - 1);
        int w = Math.Clamp((int)(zone.Right * map.Width) + around - left, 1, map.Width - left), h = Math.Clamp((int)(zone.Bottom * map.Height) + around - top, 1, map.Height - top);
        using var part = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(part)) canvas.DrawBitmap(map, new SKRect(left, top, left + w, top + h), new SKRect(0, 0, w, h));
        byte[] gray = ScanImage.Clean(ScanImage.Gray(part), w, h);
        bool Inside(OcrWord o) => (left + (o.Left + o.Right) / 2.0) / map.Width is var x && (top + (o.Top + o.Bottom) / 2.0) / map.Height is var y && x > zone.Left && x < zone.Right && y > zone.Top && y < zone.Bottom;
        using var engine = new OcrEngine(models);
        List<OcrWord> words = engine.Recognize(gray, w, h, dpi, false, cancel);
        if (ScanImage.Even(gray, w, h) is { } even) words = Best(words, engine.Recognize(even, w, h, dpi, false, cancel));
        words = [.. words.Where(o => Real(o) && Inside(o))];
        // Una palabra suelta o un número no le parecen una página: se lee como texto suelto.
        if (words.Count == 0) words = [.. engine.Recognize(gray, w, h, dpi, true, cancel).Where(o => Real(o) && Inside(o))];
        var text = new System.Text.StringBuilder();
        OcrWord? last = null;
        foreach (OcrWord word in words)
        {
            // Otro renglón: vuelve hacia la izquierda o no comparte altura con la palabra de antes.
            if (last is not null) text.Append(word.Left < last.Left || word.Top > last.Bottom || word.Bottom < last.Top ? '\n' : ' ');
            text.Append(word.Text);
            last = word;
        }
        return text.ToString();
    }

    private static PdfOcrPixelWord Word(OcrWord w) => new(w.Text, (float)w.Confidence, w.Left, w.Top, w.Right, w.Bottom);

    private static Read ReadPage(OcrEngine engine, PdfiumDocument render, int page, OcrSettings settings, bool scan, bool straighten, IReadOnlyList<PdfScanTextFace> faces, CancellationToken cancel)
    {
        const int Dpi = 300;
        var read = new Read(page);
        using SKBitmap map = ScanImage.Page(render, page, Dpi);
        int dpi = Math.Max(72, (int)Math.Round(map.Width / render.GetGeometry(page).Displayed.Width * 72));
        SKBitmap shown = map;
        try
        {
            byte[] Prepare()
            {
                if (!ReferenceEquals(shown, map)) shown.Dispose();
                shown = read.Turn == 0 ? map : ScanImage.Turn(map, read.Turn, 0);
                byte[] gray = ScanImage.Clean(ScanImage.Gray(shown), shown.Width, shown.Height);
                if (!straighten || (read.Skew = ScanImage.Skew(gray, shown.Width, shown.Height)) == 0) return gray;
                if (!ReferenceEquals(shown, map)) shown.Dispose();
                shown = ScanImage.Turn(map, read.Turn, read.Skew);
                return ScanImage.Clean(ScanImage.Gray(shown), shown.Width, shown.Height);
            }
            byte[] pixels = Prepare();
            List<OcrWord> words = engine.Recognize(pixels, shown.Width, shown.Height, dpi, settings.Sparse, cancel);
            if (settings.Straighten && scan && !settings.Sparse && (Weak(words) || Sideways(words)))
            {
                // Poco texto, muy dudoso o leído de lado: puede que la hoja esté tumbada o del revés. Se prueba en pequeño cada postura.
                using SKBitmap small = ScanImage.Page(render, page, 150);
                var scores = new double[4];
                for (int turn = 0; turn < 4; turn++)
                {
                    using SKBitmap turned = turn == 0 ? small.Copy() : ScanImage.Turn(small, turn, 0);
                    scores[turn] = Score(engine.Recognize(ScanImage.Gray(turned), turned.Width, turned.Height, 150, false, cancel));
                }
                int best = Array.IndexOf(scores, scores.Max());
                if (best != 0 && scores[best] >= 15 && scores[best] > scores[0] * 1.6)
                {
                    read.Turn = best;
                    pixels = Prepare();
                    words = engine.Recognize(pixels, shown.Width, shown.Height, dpi, false, cancel);
                }
                else if (scores[0] < 4 && Score(words) < 4) read.Skew = 0;
            }
            if (read.Skew == 0 && read.Turn == 0 && !ReferenceEquals(shown, map)) { shown.Dispose(); shown = map; }
            (read.Width, read.Height) = (shown.Width, shown.Height);
            // Con fondos de color, Tesseract se deja las letras de las cabeceras y de las franjas: se lee otra vez con el fondo igualado y se queda lo mejor de cada una.
            if (ScanImage.Even(pixels, shown.Width, shown.Height) is { } even) words = Best(words, engine.Recognize(even, shown.Width, shown.Height, dpi, settings.Sparse, cancel));
            // Lo que ya está escrito en la página (un sello digital, un pie) no se escribe otra vez.
            List<(double L, double T, double R, double B)> written = Written(render, page, shown, read);
            read.Words = [.. words.Where(w => Real(w) && !written.Any(b => (w.Left + w.Right) / 2.0 is var x && (w.Top + w.Bottom) / 2.0 is var y && x > b.L && x < b.R && y > b.T && y < b.B))];
            if (settings.Editable && scan && written.Count == 0 && read.Words.Count > 0) Rewrite(read, shown, faces, dpi, cancel);
            return read;
        }
        finally { if (!ReferenceEquals(shown, map)) shown.Dispose(); }
    }

    /// <summary>Las letras se quitan de la imagen y se escriben encima con la fuente que más se parece. Las dudosas se quedan en la imagen, buscables.</summary>
    private static void Rewrite(Read read, SKBitmap shown, IReadOnlyList<PdfScanTextFace> faces, int dpi, CancellationToken cancel)
    {
        byte[] pixels = new byte[shown.Width * shown.Height * 4];
        for (int y = 0; y < shown.Height; y++) System.Runtime.InteropServices.Marshal.Copy(shown.GetPixels() + y * shown.RowBytes, pixels, y * shown.Width * 4, shown.Width * 4);
        PdfScanTextPageAnalysis analysis = PdfScanTextAnalyzer.Analyze(pixels, shown.Width, shown.Height, [.. read.Words.Select(Word)]);
        MarkBold(analysis, dpi);
        PdfScanTextFace face = PdfScanTextWriter.ChooseFace(analysis, faces, 24, cancel);
        PdfScanTextWriter.Verify(analysis, face, 0.7, cancel);
        // El motor se queda en la imagen casi la mitad de las palabras por si acaso, y el renglón sale con dos letras distintas. Las que Tesseract ha leído con seguridad
        // se escriben también, menos las que llevan cifras: en un importe o un código, una letra mal leída («11530» por «1LS30») no se nota y hace daño.
        foreach (PdfScanTextWord w in analysis.Words)
            if (!w.Replaceable && w.HasClearInk && w.XHeight >= 6 && w.Word.Confidence >= 0.9 && w.Match >= 0.65 && !w.Word.Text.Any(char.IsDigit) && PdfScanTextWriter.CanSet(face, w)) SetReplaceable(w, true);
        PdfScanTextAnalyzer.Erase(pixels, shown.Width, shown.Height, analysis.Words.Where(w => w.Replaceable && PdfScanTextWriter.CanSet(face, w)));
        PdfScanTextAnalyzer.ReleaseMasks(analysis);
        var clean = new PageBitmap(shown.Width, shown.Height, pixels);
        using SKBitmap map = Raster.ToBitmap(clean);
        double k = Math.Min(1, 200.0 / dpi);
        using SKBitmap small = map.Resize(new SKImageInfo((int)(map.Width * k), (int)(map.Height * k), SKColorType.Bgra8888, SKAlphaType.Opaque), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        read.Background = PageTools.Colored(clean) ? Raster.Encode(small, true, 78) : Raster.EncodeJpeg(ScanImage.Gray(small), small.Width, small.Height, 1, 78);
        (read.Analysis, read.Face) = (analysis, face);
    }

    /// <summary>Las palabras en negrita. El escaneo engorda las letras unos dos puntos, así que en las pequeñas todo parece negrita y en los títulos, nada: se descuentan, y manda la
    /// mayoría de cada renglón si no hay mucha diferencia entre sus palabras.</summary>
    private static void MarkBold(PdfScanTextPageAnalysis analysis, int dpi)
    {
        double blur = 2 * dpi / 300.0;
        double Thick(PdfScanTextWord w) => Math.Max(0.01, w.StrokeWidth - blur) / w.XHeight;
        PdfScanTextWord[] words = [.. analysis.Words.Where(w => w.HasClearInk && w.XHeight > 0 && w.StrokeWidth > 0)];
        double[] usual = [.. words.Where(w => w.Word.Text.Count(char.IsLetter) >= 3).Select(Thick).Order()];
        if (usual.Length < 5) return;
        double typical = usual[usual.Length * 2 / 5];
        foreach (PdfScanTextWord w in words) SetBold(w, Thick(w) > typical * 1.4);
        foreach (var line in words.GroupBy(w => (int)Math.Round((w.Baseline - w.Slope * w.Left) / Math.Max(4, w.XHeight * 0.6))))
        {
            double all = line.Sum(w => w.Word.Text.Length), heavy = line.Where(w => w.Bold).Sum(w => w.Word.Text.Length);
            if (heavy == 0 || heavy == all) continue;
            double thin = line.Where(w => !w.Bold).Average(Thick), thick = line.Where(w => w.Bold).Average(Thick);
            if (heavy > all * 0.6 && thick < thin * 1.4 || heavy < all * 0.15 && thick < thin * 1.3) foreach (PdfScanTextWord w in line) SetBold(w, heavy > all * 0.5);
        }
    }

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = "set_Replaceable")]
    private static extern void SetReplaceable(PdfScanTextWord word, bool replaceable);
    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = "set_Bold")]
    private static extern void SetBold(PdfScanTextWord word, bool bold);

    /// <summary>Las letras con las que se puede reescribir un escaneo: las de siempre de una oficina, si están instaladas, y las que trae el motor.</summary>
    private static List<PdfScanTextFace> Faces(FontResolver fonts)
    {
        var faces = new List<PdfScanTextFace>();
        foreach (string family in (string[])["Arial", "Times New Roman", "Courier New", "Calibri", "Cambria", "Verdana", "Segoe UI", "Georgia", "Tahoma", "Garamond", "Trebuchet MS", "Century Gothic", "Consolas", "Aptos"])
            // Vale la misma o una de medidas iguales (Carlito por Calibri), no una parecida.
            if (fonts.Resolve(new FontRequest(family, false, false, "aeiounrst"), null) is { Match: FontMatch.Installed or FontMatch.MetricCompatible } regular)
                faces.Add(new PdfScanTextFace(family, regular.Font, fonts.Resolve(new FontRequest(family, true, false, "aeiounrst"), null)?.Font));
        return faces.Count > 0 ? faces : [.. PdfScanTextWriter.BundledFaces()];
    }

    /// <summary>Lo que PDFium ve ya escrito en la página, en píxeles de la imagen tal como queda.</summary>
    private static List<(double L, double T, double R, double B)> Written(PdfiumDocument render, int page, SKBitmap shown, Read read)
    {
        PageGeometry g = render.GetGeometry(page);
        Affine to = Matrix(g, read.Turn, read.Skew, out double w, out double h);
        var boxes = new List<(double, double, double, double)>();
        foreach (PageLetter l in render.GetText(page).Letters)
        {
            if (!l.HasBox || string.IsNullOrWhiteSpace(l.Text)) continue;
            var (ax, ay) = to.Map(l.Left, l.Bottom);
            var (bx, by) = to.Map(l.Right, l.Top);
            double k = shown.Width / w, m = (l.Top - l.Bottom) * 0.3 * k;
            boxes.Add((Math.Min(ax, bx) * k - m, (h - Math.Max(ay, by)) * k - m, Math.Max(ax, bx) * k + m, (h - Math.Min(ay, by)) * k + m));
        }
        return boxes;
    }

    /// <summary>De las coordenadas de la página a como se ve después de girarla y enderezarla, con el origen abajo a la izquierda.</summary>
    private static Affine Matrix(PageGeometry g, int turn, double skew, out double w, out double h)
    {
        int rotation = (g.Rotation + turn) % 4;
        (w, h) = rotation % 2 == 0 ? (g.Width, g.Height) : (g.Height, g.Width);
        Affine upright = Affine.Translate(-g.CropLeft, -g.CropBottom).Then(PageMarks.Upright(g.Width, g.Height, rotation * 90));
        if (skew == 0) return upright;
        double a = skew * Math.PI / 180, cos = Math.Cos(a), sin = Math.Sin(a);
        return upright.Then(Affine.Translate(-w / 2, -h / 2)).Then(new Affine(cos, -sin, sin, cos, w / 2, h / 2));
    }

    public static PdfPageTransform Straight(PageGeometry g, int turn, double skew)
    {
        Affine m = Matrix(g, turn, skew, out double w, out double h);
        return new PdfPageTransform(m.A, m.B, m.C, m.D, m.E, m.F, w, h);
    }

    /// <summary>De dos lecturas de la misma página, cada palabra de la que la ha leído con más seguridad.</summary>
    private static List<OcrWord> Best(List<OcrWord> first, List<OcrWord> second)
    {
        first = [.. first.Where(Real)];
        var best = new List<OcrWord>(first);
        foreach (OcrWord w in second.Where(Real))
        {
            OcrWord[] over = [.. best.Where(o => Math.Min(o.Right, w.Right) - Math.Max(o.Left, w.Left) is var x && Math.Min(o.Bottom, w.Bottom) - Math.Max(o.Top, w.Top) is var y && x > 0 && y > 0
                && (double)x * y > 0.3 * Math.Min((double)(o.Right - o.Left) * (o.Bottom - o.Top), (double)(w.Right - w.Left) * (w.Bottom - w.Top)))];
            // En lo que solo ha salido con el fondo igualado puede haber dibujos: se pide más seguridad.
            if (over.Length == 0) { if (w.Confidence >= 0.55 && w.Text.Any(char.IsLetterOrDigit)) best.Add(w); continue; }
            if (over.Max(o => o.Confidence) + 0.1 >= w.Confidence) continue;
            foreach (OcrWord o in over) best.Remove(o);
            best.Add(w);
        }
        return best;
    }

    /// <summary>Cuántas letras se han leído con seguridad.</summary>
    private static double Score(List<OcrWord> words) => words.Where(w => !Tall(w) && w.Confidence >= 0.7 && w.Text.Count(char.IsLetter) >= 3).Sum(w => w.Text.Length * w.Confidence);

    // Tesseract también lee renglones tumbados, y bien: se nota en que la palabra es más alta que ancha.
    private static bool Tall(OcrWord w) => w.Text.Length >= 4 && w.Bottom - w.Top > w.Right - w.Left;
    private static bool Sideways(List<OcrWord> words) => words.Where(w => w.Text.Length >= 4).ToArray() is { Length: > 5 } all && all.Count(Tall) > all.Length * 0.6;

    private static bool Weak(List<OcrWord> words)
    {
        double letters = words.Sum(w => w.Text.Length);
        return letters < 40 || words.Sum(w => w.Confidence * w.Text.Length) / letters < 0.7;
    }

    /// <summary>De un dibujo o una mancha salen palabras sueltas sin sentido: van con muy poca seguridad o son solo signos.</summary>
    private static bool Real(OcrWord w) => w.Confidence >= (w.Text.Any(char.IsLetterOrDigit) ? 0.3 : 0.7) && w.Right - w.Left > 2 && w.Bottom - w.Top > 4;
}
