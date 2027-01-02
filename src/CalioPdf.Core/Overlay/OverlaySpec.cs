using System.Text.Json;
using System.Text.Json.Serialization;
using CalioPdf.Core.Editing;
using KillerPdf.Engine.Documents;

namespace CalioPdf.Core.Overlay;

// Los nombres no se cambian: van escritos en la ficha de cada PDF.
public enum OverlayKind { Text, Image, Signature, Rectangle, Ellipse, Line, Arrow, Ink, Check, Cross, Dot, Stamp, Highlight, Underline, StrikeOut, Note, Seal,
    Squiggly, Polygon, PolyLine, Cloud, Callout, Distance, Perimeter, Area, Attachment, Angle, Count, Circle, Number }

/// <summary>Cómo va el trazo. Sin nada, seguido. «Eje» es el de raya y punto.</summary>
public enum LineDash { Dashes, Dots, Axis }

/// <summary>En qué acaba una línea.</summary>
public enum LineEnd { None, Arrow, Open, Dot, Bar }

/// <summary>El rayado de una forma.</summary>
public enum Hatching { Rising, Falling, Crossed, Level, Upright }

/// <summary>La escala de un plano: cuántas unidades reales son un punto PDF (1/72 de pulgada).</summary>
public sealed record MeasureScale(double PerPoint, string Unit, [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] int Decimals = 2)
{
    /// <summary>El papel tal cual, en milímetros.</summary>
    public static readonly MeasureScale Paper = new(25.4 / 72, "mm", 1);

    /// <summary>Si las dos miden lo mismo, aunque una lo diga en metros y la otra en milímetros.</summary>
    public bool Same(MeasureScale? other) => other is not null && Math.Abs(Millimetres / other.Millimetres - 1) < 1e-3;

    private double Millimetres => PerPoint * Size(Unit);
    /// <summary>Los milímetros que tiene una unidad.</summary>
    public static double Size(string unit) => unit switch { "cm" => 10, "m" => 1000, "km" => 1e6, "in" => 25.4, "ft" => 304.8, _ => 1 };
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
    /// <summary>El interlineado de un texto: 1, el normal.</summary>
    public double? Leading { get; set; }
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
    /// <summary>Área: los huecos que se le restan, cada uno con sus puntos, como en <see cref="Strokes"/>.</summary>
    public double[][]? Holes { get; set; }
    /// <summary>Medidas: la altura de la pared o el espesor, en la unidad de la escala.</summary>
    public double? Height { get; set; }
    /// <summary>Medidas: la pendiente, en %. Lo que se ve en planta mide más en la realidad.</summary>
    public double? Slope { get; set; }
    /// <summary>Medidas: la partida del presupuesto a la que va, y lo que cuesta cada unidad.</summary>
    public string? Item { get; set; }
    public double? Price { get; set; }
    /// <summary>Medidas: el centro del rótulo, de 0 a 1 dentro de la caja, si se ha movido a mano.</summary>
    public double[]? LabelAt { get; set; }
    /// <summary>Recuento: con qué se marca cada uno. Sin nada, un punto.</summary>
    public OverlayKind? Symbol { get; set; }
    public LineDash? Dash { get; set; }
    /// <summary>Línea, flecha y línea quebrada: en qué empieza y en qué acaba. Sin nada, lo de siempre: una flecha acaba en punta, y una línea no.</summary>
    public LineEnd? Tail { get; set; }
    public LineEnd? Head { get; set; }
    public Hatching? Hatch { get; set; }
    /// <summary>Marca numerada: lo que va delante del número. Las que lo tienen igual son la misma serie.</summary>
    public string? Prefix { get; set; }
    /// <summary>Las que llevan el mismo se eligen y se mueven juntas.</summary>
    public string? Group { get; set; }
    /// <summary>Los cuartos de vuelta que tenía la página al hacerlo: sus puntos van de 0 a 1 en la caja tal como se veía. Las fichas de antes de la 1.5.0 no lo traen.</summary>
    public int? Turn { get; set; }

