using System.Text.Json;
using System.Text.Json.Serialization;
using CalioPdf.Core.Editing;
using KillerPdf.Engine.Documents;

namespace CalioPdf.Core.Overlay;

public enum OverlayKind { Text, Image, Signature, Rectangle, Ellipse, Line, Arrow, Ink, Check, Cross, Dot, Stamp, Highlight, Underline, StrikeOut, Note, Seal,
    Squiggly, Polygon, PolyLine, Cloud, Callout, Distance, Perimeter, Area, Attachment, Angle }

/// <summary>La escala de un plano: cuántas unidades reales son un punto PDF (1/72 de pulgada).</summary>
public sealed record MeasureScale(double PerPoint, string Unit, [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] int Decimals = 2)
{
    /// <summary>El papel tal cual, en milímetros.</summary>
    public static readonly MeasureScale Paper = new(25.4 / 72, "mm", 1);

    /// <summary>Si las dos miden lo mismo, aunque una lo diga en metros y la otra en milímetros.</summary>
    public bool Same(MeasureScale? other) => other is not null && Math.Abs(Millimetres / other.Millimetres - 1) < 1e-3;

    private double Millimetres => PerPoint * Unit switch { "cm" => 10, "m" => 1000, "km" => 1e6, "in" => 25.4, "ft" => 304.8, _ => 1 };
}

/// <summary>La ficha de un objeto añadido: todo lo que hace falta para volver a dibujarlo. Se guarda dentro de la propia
/// anotación, así que se puede seguir editando al reabrir el PDF.</summary>
public sealed record OverlaySpec
{
    // Con «set» y no con «init»: el JSON generado al compilar pone a cero lo que es «init» y no viene en la ficha, y casi ninguna lo trae todo.
    public OverlayKind Kind { get; set; }
    public string Text { get; set; } = "";
    public string Family { get; set; } = "Arial";
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    public bool Underlined { get; set; }
    public double Size { get; set; } = 12;
    /// <summary>Color del texto o del trazo, #RRGGBB.</summary>
    public string Color { get; set; } = "#000000";
    /// <summary>Color de relleno, o null si no lleva.</summary>
    public string? Fill { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)] public double Stroke { get; set; } = 1.5;
    public double Opacity { get; set; } = 1;
    public TextAlign Align { get; set; }
    /// <summary>Trazos (dibujo, línea, firma): puntos de 0 a 1 dentro de la caja, con el origen arriba a la izquierda.</summary>
    public double[][]? Strokes { get; set; }
    /// <summary>Contornos rellenos (firma escrita): órdenes M, L, C y Z con puntos de 0 a 1, como en SVG.</summary>
    public string? Path { get; set; }
    /// <summary>Marcas de texto: cajas x0, y0, x1, y1 en el espacio de usuario PDF.</summary>
    public double[][]? Quads { get; set; }
    /// <summary>Llamada: dónde va el texto dentro de la caja (izquierda, arriba, derecha, abajo, de 0 a 1). El resto es para la línea que señala.</summary>
    public double[]? Frame { get; set; }
    /// <summary>Medidas: la escala con la que se tomó.</summary>
    public MeasureScale? Scale { get; set; }

    public string ToJson() => JsonSerializer.Serialize(this, SpecJson.Default.OverlaySpec);
    public static OverlaySpec? FromJson(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize(json, SpecJson.Default.OverlaySpec) is { } spec && spec.IsSound() ? spec : null; }
        catch (JsonException) { return null; }
    }

    /// <summary>La ficha viene dentro del PDF, y la puede haber escrito cualquiera: si le falta algo de lo que hace falta para dibujarla, o trae medidas sin sentido,
    /// no se usa, y el objeto se trata como el de otro programa.</summary>
    private bool IsSound()
    {
        static bool Ink(string? c) => c is { Length: 7 } && c[0] == '#' && c.AsSpan(1).IndexOfAnyExcept(Hexadecimal) < 0;
        static bool In(double v, double from, double to) => v >= from && v <= to; // con NaN, falso
        static bool Lists(double[][]? all, double limit, Func<int, bool> length) => all is null || all.Length <= 20_000 && all.All(l => l is not null && length(l.Length)) && all.Sum(l => (long)l.Length) <= 2_000_000 && all.All(l => l.All(v => In(v, -limit, limit)));
        // La firma digital no es una anotación nuestra: esa ficha solo puede querer hacerse pasar por una.
        if (!Enum.IsDefined(Kind) || Kind == OverlayKind.Seal || !Enum.IsDefined(Align) || Text is null or { Length: > 100_000 } || Family is null or { Length: > 200 } || Path is { Length: > 2_000_000 }) return false;
        if (!Ink(Color) || Fill is not null && !Ink(Fill) || !In(Size, 0.1, 5000) || !In(Stroke, 0, 1000) || !In(Opacity, 0, 1)) return false;
        if (!Lists(Strokes, 1000, n => n >= 2 && n % 2 == 0) || !Lists(Quads, 1_000_000, n => n == 4) || Frame is not null && !(Frame.Length == 4 && Frame.All(v => In(v, -1000, 1000)))) return false;
        if (Scale is not null && !(In(Scale.PerPoint, 1e-9, 1e9) && Scale.Decimals is >= 0 and <= 10 && Scale.Unit is { Length: <= 20 })) return false;
        if (IsMarkup) return Quads is { Length: > 0 };
        if (IsLine || IsVertices) return Strokes is [{ Length: >= 4 }, ..];
        if (Kind == OverlayKind.Callout) return Strokes is [{ Length: >= 4 }, ..] && Frame is not null;
        return true;
    }

    private static readonly System.Buffers.SearchValues<char> Hexadecimal = System.Buffers.SearchValues.Create("0123456789abcdefABCDEF");

    public bool IsMarkup => Kind is OverlayKind.Highlight or OverlayKind.Underline or OverlayKind.StrikeOut or OverlayKind.Squiggly;
    /// <summary>Al cambiar de tamaño basta con estirar lo ya dibujado.</summary>
    public bool Stretches => Kind is OverlayKind.Image or OverlayKind.Signature;
    public bool IsLine => Kind is OverlayKind.Line or OverlayKind.Arrow or OverlayKind.Distance;
    /// <summary>Se dibuja marcando puntos, uno a uno.</summary>
    public bool IsVertices => Kind is OverlayKind.Polygon or OverlayKind.PolyLine or OverlayKind.Perimeter or OverlayKind.Area or OverlayKind.Angle;
    public bool IsMeasure => Kind is OverlayKind.Distance or OverlayKind.Perimeter or OverlayKind.Area or OverlayKind.Angle;
    /// <summary>Los que llevan un comentario escrito.</summary>
    public bool IsComment => IsMarkup || Kind is OverlayKind.Note or OverlayKind.Attachment;
}

