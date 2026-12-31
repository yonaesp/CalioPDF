using KillerPdf.Engine.Fonts;

namespace CalioPdf.Core.Fonts;

/// <summary>De dónde sale la letra del texto nuevo, de mejor a peor.</summary>
public enum FontMatch
{
    /// <summary>La fuente que ya usa el PDF, sin tocarla (la pone el motor).</summary>
    Original,
    /// <summary>El programa incrustado en el PDF, vuelto a usar: la misma letra exacta.</summary>
    Embedded,
    /// <summary>La misma fuente, instalada en el equipo.</summary>
    Installed,
    /// <summary>Otra fuente con las mismas medidas (Carlito por Calibri, Liberation por Arial…).</summary>
    MetricCompatible,
    /// <summary>Una del mismo estilo (con o sin remate, monoespaciada).</summary>
    Similar
}

public sealed record ResolvedFont(TrueTypeFont Font, FontMatch Match, string Family, string Description)
{
    public static string Label(FontMatch match) => match switch
    {
        FontMatch.Original => T("fuente original"),
        FontMatch.Embedded => T("fuente original (incrustada)"),
        FontMatch.Installed => T("misma fuente, instalada"),
        FontMatch.MetricCompatible => T("equivalente de mismas medidas"),
        _ => T("fuente parecida")
    };
}

/// <summary>Qué se pide: la fuente de la línea o párrafo de origen y el texto que tiene que poder escribir.</summary>
public readonly record struct FontRequest(string PdfFontName, bool Bold, bool Italic, string Text, string ProgramName = "");

/// <summary>Elige la mejor fuente para escribir texto nuevo en lugar de otro. Orden: el programa incrustado
/// (si tiene todas las letras), la misma fuente instalada, una de mismas medidas, una parecida y, al final,
/// las Liberation que trae el motor.</summary>
public sealed partial class FontResolver(SystemFontIndex system)
{
    public SystemFontIndex Fonts { get; } = system;

