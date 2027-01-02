using System.Text.Json;
using System.Text.Json.Serialization;
using CalioPdf.Core.Overlay;

namespace CalioPdf.App.Views;

/// <summary>Una firma manuscrita guardada. La de trazos o letra va en <see cref="Spec"/>; la de foto, en un PNG aparte.</summary>
public sealed record SavedSignature(string Id, OverlaySpec Spec, double Aspect, bool HasImage)
{
    [JsonIgnore] public string ImagePath => Path.Combine(Preferences.Folder, "firmas", Id + ".png");
}

/// <summary>Lo que se recuerda entre sesiones, en la carpeta de datos. No sale del equipo.</summary>
public sealed class Preferences
{
    public static string Folder => CrashLog.Folder;
    private static string FilePath => Path.Combine(Folder, "preferencias.json");

    public Dictionary<OverlayKind, OverlaySpec> Defaults { get; set; } = [];
    public List<string> Recent { get; set; } = [];
    /// <summary>De los recientes, los que se quedan siempre arriba.</summary>
    public List<string> Pinned { get; set; } = [];
    /// <summary>Al abrir el programa, los documentos que se quedaron abiertos (<see cref="LeftOpen"/>).</summary>
    public bool Reopen { get; set; }
    /// <summary>Se está abriendo lo de la última vez. Si al arrancar sigue puesto, es que aquello cerró o colgó el programa.</summary>
    public bool Reopening { get; set; }
    public List<LeftOpen> LeftOpen { get; set; } = [];
    /// <summary>El último tamaño de cada cosa que se añade, en puntos. El de un sello, respecto a lo que pide su texto.</summary>
    public Dictionary<OverlayKind, double[]> Sizes { get; set; } = [];
    public List<SavedSignature> Signatures { get; set; } = [];
    /// <summary>Los sellos propios: un texto, o el nombre de una imagen de <see cref="StampsFolder"/>.</summary>
    public List<string> Stamps { get; set; } = [];
    public static string StampsFolder => Path.Combine(Folder, "sellos");
    /// <summary>Lo que hace solo: guardar lo impreso y atender una carpeta.</summary>
    public PrintSaving Printed { get; set; } = new();
    public Watching Watched { get; set; } = new();
    /// <summary>Lo último elegido al imprimir. Ni las páginas ni las copias: eso es de cada vez.</summary>
    public PrintChoices Printing { get; set; } = new();
    public string? LastCertificateFile { get; set; }
    public List<string> FavoriteFonts { get; set; } = [];
    public List<string> RecentFonts { get; set; } = [];
    /// <summary>Por dónde se iba en cada documento, del más reciente al más antiguo. Se borra al quitar la opción.</summary>
    public List<DocPlace> Places { get; set; } = [];
    public bool KeepPlaces { get; set; } = true;
    /// <summary>La lista de resultados, abierta al buscar.</summary>
    public bool SearchList { get; set; }
    /// <summary>El nombre que llevan los comentarios. Vacío: el del usuario del equipo.</summary>
    public string Author { get; set; } = "";
    /// <summary>Lo escrito en las casillas de los formularios, por el nombre de la casilla. Se borra al quitar la opción.</summary>
    public Dictionary<string, List<string>> Written { get; set; } = [];
    public bool KeepWritten { get; set; } = true;
    /// <summary>Los últimos valores de cada herramienta.</summary>
    public Dictionary<string, Dictionary<string, string>> Tools { get; set; } = [];
    /// <summary>Las acciones guardadas: varias herramientas seguidas, con su nombre.</summary>
    public Dictionary<string, List<CalioPdf.Core.Tools.BatchStep>> Actions { get; set; } = [];
    /// <summary>En «Editar», los recuadros de todos los textos e imágenes. Sin ellos solo se marca lo que hay bajo el ratón.</summary>
    public bool ShowOutlines { get; set; } = true;
    /// <summary>El marco, según hacia dónde se arrastra, como en AutoCAD. Si no, manda la tecla Ctrl.</summary>
    public bool FrameByDirection { get; set; }
    /// <summary>Elegir herramientas con una sola tecla: H, V, T… Apagado de fábrica, como en Acrobat: una letra tecleada fuera de sitio cambiaba de herramienta. Hasta la 1.5.0 se
    /// llamaba SingleKeys y estaba encendido sin que nadie lo eligiera; por eso no se hereda.</summary>
    public bool LetterTools { get; set; }
    /// <summary>Ya se ha dicho que eso existe y dónde se enciende.</summary>
    public bool LettersTold { get; set; }
    /// <summary>«claro», «oscuro» o «sistema» (el que tenga el equipo).</summary>
    public string Theme { get; set; } = "claro";
    /// <summary>El idioma de la app; vacío, el del equipo. Vale desde que se vuelve a abrir.</summary>
    public string Language { get; set; } = "";
    public bool Night { get; set; }
    /// <summary>El panel derecho, abierto en las ventanas anchas.</summary>
    public bool ToolsPanel { get; set; } = true;
    /// <summary>Y en las estrechas, plegado, salvo que se deje abierto.</summary>
    public bool ToolsPanelSmall { get; set; }
    /// <summary>Ya se ha ofrecido para abrir los PDF. Se pregunta una sola vez.</summary>
    public bool DefaultOffered { get; set; }
    /// <summary>La escala con la que se mide en los planos.</summary>
    public MeasureScale Scale { get; set; } = MeasureScale.Paper;
    public bool Grid { get; set; }
    /// <summary>Lo que se escribió debajo del último sello: n, el nombre; f, la fecha; h, la hora; d, el documento.</summary>
    public string StampBelow { get; set; } = "";
    /// <summary>La separación de la cuadrícula, en milímetros.</summary>
    public double GridStep { get => _gridStep; set => _gridStep = value is >= 1 and <= 200 ? value : 10; }
    private double _gridStep = 10;
    /// <summary>Al mover o estirar algo, se engancha a las guías y a los bordes de lo demás.</summary>
    public bool SnapObjects { get; set; } = true;
    /// <summary>Al medir, el puntero se engancha a las líneas del plano.</summary>
    public bool Magnet { get; set; } = true;
    /// <summary>Pinta de azul las casillas que se rellenan.</summary>
    public bool FieldHighlight { get; set; } = true;
    public bool Rulers { get; set; }
    /// <summary>La última carpeta en la que se buscó.</summary>
    public string? SearchFolder { get; set; }
    /// <summary>Mirar una vez al día si hay una versión nueva, y avisar.</summary>
    public bool UpdateNotices { get; set; } = true;
    public DateTime UpdateChecked { get; set; }
    /// <summary>La versión a la que se dijo «Ahora no», y cuándo.</summary>
    public string? UpdateLater { get; set; }
    public DateTime UpdateLaterSince { get; set; }
    /// <summary>Velocidad de la voz, de −10 a 10.</summary>
    public int VoiceRate { get; set; }

