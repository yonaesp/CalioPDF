using System.Text.Json;
using System.Text.Json.Serialization;
using CalioPdf.Core.Editing;
using KillerPdf.Engine.Documents;

namespace CalioPdf.Core.Overlay;

public enum OverlayKind { Text, Image, Signature, Rectangle, Ellipse, Line, Arrow, Ink, Check, Cross, Dot, Stamp, Highlight, Underline, StrikeOut, Note, Seal,
    Squiggly, Polygon, PolyLine, Cloud, Callout, Distance, Perimeter, Area, Attachment }

/// <summary>La escala de un plano: cuántas unidades reales son un punto PDF (1/72 de pulgada).</summary>
public sealed record MeasureScale(double PerPoint, string Unit, int Decimals = 2)
{
    /// <summary>El papel tal cual, en milímetros.</summary>
    public static readonly MeasureScale Paper = new(25.4 / 72, "mm", 1);
}

/// <summary>La ficha de un objeto añadido: todo lo que hace falta para volver a dibujarlo. Se guarda dentro de la propia
/// anotación, así que se puede seguir editando al reabrir el PDF.</summary>
public sealed record OverlaySpec
{
    public OverlayKind Kind { get; init; }
    public string Text { get; init; } = "";
    public string Family { get; init; } = "Arial";
    public bool Bold { get; init; }
    public bool Italic { get; init; }
    public bool Underlined { get; init; }
    public double Size { get; init; } = 12;
    /// <summary>Color del texto o del trazo, #RRGGBB.</summary>
    public string Color { get; init; } = "#000000";
    /// <summary>Color de relleno, o null si no lleva.</summary>
    public string? Fill { get; init; }
    public double Stroke { get; init; } = 1.5;
    public double Opacity { get; init; } = 1;
    public TextAlign Align { get; init; }
    /// <summary>Trazos (dibujo, línea, firma): puntos de 0 a 1 dentro de la caja, con el origen arriba a la izquierda.</summary>
    public double[][]? Strokes { get; init; }
    /// <summary>Contornos rellenos (firma escrita): órdenes M, L, C y Z con puntos de 0 a 1, como en SVG.</summary>
    public string? Path { get; init; }
    /// <summary>Marcas de texto: cajas x0, y0, x1, y1 en el espacio de usuario PDF.</summary>
    public double[][]? Quads { get; init; }
    /// <summary>Llamada: dónde va el texto dentro de la caja (izquierda, arriba, derecha, abajo, de 0 a 1). El resto es para la línea que señala.</summary>
    public double[]? Frame { get; init; }
    /// <summary>Medidas: la escala con la que se tomó.</summary>
    public MeasureScale? Scale { get; init; }

    private static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        Converters = { new JsonStringEnumConverter() }
    };
    public string ToJson() => JsonSerializer.Serialize(this, Options);
    public static OverlaySpec? FromJson(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<OverlaySpec>(json, Options); }
        catch (JsonException) { return null; }
    }

    public bool IsMarkup => Kind is OverlayKind.Highlight or OverlayKind.Underline or OverlayKind.StrikeOut or OverlayKind.Squiggly;
    /// <summary>Al cambiar de tamaño basta con estirar lo ya dibujado.</summary>
    public bool Stretches => Kind is OverlayKind.Image or OverlayKind.Signature;
    public bool IsLine => Kind is OverlayKind.Line or OverlayKind.Arrow or OverlayKind.Distance;
    /// <summary>Se dibuja marcando puntos, uno a uno.</summary>
    public bool IsVertices => Kind is OverlayKind.Polygon or OverlayKind.PolyLine or OverlayKind.Perimeter or OverlayKind.Area;
    public bool IsMeasure => Kind is OverlayKind.Distance or OverlayKind.Perimeter or OverlayKind.Area;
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
        OverlayKind.Text => "Texto", OverlayKind.Image => "Imagen", OverlayKind.Signature => "Firma",
        OverlayKind.Rectangle => "Rectángulo", OverlayKind.Ellipse => "Elipse", OverlayKind.Line => "Línea", OverlayKind.Arrow => "Flecha",
        OverlayKind.Ink => "Dibujo", OverlayKind.Check or OverlayKind.Cross or OverlayKind.Dot => "Marca", OverlayKind.Stamp => "Sello",
        OverlayKind.Highlight => "Resaltado", OverlayKind.Underline => "Subrayado", OverlayKind.StrikeOut => "Tachado", OverlayKind.Note => "Nota", OverlayKind.Seal => "Firma digital",
        OverlayKind.Squiggly => "Subrayado ondulado", OverlayKind.Polygon => "Polígono", OverlayKind.PolyLine => "Línea quebrada", OverlayKind.Cloud => "Nube", OverlayKind.Callout => "Llamada",
        OverlayKind.Distance => "Distancia", OverlayKind.Perimeter => "Perímetro", OverlayKind.Area => "Área", OverlayKind.Attachment => "Fichero adjunto",
        _ => Subtype switch
        {
            "Text" => "Nota", "FreeText" => "Texto", "Highlight" => "Resaltado", "Underline" => "Subrayado", "StrikeOut" => "Tachado",
            "Squiggly" => "Subrayado ondulado", "Stamp" => "Sello", "Ink" => "Dibujo", "Square" => "Rectángulo", "Circle" => "Elipse",
            "Line" => "Línea", "FileAttachment" => "Fichero adjunto", "Polygon" or "PolyLine" => "Polígono", _ => Subtype
        }
    };
}

public enum ReviewState { None, Accepted, Rejected, Cancelled, Completed }

/// <summary>Una respuesta a un comentario. Con <see cref="State"/>, lo que hace es cambiarle el estado.</summary>
public sealed record CommentReply(string Author, string Text, DateTimeOffset? Modified, ReviewState? State);