    /// <summary>Las familias instaladas, para el desplegable de fuentes.</summary>
    public IReadOnlyList<string> Families => _families ??= [.. Fonts.Faces.Select(f => f.Info.Family)
        .Where(f => f.Length > 0 && f[0] is not ('.' or '@')).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase)];
    private IReadOnlyList<string>? _families;

    /// <summary>Todo lo que se puede elegir: las familias, y sus pesos y anchos poco corrientes por separado.</summary>
    public IReadOnlyList<FontChoice> Choices => _choices ??= FontChoice.From(Fonts.Faces);
    private IReadOnlyList<FontChoice>? _choices;

    /// <summary>Añade una fuente de un fichero. Devuelve su nombre, o null si no es una fuente que se pueda usar.</summary>
    public string? Add(string file)
    {
        var faces = Fonts.Add(file);
        (_families, _choices) = (null, null);
        return faces.FirstOrDefault(f => Fonts.Load(f) is { EmbeddingAllowed: true })?.Info.Family;
    }

    /// <summary>La cara instalada de una fuente de <see cref="Choices"/> con ese estilo, o la que más se acerque.</summary>
    public IEnumerable<SystemFontFace> FacesOf(string name, bool bold, bool italic)
    {
        string key = FontNames.Normalize(name);
        FontChoice? choice = Choices.FirstOrDefault(c => c.Key == key);
        string family = choice is null ? key : FontNames.Normalize(choice.Family);
        int width = choice?.Width ?? 5, own = choice?.Weight ?? 400, weight = bold ? Math.Max(700, own) : own;
        return Fonts.Faces.Where(f => f.FamilyKey == family)
            .OrderBy(f => (f.Info.Italic == italic ? 0 : 1000) + Math.Abs(f.Info.Width - width) * 2000 + Math.Abs(f.Info.Weight - weight));
    }

    /// <summary>Una fuente instalada con un estilo. Si no tiene ese estilo, la cara que más se acerque.</summary>
    public ResolvedFont? Find(string family, bool bold, bool italic, string text)
    {
        foreach (SystemFontFace face in FacesOf(family, bold, italic))
            if (Usable(face, text) is { } font) return new ResolvedFont(font, FontMatch.Installed, face.Info.Family, face.Info.FullName);
        return null;
    }

    /// <param name="exactStyle">La negrita y la cursiva son las pedidas, aunque el nombre o el PDF digan otra cosa.</param>
    public ResolvedFont? Resolve(FontRequest request, EmbeddedFonts? embedded, bool allowEmbedded = true, bool exactStyle = false)
    {
        // El nombre del recurso a veces no dice nada («F3», «CIDFont+F2», «TT1»): entonces manda el que el programa
        // incrustado se da a sí mismo. Se prueban los dos, el más informativo primero.
        var names = new List<string>();
        if (request.ProgramName.Length > 0 && IsGeneric(request.PdfFontName)) names.Add(request.ProgramName);
        names.Add(request.PdfFontName);
        if (request.ProgramName.Length > 0 && !names.Contains(request.ProgramName)) names.Add(request.ProgramName);
        var parsedNames = names.Select(FontNames.Parse).Where(p => p.FamilyKey.Length > 0).ToList();
        if (parsedNames.Count == 0) parsedNames.Add(FontNames.Parse(request.PdfFontName));
        ParsedFontName parsed = parsedNames[0];
        EmbeddedFont? described = embedded?.Find(request.PdfFontName);
        bool bold = request.Bold || parsedNames.Any(p => p.Bold) || described?.ForceBold == true;
        bool italic = request.Italic || parsedNames.Any(p => p.Italic) || described?.Italic == true;
        if (exactStyle) (bold, italic) = (request.Bold, request.Italic);
        string displayFamily = InstalledFamilyName(parsed.FamilyKey) ?? parsed.Family;

        // 1. El programa incrustado, si es TrueType/OpenType y tiene todas las letras del texto nuevo.
        if (allowEmbedded && embedded?.LoadProgram(request.PdfFontName) is { } program && program.EmbeddingAllowed
            && Covers(program, request.Text, strict: true))
            return new ResolvedFont(program, FontMatch.Embedded, displayFamily, parsed.WithoutSubset);

        // 2. La misma fuente instalada: primero por nombre PostScript exacto, luego por familia y estilo.
        foreach (ParsedFontName name in parsedNames)
        {
            foreach (SystemFontFace face in Fonts.Faces.Where(f => !exactStyle && f.Key == name.FullKey))
                if (Usable(face, request.Text) is { } font)
                    return new ResolvedFont(font, FontMatch.Installed, face.Info.Family, face.Info.FullName);
            if (BestFace(name.FamilyKey, bold, italic, request.Text) is { } same)
                return new ResolvedFont(same.Font, FontMatch.Installed, same.Face.Info.Family, same.Face.Info.FullName);
        }

        // 3. Una de mismas medidas. Helvetica → Arial, Times → Times New Roman y Courier → Courier New cuentan como la misma.
        foreach (ParsedFontName name in parsedNames)
            if (FontNames.MetricCompatible.TryGetValue(name.FamilyKey, out string[]? aliases))
                foreach (string alias in aliases)
                    if (BestFace(alias, bold, italic, request.Text) is { } compatible)
                    {
                        bool standard = name.FamilyKey is "helvetica" or "times" or "timesroman" or "courier"
                            && alias is "arial" or "timesnewroman" or "couriernew";
                        return new ResolvedFont(compatible.Font, standard ? FontMatch.Installed : FontMatch.MetricCompatible,
                            compatible.Face.Info.Family, compatible.Face.Info.FullName);
                    }

        // 4. Una parecida.
        bool mono = described?.FixedPitch == true || parsedNames.Any(p => FontNames.LooksMono(p.FamilyKey));
        bool serif = !mono && (described?.Serif == true || parsedNames.Any(p => FontNames.LooksSerif(p.FamilyKey)));
        string[] generic = mono ? FontNames.GenericMono : serif ? FontNames.GenericSerif : FontNames.GenericSans;
        foreach (string alias in generic)
            if (BestFace(alias, bold, italic, request.Text) is { } similar)
                return new ResolvedFont(similar.Font, FontMatch.Similar, similar.Face.Info.Family, similar.Face.Info.FullName);

        // 5. Las que trae el motor.
        string kind = mono ? "Mono" : serif ? "Serif" : "Sans";
        if (SystemFontIndex.BundledLiberation(kind, bold, italic) is { } bundled && Covers(bundled, request.Text))
            return new ResolvedFont(bundled, FontMatch.Similar, $"Liberation {kind}", bundled.PostScriptName);
        return null;
    }

    /// <summary>El nombre de familia instalado que corresponde a la clave, para pintar el cuadro de edición.</summary>
    public string? InstalledFamilyName(string familyKey)
    {
        SystemFontFace? face = Fonts.Faces.FirstOrDefault(f => f.FamilyKey == familyKey);
        if (face is not null) return face.Info.Family;
        if (FontNames.MetricCompatible.TryGetValue(familyKey, out string[]? aliases))
            foreach (string alias in aliases)
                if (Fonts.Faces.FirstOrDefault(f => f.FamilyKey == alias) is { } compatible) return compatible.Info.Family;
        return null;
    }

    /// <summary>El nombre de la familia tal como se conoce: el de la instalada si es la misma, y si no, el que trae el PDF.</summary>
    public string TrueName(ParsedFontName parsed) => Fonts.Faces.FirstOrDefault(f => f.FamilyKey == parsed.FamilyKey)?.Info.Family ?? Readable(parsed.Family);

    /// <summary>«TimesNewRomanPSMT» → «Times New Roman».</summary>
    private static string Readable(string family)
    {
        foreach (string ending in new[] { "PSMT", "MT", "PS" })
            if (family.Length > ending.Length + 2 && family.EndsWith(ending, StringComparison.Ordinal)) { family = family[..^ending.Length]; break; }
        return WordStart().Replace(family, " ").Trim();
    }

    [System.Text.RegularExpressions.GeneratedRegex("(?<=[a-z])(?=[A-Z])")]
    private static partial System.Text.RegularExpressions.Regex WordStart();

    private (SystemFontFace Face, TrueTypeFont Font)? BestFace(string familyKey, bool bold, bool italic, string text)
    {
        int wantWeight = bold ? 700 : 400;
        foreach (SystemFontFace face in Fonts.Faces
                     .Where(f => f.FamilyKey == familyKey)
                     .OrderBy(f => (f.Info.Italic == italic ? 0 : 1000) + Math.Abs(f.Info.Width - 5) * 300 + Math.Abs(f.Info.Weight - wantWeight)))
        {
            // Una cara de peso o inclinación muy distinta no vale como «la misma».
            if (face.Info.Italic != italic || Math.Abs(face.Info.Weight - wantWeight) > 250) continue;
            if (Usable(face, text) is { } font) return (face, font);
        }
        return null;
    }

    private TrueTypeFont? Usable(SystemFontFace face, string text)
    {
        TrueTypeFont? font = Fonts.Load(face);
        return font is not null && font.EmbeddingAllowed && Covers(font, text) ? font : null;
    }

    /// <summary>True si la fuente puede dibujar todo el texto: cada letra tiene glifo y el glifo tiene trazo.
    /// <paramref name="strict"/> exige poder comprobar el trazo (para subconjuntos incrustados).</summary>
    public static bool Covers(TrueTypeFont font, string text, bool strict = false)
    {
        foreach (System.Text.Rune rune in text.EnumerateRunes())
        {
            if (System.Text.Rune.IsWhiteSpace(rune) || System.Text.Rune.IsControl(rune)) continue;
            ushort glyph = font.GetGlyphId(rune.Value);
            if (glyph == 0) return false;
            bool? ink = GlyphOutlines.HasOutline(font, glyph);
            if (ink == false || ink is null && strict) return false;
        }
        return true;
    }

    // Nombres de recurso sin información («F1», «TT0», «Font12»): manda el nombre del programa incrustado.
    public static bool IsGeneric(string name)
    {
        string bare = FontNames.Normalize(name);
        return bare.Length <= 4 || GenericName().IsMatch(bare) || bare is "unknown" or "allandnone";
    }

    [System.Text.RegularExpressions.GeneratedRegex("^(cidfont)?(f|tt|t1|t3|c|r|font|ft)[0-9]+[a-z]?$")]
    private static partial System.Text.RegularExpressions.Regex GenericName();
}