    /// <summary>Las fuentes añadidas desde un fichero, sin instalarlas en Windows.</summary>
    public static string FontsFolder => Path.Combine(Folder, "fuentes");

    /// <summary>Solo el idioma, sin leer lo demás: al arrancar hace falta antes que ningún otro texto.</summary>
    public static string ChosenLanguage()
    {
        try
        {
            if (!File.Exists(FilePath)) return "";
            using var saved = JsonDocument.Parse(File.ReadAllBytes(FilePath));
            return saved.RootElement.ValueKind == JsonValueKind.Object && saved.RootElement.TryGetProperty(nameof(Language), out JsonElement code) && code.ValueKind == JsonValueKind.String ? code.GetString()! : "";
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return ""; }
    }

    public static Preferences Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize(File.ReadAllText(FilePath), AppJson.Default.Preferences) ?? new() : new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(this, AppJson.Default.Preferences));
            File.Move(FilePath + ".tmp", FilePath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { CrashLog.Write(e); }
    }

    public OverlaySpec Default(OverlayKind kind)
    {
        // La escala es del plano que se midió. Hasta la 1.4.1 se guardaba aquí con el aspecto, y las medidas siguientes salían con ella en cualquier otro.
        if (Defaults.TryGetValue(kind, out OverlaySpec? known)) return known with { Kind = kind, Scale = null };
        var spec = new OverlaySpec { Kind = kind };
        return kind switch
        {
            OverlayKind.Distance or OverlayKind.Perimeter or OverlayKind.Area or OverlayKind.Angle or OverlayKind.Circle => spec with { Color = "#C00000", Stroke = 1, Size = 9 },
            OverlayKind.Count => spec with { Color = "#1473E6", Stroke = 1.5, Size = 12 },
            OverlayKind.Number => spec with { Color = "#C00000", Fill = "#FFFFFF", Stroke = 1.5, Size = 11, Bold = true },
            OverlayKind.Callout => spec with { Color = "#C00000", Fill = "#FFFFFF", Stroke = 1, Size = 11 },
            OverlayKind.Rectangle or OverlayKind.Ellipse or OverlayKind.Line or OverlayKind.Arrow or OverlayKind.Polygon or OverlayKind.PolyLine or OverlayKind.Cloud => spec with { Color = "#C00000", Stroke = 2 },
            OverlayKind.Ink => spec with { Color = "#1473E6", Stroke = 2 },
            OverlayKind.Check => spec with { Color = "#1B7F3B" },
            OverlayKind.Cross => spec with { Color = "#C00000" },
            OverlayKind.Stamp => spec with { Color = "#C00000", Bold = true },
            OverlayKind.Highlight => spec with { Color = "#FFD400" },
            OverlayKind.Underline => spec with { Color = "#1B7F3B" },
            OverlayKind.StrikeOut => spec with { Color = "#C00000" },
            OverlayKind.Note => spec with { Color = "#FFD400" },
            OverlayKind.Signature => spec with { Color = "#14306E", Stroke = 2 },
            _ => spec
        };
    }

    /// <summary>El estilo que se acaba de usar es el del siguiente objeto del mismo tipo (sin su texto ni sus trazos).</summary>
    public void Remember(OverlaySpec spec)
    {
        if (spec.Kind is OverlayKind.Image or OverlayKind.Signature or OverlayKind.Seal) return;
        // El fondo de un texto no se hereda: casi siempre es para ese texto.
        // De una medida, solo su aspecto: la escala, la partida o la altura son de ese documento (DocTab.Carried).
        OverlaySpec style = spec with { Text = "", Strokes = null, Path = null, Quads = null, Scale = null, Holes = null, LabelAt = null, Item = null, Price = null, Height = null, Slope = null, Group = null, Turn = null, Fill = spec.Kind == OverlayKind.Text ? null : spec.Fill };
        if (Defaults.TryGetValue(spec.Kind, out OverlaySpec? known) && known == style) return;
        Defaults[spec.Kind] = style;
        Save();
    }

    public void RememberSize(OverlayKind kind, double width, double height)
    {
        double[] size = [Math.Round(width, 2), Math.Round(height, 2)];
        if (Sizes.TryGetValue(kind, out double[]? known) && known.SequenceEqual(size)) return;
        Sizes[kind] = size;
        Save();
    }

    public void AddRecent(string path)
    {
        Recent.RemoveAll(r => r.Equals(path, StringComparison.OrdinalIgnoreCase));
        Recent.Insert(0, path);
        if (Recent.Count > 12) Recent.RemoveRange(12, Recent.Count - 12);
        Pinned.RemoveAll(p => p.Length == 0);
        Save();
    }
}