    /// <summary>La misma ficha con la página en otra postura. Sin esto, al girar una página ya medida se cambiaban el largo y el ancho, y la medida salía mal.</summary>
    public OverlaySpec Framed(int rotation)
    {
        int quarters = ((rotation - (Turn ?? rotation)) % 4 + 4) % 4;
        if (quarters == 0) return Turn is null ? this : this with { Turn = rotation };
        (double X, double Y) At(double x, double y) => quarters switch { 1 => (1 - y, x), 2 => (1 - x, 1 - y), _ => (y, 1 - x) };
        double[] Points(double[] of)
        {
            var made = (double[])of.Clone();
            for (int i = 0; i + 1 < of.Length; i += 2) (made[i], made[i + 1]) = At(of[i], of[i + 1]);
            return made;
        }
        double[]? box = Frame is { Length: 4 } f ? Points(f) : null;
        return this with
        {
            Turn = rotation, Strokes = Strokes is null ? null : [.. Strokes.Select(Points)], Holes = Holes is null ? null : [.. Holes.Select(Points)], LabelAt = LabelAt is null ? null : Points(LabelAt),
            Frame = box is null ? Frame : [Math.Min(box[0], box[2]), Math.Min(box[1], box[3]), Math.Max(box[0], box[2]), Math.Max(box[1], box[3])]
        };
    }

    /// <summary>Un cambio pedido mirando la ficha <paramref name="was"/>, puesto sobre la que hay ahora: de esta solo se cambia lo que se pidió. Sin esto, dar color a una nota recién escrita le quitaba el texto.</summary>
    public OverlaySpec Onto(OverlaySpec was, OverlaySpec latest)
    {
        T Pick<T>(Func<OverlaySpec, T> of) => EqualityComparer<T>.Default.Equals(of(this), of(was)) ? of(latest) : of(this);
        return latest with
        {
            Kind = Pick(s => s.Kind), Text = Pick(s => s.Text), Family = Pick(s => s.Family), Bold = Pick(s => s.Bold), Italic = Pick(s => s.Italic), Underlined = Pick(s => s.Underlined), Size = Pick(s => s.Size),
            Color = Pick(s => s.Color), Fill = Pick(s => s.Fill), Stroke = Pick(s => s.Stroke), Opacity = Pick(s => s.Opacity), Align = Pick(s => s.Align), Leading = Pick(s => s.Leading), Strokes = Pick(s => s.Strokes),
            Path = Pick(s => s.Path), Quads = Pick(s => s.Quads), Frame = Pick(s => s.Frame), Scale = Pick(s => s.Scale), Holes = Pick(s => s.Holes), Height = Pick(s => s.Height), Slope = Pick(s => s.Slope),
            Item = Pick(s => s.Item), Price = Pick(s => s.Price), LabelAt = Pick(s => s.LabelAt), Symbol = Pick(s => s.Symbol), Dash = Pick(s => s.Dash), Tail = Pick(s => s.Tail), Head = Pick(s => s.Head),
            Hatch = Pick(s => s.Hatch), Prefix = Pick(s => s.Prefix), Group = Pick(s => s.Group), Turn = Pick(s => s.Turn)
        };
    }

    /// <summary>En qué empieza y en qué acaba, con lo de siempre ya puesto.</summary>
    [JsonIgnore] public (LineEnd Tail, LineEnd Head) Ends => HasEnds ? (Tail ?? LineEnd.None, Head ?? (Kind == OverlayKind.Arrow ? LineEnd.Arrow : LineEnd.None)) : default;
    [JsonIgnore] public bool HasEnds => Kind is OverlayKind.Line or OverlayKind.Arrow or OverlayKind.PolyLine;
    [JsonIgnore] public bool HasHatch => Kind is OverlayKind.Rectangle or OverlayKind.Ellipse or OverlayKind.Circle or OverlayKind.Polygon or OverlayKind.Cloud or OverlayKind.Area;
    [JsonIgnore] public bool HasDash => HasEnds || HasHatch || Kind is OverlayKind.Ink or OverlayKind.Perimeter;

