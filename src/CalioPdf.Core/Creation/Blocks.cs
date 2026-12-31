using CalioPdf.Core.Editing;
using KillerPdf.Engine.Authoring;

namespace CalioPdf.Core.Creation;

/// <summary>Un trozo de texto con su formato.</summary>
public sealed record Run(string Text)
{
    public bool Bold { get; init; }
    public bool Italic { get; init; }
    public bool Strike { get; init; }
    public bool Underline { get; init; }
    public bool Mono { get; init; }
    public string? Color { get; init; }
    public string? Link { get; init; }
    public double Scale { get; init; } = 1;
}

/// <summary>Una pieza del documento. <see cref="Before"/> y <see cref="After"/> son los huecos de arriba y de abajo.</summary>
public abstract record Block
{
    public double Before { get; init; }
    public double After { get; init; } = 6;
}

/// <summary>Un párrafo, un título (<see cref="Heading"/> de 1 a 6) o un punto de una lista (<see cref="Mark"/>).</summary>
public sealed record Words(IReadOnlyList<Run> Runs) : Block
{
    public Words(string text) : this([new Run(text)]) { }
    public double Size { get; init; }
    public bool Bold { get; init; }
    public string? Color { get; init; }
    public TextAlign Align { get; init; }
    public int Heading { get; init; }
    public double Indent { get; init; }
    public string? Mark { get; init; }
    /// <summary>Fondo, a todo lo ancho (código).</summary>
    public string? Fill { get; init; }
    /// <summary>Raya vertical a la izquierda (cita).</summary>
    public string? Bar { get; init; }
    public double Leading { get; init; } = 1.3;
    /// <summary>No se separa de lo que viene detrás.</summary>
    public bool Keep { get; init; }
}

/// <summary>Una tabla, con rayas o sin ellas. Los anchos son proporciones; sin ellos, salen de lo que hay escrito.</summary>
public sealed record Grid(IReadOnlyList<GridRow> Rows) : Block
{
    public IReadOnlyList<double>? Widths { get; init; }
    /// <summary>Filas de cabecera: se repiten en cada página.</summary>
    public int Header { get; init; }
    public string? Lines { get; init; } = "#C9CED6";
    /// <summary>Solo rayas entre filas, sin las verticales.</summary>
    public bool Open { get; init; }
    public double Pad { get; init; } = 4;
}

public sealed record GridRow(IReadOnlyList<GridCell> Cells)
{
    public string? Fill { get; init; }
    /// <summary>La página (desde 0) a la que lleva la fila entera: queda apuntada en <see cref="Composer.Jumps"/>, porque es de otro documento.</summary>
    public int? GoTo { get; init; }
}

public sealed record GridCell(IReadOnlyList<Block> Blocks)
{
    public GridCell(string text, TextAlign align = TextAlign.Left, bool bold = false, string? color = null) : this([new Words(text) { Align = align, Bold = bold, Color = color, After = 0 }]) { }
    public int Span { get; init; } = 1;
    public string? Fill { get; init; }
}

public sealed record Picture(PdfImage Image, double Width, double Height) : Block
{
    public TextAlign Align { get; init; }
    public string Alt { get; init; } = T("Imagen");
}

/// <summary>Un dibujo propio (un código QR, una barra de color): se pinta en una caja con el origen abajo a la izquierda.</summary>
public sealed record Drawing(double Width, double Height, Action<PdfContentStreamBuilder> Draw) : Block
{
    public TextAlign Align { get; init; }
    public string? Alt { get; init; }
}

public sealed record Line(string Color = "#C9CED6", double Width = 0.7) : Block;

public sealed record NewPage : Block;

/// <summary>El papel y la letra.</summary>
public sealed record Sheet
{
    public double Width { get; init; } = 595.28;
    public double Height { get; init; } = 841.89;
    public double Left { get; init; } = 56.7;
    public double Right { get; init; } = 56.7;
    public double Top { get; init; } = 56.7;
    public double Bottom { get; init; } = 56.7;
    public string Family { get; init; } = "Calibri";
    public string Mono { get; init; } = "Consolas";
    public double Size { get; init; } = 11;
    public string Color { get; init; } = "#1A1A1A";
    public string? Title { get; init; }
    public string? Author { get; init; }
    public string Language { get; init; } = Texts.DocumentLanguage;
    /// <summary>Encabezado y pie de cada página: (página, total) → bloques.</summary>
    public Func<int, int, IReadOnlyList<Block>>? Head { get; init; }
    public Func<int, int, IReadOnlyList<Block>>? Foot { get; init; }

    public static (double Width, double Height) Paper(string name, bool landscape = false)
    {
        (double w, double h) = name switch { "a0" => (2383.94, 3370.39), "a1" => (1683.78, 2383.94), "a2" => (1190.55, 1683.78), "a3" => (841.89, 1190.55), "a5" => (419.53, 595.28), "carta" => (612.0, 792.0), "legal" => (612.0, 1008.0), _ => (595.28, 841.89) };
        return landscape ? (h, w) : (w, h);
    }
}