/// <summary>Lo que se recuerda del diálogo de imprimir. <see cref="Paper"/>: vacío, según la página; si no, el nombre del papel.</summary>
public sealed record PrintChoices
{
    public string Paper { get; init; } = "";
    /// <summary>De fábrica, un plano A3 en papel A3 sale a su tamaño: ajustado a los márgenes perdería la escala.</summary>
    public CalioPdf.Core.Printing.PrintSetup Setup { get; init; } = new() { Size = CalioPdf.Core.Printing.PrintSize.Shrink };
    public CalioPdf.Core.Printing.PrintSides? Sides { get; init; }
    public CalioPdf.Core.Printing.PrintInk Ink { get; init; }
    public bool Gray { get; init; }
    public int Dpi { get; init; } = 300;
    public bool AsImage { get; init; }
}

/// <summary>Por dónde se iba en un documento: la página (con decimales, a media página), cómo se veía y con qué escala se medía. De lo que dice, nada.</summary>
/// <param name="Scale">La que se ha puesto a mano para todo el documento.</param>
/// <param name="Pages">Las puestas a mano para una sola página. Hasta la 1.4.1 no estaba, y <paramref name="Scale"/> podía ser la primera que traía el plano.</param>
public sealed record DocPlace(string Path, double At, double Zoom, bool FitWidth, bool FitPage, MeasureScale? Scale, PageScale[]? Pages = null)
{
    // El de fábrica compara la lista por su dirección, y siempre diría que ha cambiado.
    public bool Equals(DocPlace? other) => other is not null && (Path, At, Zoom, FitWidth, FitPage, Scale) == (other.Path, other.At, other.Zoom, other.FitWidth, other.FitPage, other.Scale)
        && (Pages is null ? other.Pages is null : other.Pages is not null && Pages.SequenceEqual(other.Pages));
    public override int GetHashCode() => HashCode.Combine(Path, At, Zoom);
}

public sealed record PageScale(int Page, MeasureScale Scale);