    /// <summary>La misma medida con otra escala. Si cambia la unidad, la altura y el precio pasan a la nueva: 2,50 m son 250 cm.</summary>
    /// <param name="unit">En qué unidad están la altura y el precio, si la ficha aún no tiene escala.</param>
    public OverlaySpec Rescaled(MeasureScale to, string? unit = null)
    {
        double times = MeasureScale.Size(Scale?.Unit ?? unit ?? to.Unit) / MeasureScale.Size(to.Unit);
        if (Math.Abs(times - 1) < 1e-9) return this with { Scale = to };
        int power = Kind == OverlayKind.Count ? 0 : (Kind is OverlayKind.Area or OverlayKind.Circle ? 2 : 1) + (Height > 0 ? 1 : 0);
        return this with { Scale = to, Height = Height is { } high ? Math.Round(high * times, 9) : null, Price = Price is { } each ? each / Math.Pow(times, power) : null };
    }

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
        if (!Lists(Holes, 1000, n => n >= 6 && n % 2 == 0) || Holes is not null && (Holes.Length > 500 || Holes.Sum(l => l.Length) + (Strokes?.FirstOrDefault()?.Length ?? 0) > 2 * Takeoff.MostPoints)) return false;
        if (Leading is { } leading && !In(leading, 0.5, 4)) return false;
        if (Height is { } high && !In(high, 0, 1e9) || Slope is { } slope && !In(slope, 0, 1e5) || Price is { } price && !In(price, 0, 1e12) || Item is { Length: > 200 }) return false;
        if (LabelAt is not null && !(LabelAt.Length == 2 && LabelAt.All(v => In(v, -1000, 1000))) || Symbol is { } symbol && !Symbols.Contains(symbol)) return false;
        static bool Known<T>(T? v) where T : struct, Enum => v is null || Enum.IsDefined(v.Value);
        if (!Known(Dash) || !Known(Tail) || !Known(Head) || !Known(Hatch) || Prefix is { Length: > 20 } || Group is { Length: > 64 } || Turn is < 0 or > 3) return false;
        if (Kind == OverlayKind.Number) return Text.Length is > 0 and <= 40;
        if (IsMarkup) return Quads is { Length: > 0 };
        if (Kind == OverlayKind.Count) return Strokes is [{ Length: >= 2 and <= 2 * MostSymbols }];
        if (IsLine || IsVertices || Kind == OverlayKind.Circle) return Strokes is [{ Length: >= 4 }, ..];
        if (Kind == OverlayKind.Callout) return Strokes is [{ Length: >= 4 }, ..] && Frame is not null;
        return true;
    }

    private static readonly System.Buffers.SearchValues<char> Hexadecimal = System.Buffers.SearchValues.Create("0123456789abcdefABCDEF");

    /// <summary>Con lo que se puede marcar cada cosa contada.</summary>
    public static IReadOnlyList<OverlayKind> Symbols { get; } = [OverlayKind.Dot, OverlayKind.Check, OverlayKind.Cross, OverlayKind.Rectangle, OverlayKind.Ellipse];
    /// <summary>Lo más que se cuenta en un solo recuento.</summary>
    public const int MostSymbols = 10_000;

    public bool IsMarkup => Kind is OverlayKind.Highlight or OverlayKind.Underline or OverlayKind.StrikeOut or OverlayKind.Squiggly;
    /// <summary>Al cambiar de tamaño basta con estirar lo ya dibujado.</summary>
    public bool Stretches => Kind is OverlayKind.Image or OverlayKind.Signature;
    public bool IsLine => Kind is OverlayKind.Line or OverlayKind.Arrow or OverlayKind.Distance;
    /// <summary>Se dibuja marcando puntos, uno a uno.</summary>
    public bool IsVertices => Kind is OverlayKind.Polygon or OverlayKind.PolyLine or OverlayKind.Perimeter or OverlayKind.Area or OverlayKind.Angle or OverlayKind.Count;
    /// <summary>Los puntos que hacen falta para acabarla.</summary>
    public int LeastPoints => Kind switch { OverlayKind.Count => 1, OverlayKind.PolyLine or OverlayKind.Perimeter or OverlayKind.Distance or OverlayKind.Circle => 2, _ => 3 };
    /// <summary>Se cierra: el último punto se une con el primero.</summary>
    public bool IsClosed => Kind is OverlayKind.Polygon or OverlayKind.Area;
    public bool IsMeasure => HasScale || Kind is OverlayKind.Angle or OverlayKind.Count;
    /// <summary>Las medidas que dependen de la escala del plano: un ángulo o un recuento son los mismos con cualquiera.</summary>
    public bool HasScale => Kind is OverlayKind.Distance or OverlayKind.Perimeter or OverlayKind.Area or OverlayKind.Circle;
    /// <summary>Al marcar sus puntos, el puntero se engancha a las líneas del plano. Al contar no: el símbolo va donde se pulsa.</summary>
    public bool Snaps => IsMeasure && Kind != OverlayKind.Count || Kind is OverlayKind.Line or OverlayKind.Arrow or OverlayKind.Rectangle or OverlayKind.Ellipse or OverlayKind.Polygon or OverlayKind.PolyLine or OverlayKind.Cloud;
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
        OverlayKind.Distance => T("Distancia"), OverlayKind.Perimeter => T("Perímetro"), OverlayKind.Area => T("Área"), OverlayKind.Angle => T("Ángulo"), OverlayKind.Count => T("Recuento"), OverlayKind.Number => T("Marca numerada"), OverlayKind.Circle => T("Círculo"), OverlayKind.Attachment => T("Fichero adjunto"),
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
