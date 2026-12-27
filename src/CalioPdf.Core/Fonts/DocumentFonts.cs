using KillerPdf.Engine.Fonts;

namespace CalioPdf.Core.Fonts;

/// <summary>Las fuentes que ha llevado un documento desde que se abrió, aunque ya no las use ningún texto. Se escribe con el
/// programa que trae el PDF: la misma letra exacta, sin tenerla instalada.</summary>
public sealed class DocumentFonts(FontResolver fonts, object engineLock)
{
    /// <param name="Program">El programa incrustado, si se puede volver a usar para escribir (TrueType u OpenType).</param>
    public sealed record Face(string PdfName, string Family, string FamilyKey, bool Bold, bool Italic, bool Embedded, Lazy<TrueTypeFont?> Program);

    private readonly List<Face> _faces = [];
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);

    public IReadOnlyList<string> Families
    {
        get { lock (_faces) return [.. _faces.Select(f => f.Family).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase)]; }
    }

    /// <summary>Apunta las que no conocía. Con el cerrojo del motor cogido.</summary>
    public void Learn(EmbeddedFonts embedded)
    {
        lock (_faces)
            foreach (EmbeddedFont font in embedded.All)
            {
                if (!_seen.Add(font.Name)) continue;
                string name = font.Name;
                // «CIDFont+F1» no dice nada: manda el nombre que se da el propio programa.
                if (FontResolver.IsGeneric(name))
                    name = embedded.LoadProgram(font.Name)?.PostScriptName ?? "";
                if (name.Length == 0 || FontResolver.IsGeneric(name)) continue;
                ParsedFontName parsed = FontNames.Parse(name);
                if (parsed.FamilyKey.Length == 0) continue;
                _faces.Add(new Face(font.Name, fonts.TrueName(parsed), parsed.FamilyKey, parsed.Bold || font.ForceBold, parsed.Italic || font.Italic,
                    font.Program is not null, new Lazy<TrueTypeFont?>(() => { lock (engineLock) return embedded.LoadProgram(font.Name); })));
            }
    }

    private IEnumerable<Face> Of(string family, bool bold, bool italic)
    {
        lock (_faces) return [.. _faces.Where(f => f.Family.Equals(family, StringComparison.OrdinalIgnoreCase) && f.Bold == bold && f.Italic == italic)];
    }

    /// <summary>La fuente del documento con ese estilo que tenga todas las letras: un PDF puede traer varios trozos de la misma.</summary>
    public ResolvedFont? Find(string family, bool bold, bool italic, string text)
    {
        foreach (Face face in Of(family, bold, italic))
            if (face.Program.Value is { EmbeddingAllowed: true } font && FontResolver.Covers(font, text, strict: true))
                return new ResolvedFont(font, FontMatch.Embedded, face.Family, FontNames.Parse(face.PdfName).WithoutSubset);
        return null;
    }
}
