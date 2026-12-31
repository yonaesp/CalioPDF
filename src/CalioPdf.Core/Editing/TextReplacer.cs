using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;

namespace CalioPdf.Core.Editing;

/// <summary>Buscar y reemplazar: cada aparición se cambia como si se editara a mano, así que conserva su letra.</summary>
public static class TextReplacer
{
    public sealed record Options(string Query, string Replacement, bool WholeWord = false, bool MatchCase = false);

    /// <summary>Una sola aparición: la que cae en esa zona. <paramref name="Before"/> son las anteriores de la página, para contar cuál es dentro de su texto.</summary>
    public sealed record Only(int Page, PdfContentBounds Zone, IReadOnlyList<PdfContentBounds> Before);

    /// <summary>Qué se ha hecho. <paramref name="Why"/> es el motivo de la primera que no se ha podido.</summary>
    public sealed record Result(byte[] Document, int Replaced, int Refused, string? Why)
    {
        /// <summary>Páginas con texto que no se han podido mirar.</summary>
        public int Unread { get; init; }
    }

    public static Result Run(TextEditService service, byte[] source, Options options, Only? only = null, CancellationToken cancel = default, Action<string>? progress = null)
    {
        byte[] current = source;
        int replaced = 0, refused = 0, unread = 0;
        string? why = null;
        int pages = new PdfPageContentReader(TextEditService.OpenDocument(source)).PageCount;
        for (int page = only?.Page ?? 0; page < (only is null ? pages : only.Page + 1); page++)
        {
            cancel.ThrowIfCancellationRequested();
            if (page % 10 == 9) progress?.Invoke(T($"Página {page + 1} de {pages}…"));
            IReadOnlyList<EditableBlock> blocks;
            try
            {
                var document = TextEditService.OpenDocument(current);
                blocks = TextEditService.GetBlocks(document, page);
                if (blocks.Count == 0 && new PdfPageContentReader(document).Read(page).Words.Count > 0) unread++;
            }
            catch (Exception e) when (only is null && TextEditService.IsEngineRefusal(e)) { unread++; continue; }
            // De abajo arriba: si un párrafo gana una línea, los de encima no se han movido y sus recuadros siguen valiendo.
            foreach (EditableBlock block in only is null ? blocks.Reverse() : blocks.Where(b => Holds(b.Bounds, only.Zone)).Take(1))
            {
                var hits = PageText.FindIn(block.Text, options.Query, options.WholeWord, options.MatchCase);
                if (hits.Count == 0) continue;
                if (only is not null)
                {
                    int which = only.Before.Count(z => Holds(block.Bounds, z));
                    if (which >= hits.Count) continue;
                    hits = [hits[which]];
                }
                string text = block.Text;
                foreach (var (from, to) in hits.Reverse()) text = text[..from] + LikeFound(text[from..(to + 1)], options) + text[(to + 1)..];
                if (text == block.Text) continue;
                try
                {
                    current = service.Apply(current, block, text).Document;
                    replaced += hits.Count;
                }
                catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { refused += hits.Count; why ??= Documents.Reason.Of(e); }
            }
        }
        return new Result(current, replaced, refused, why) { Unread = unread };
    }

    /// <summary>Si lo encontrado va en mayúsculas («PLAZO») o empieza por una («Plazo») y no se había escrito así, el cambio también.</summary>
    private static string LikeFound(string found, Options options)
    {
        string to = options.Replacement;
        if (options.MatchCase || to.Length == 0 || found == options.Query || options.Query.Any(char.IsUpper) || to.Any(char.IsUpper)) return to;
        var spanish = System.Globalization.CultureInfo.GetCultureInfo("es-ES");
        if (found.Count(char.IsLetter) > 1 && !found.Any(char.IsLower)) return to.ToUpper(spanish);
        return char.IsUpper(found[0]) ? char.ToUpper(to[0], spanish) + to[1..] : to;
    }

    private static bool Holds(PdfContentBounds block, PdfContentBounds zone)
    {
        double x = (zone.Left + zone.Right) / 2, y = (zone.Bottom + zone.Top) / 2;
        return x >= block.Left - 1 && x <= block.Right + 1 && y >= block.Bottom - 1 && y <= block.Top + 1;
    }
}