/// <summary>Una anotación del documento. <see cref="Spec"/> es null si la hizo otro programa: entonces solo se mueve o se
/// borra. <see cref="Bounds"/>, en el espacio de usuario PDF.</summary>
public sealed record OverlayItem(int PageIndex, int Index, int ObjectNumber, string Subtype, PdfContentBounds Bounds,
    OverlaySpec? Spec, string Contents, string Author, DateTimeOffset? Modified)
{
    /// <summary>La hizo otro programa: al cambiarla se vuelve a dibujar.</summary>
    public bool Foreign { get; init; }
    /// <summary>Las respuestas, de la más antigua a la más nueva.</summary>
    public IReadOnlyList<CommentReply> Replies { get; init; } = [];
    /// <summary>El último estado de revisión que se le ha puesto.</summary>
    public ReviewState State => Replies.LastOrDefault(r => r.State is not null)?.State ?? ReviewState.None;
    public string Label => Spec?.Kind switch
    {
        OverlayKind.Text => T("Texto"), OverlayKind.Image => T("Imagen"), OverlayKind.Signature => T("Firma"),
        OverlayKind.Rectangle => T("Rectángulo"), OverlayKind.Ellipse => T("Elipse"), OverlayKind.Line => T("Línea"), OverlayKind.Arrow => T("Flecha"),
        OverlayKind.Ink => T("Dibujo"), OverlayKind.Check or OverlayKind.Cross or OverlayKind.Dot => T("Marca"), OverlayKind.Stamp => T("Sello"),
        OverlayKind.Highlight => T("Resaltado"), OverlayKind.Underline => T("Subrayado"), OverlayKind.StrikeOut => T("Tachado"), OverlayKind.Note => T("Nota"), OverlayKind.Seal => T("Firma digital"),
        OverlayKind.Squiggly => T("Subrayado ondulado"), OverlayKind.Polygon => T("Polígono"), OverlayKind.PolyLine => T("Línea quebrada"), OverlayKind.Cloud => T("Nube"), OverlayKind.Callout => T("Llamada"),
        OverlayKind.Distance => T("Distancia"), OverlayKind.Perimeter => T("Perímetro"), OverlayKind.Area => T("Área"), OverlayKind.Angle => T("Ángulo"), OverlayKind.Attachment => T("Fichero adjunto"),
        _ => Subtype switch
        {
            "Text" => T("Nota"), "FreeText" => T("Texto"), "Highlight" => T("Resaltado"), "Underline" => T("Subrayado"), "StrikeOut" => T("Tachado"),
            "Squiggly" => T("Subrayado ondulado"), "Stamp" => T("Sello"), "Ink" => T("Dibujo"), "Square" => T("Rectángulo"), "Circle" => T("Elipse"),
            "Line" => T("Línea"), "FileAttachment" => T("Fichero adjunto"), "Polygon" or "PolyLine" => T("Polígono"), _ => Subtype
        }
    };
}

public enum ReviewState { None, Accepted, Rejected, Cancelled, Completed }

/// <summary>Una respuesta a un comentario. Con <see cref="State"/>, lo que hace es cambiarle el estado.</summary>
public sealed record CommentReply(string Author, string Text, DateTimeOffset? Modified, ReviewState? State);
