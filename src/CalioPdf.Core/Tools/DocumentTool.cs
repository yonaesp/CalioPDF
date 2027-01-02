using System.Globalization;
using CalioPdf.Core.Fonts;

namespace CalioPdf.Core.Tools;

public enum FieldKind { Text, Lines, Number, Check, Choice, Color, Pages, File, Files, Password, Table }

/// <summary>Un dato que pide una herramienta. Los valores viajan como texto (números con punto, casillas «sí»/«no»), para que el
/// formulario, los lotes, la línea de órdenes y las pruebas usen lo mismo.</summary>
public sealed record ToolField(string Key, string Label, FieldKind Kind, string Default = "")
{
    public IReadOnlyList<(string Value, string Text)> Choices { get; init; } = [];
    public double Min { get; init; }
    public double Max { get; init; } = 1000;
    public double Step { get; init; } = 1;
    public string? Hint { get; init; }
    /// <summary>«clave=valor|otro»: el campo solo se enseña si ese otro campo vale eso.</summary>
    public string? When { get; init; }
    public string[] Extensions { get; init; } = [];
    /// <summary>Las columnas de una tabla, con su ancho relativo. Su valor va por líneas, y las celdas separadas por tabuladores; <see cref="Hint"/> dice con qué empieza una fila nueva («||21»).</summary>
    public IReadOnlyList<(string Name, double Width)> Columns { get; init; } = [];
    /// <summary>Un rótulo encima: aquí empieza otro grupo de datos.</summary>
    public string? Section { get; init; }
    /// <summary>Se recuerda para la próxima vez, aunque sea un texto largo o un fichero.</summary>
    public bool Keep { get; init; }
    /// <summary>Una contraseña nueva: se pide dos veces.</summary>
    public bool Twice { get; init; }

    public bool Shown(IReadOnlyDictionary<string, string> values)
    {
        if (When is null) return true;
        string[] parts = When.Split('=', 2);
        return values.TryGetValue(parts[0], out string? now) && parts[1].Split('|').Contains(now);
    }
}

/// <summary>Lo que recibe una herramienta: el PDF y los valores del formulario.</summary>
public sealed class ToolInput(byte[] bytes, string name, IReadOnlyDictionary<string, string> values, FontResolver fonts)
{
    public byte[] Bytes { get; } = bytes;
    /// <summary>El nombre del fichero, con extensión.</summary>
    public string Name { get; } = name;
    public FontResolver Fonts { get; } = fonts;
    public IReadOnlyDictionary<string, string> Values { get; } = values;
    public CancellationToken Cancel { get; init; }
    public Action<string>? Progress { get; init; }
    /// <summary>En la vista previa solo viaja una página: aquí va cuál es y cuántas tiene el documento.</summary>
    public (int Index, int Total)? Preview { get; init; }

    public ToolInput With(byte[] bytes) => new(bytes, Name, Values, Fonts) { Cancel = Cancel, Progress = Progress, Preview = Preview };

    public string Text(string key) => Values.GetValueOrDefault(key, "");
    public bool On(string key) => Text(key) == "sí";
    public double Number(string key, double fallback = 0) =>
        double.TryParse(Text(key).Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : fallback;
    public int Integer(string key, int fallback = 0) => (int)Math.Round(Number(key, fallback));

    /// <summary>Las páginas pedidas (índices desde 0). En la vista previa, la que se enseña si está entre ellas.</summary>
    public IReadOnlyList<int> Pages(int count, string key = "páginas")
    {
        if (Preview is not { } preview) return PageRange.Parse(Text(key), count);
        return PageRange.Parse(Text(key), preview.Total).Contains(preview.Index) ? [0] : [];
    }

    /// <summary>Los ficheros elegidos, en su orden: uno por línea o separados por «*», que no puede ir en el nombre de un fichero.</summary>
    public string[] Paths(string key) => Text(key).Split(['\n', '*'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public byte[] File(string key)
    {
        string path = Text(key);
        if (path.Length == 0) throw new ToolError(T("falta elegir un fichero."));
        return System.IO.File.ReadAllBytes(path);
    }

    /// <summary>Un PDF elegido en el formulario, listo para leerlo aunque tenga defectos.</summary>
    public byte[] Pdf(string key) => Documents.DocumentSession.Readable(File(key));
}

/// <summary>Un motivo para el usuario, ya escrito como hay que decírselo.</summary>
public sealed class ToolError(string message) : NotSupportedException(message);

/// <summary>Lo que devuelve: el PDF cambiado, ficheros aparte, o las dos cosas.</summary>
public sealed record ToolResult(byte[]? Document, string Message)
{
    public IReadOnlyList<(string Name, byte[] Data)> Files { get; init; } = [];
    /// <summary>El resultado es otro documento: se abre aparte y el actual no cambia.</summary>
    public bool OpensNew { get; init; }
    /// <summary>Un informe para enseñar, por filas.</summary>
    public IReadOnlyList<(string Name, string Value)> Report { get; init; } = [];
    /// <summary>El nombre del documento que se abre, sin extensión.</summary>
    public string? Title { get; init; }
    /// <summary>No había nada que hacer. En un lote se avisa: quien tacha datos tiene que saber que ese fichero sale igual.</summary>
    public bool NothingDone { get; init; }
    /// <summary>Se ha hecho, pero queda algo que no se ha podido mirar y el mensaje lo dice.</summary>
    public bool LookAgain { get; init; }
    public static ToolResult Of(byte[] document, string message) => new(document, message);
}

/// <summary>Una función que trabaja con el documento entero. Con declararla ya sale en «Todas las herramientas», con su formulario, y
/// vale para los lotes y la línea de órdenes.</summary>
public sealed record DocumentTool(string Id, string Group, string Name, string Icon, string Description, Func<ToolInput, ToolResult> Run)
{
    public IReadOnlyList<ToolField> Fields { get; init; } = [];
    /// <summary>Otras palabras por las que se puede buscar.</summary>
    public string Words { get; init; } = "";
    /// <summary>El formulario enseña cómo queda la página.</summary>
    public bool Preview { get; init; }
    /// <summary>El formulario dice cuánto va a ocupar: lo hace de verdad, aparte, mientras se elige.</summary>
    public bool Weighs { get; init; }
    /// <summary>Quita, añade o cambia de sitio páginas.</summary>
    public bool MovesPages { get; init; }
    /// <summary>No parte de un PDF: crea uno.</summary>
    public bool Creates { get; init; }
    public string Accept { get; init; } = T("Aplicar");
    /// <summary>Con qué se abre el formulario, a partir de lo que se usó la última vez.</summary>
    public Func<Dictionary<string, string>, Dictionary<string, string>>? Start { get; init; }

    public Dictionary<string, string> Defaults() => Fields.ToDictionary(f => f.Key, f => f.Default);
}

public static class PageRange
{
    /// <summary>«1-3, 7, 10-», «pares», «impares», «5-20 pares», «última»; vacío o «todas», todas. Índices desde 0, sin repetir y en el orden escrito.</summary>
    public static IReadOnlyList<int> Parse(string text, int count)
    {
        text = text.Trim().ToLowerInvariant();
        // En el idioma de la app, y en castellano siempre: así viajan los valores guardados y los de la línea de órdenes.
        static string Known(string word) => word == T("todas") ? "todas" : word == T("pares") ? "pares" : word == T("impares") ? "impares" : word == T("última") ? "última" : word;
        text = Known(text);
        if (text is "" or "todas" or "todo") return [.. Enumerable.Range(0, count)];
        var pages = new List<int>();
        foreach (string raw in text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Known))
        {
            switch (raw)
            {
                case "todas": pages.AddRange(Enumerable.Range(0, count)); continue;
                case "pares": pages.AddRange(Enumerable.Range(0, count).Where(i => i % 2 == 1)); continue;
                case "impares": pages.AddRange(Enumerable.Range(0, count).Where(i => i % 2 == 0)); continue;
                case "última" or "ultima": pages.Add(count - 1); continue;
            }
            // «5-20 pares»: de ese tramo, solo esas.
            if (raw.LastIndexOf(' ') is > 0 and int cut && Known(raw[(cut + 1)..]) is "pares" or "impares" && raw[..cut].Any(char.IsAsciiDigit))
            {
                int rest = Known(raw[(raw.LastIndexOf(' ') + 1)..]) == "pares" ? 1 : 0;
                pages.AddRange(Parse(raw[..raw.LastIndexOf(' ')], count).Where(p => p % 2 == rest));
                continue;
            }
            string[] ends = raw.Split('-', StringSplitOptions.TrimEntries);
            if (ends.Length > 2 || !End(ends[0], 1, out int from) || !End(ends[^1], count, out int to))
                throw new ToolError(T($"no entiendo las páginas «{raw}». Escribe, por ejemplo, 1-3, 7, 10-"));
            if (ends.Length == 1) to = from;
            if (from < 1 || from > count || to < 1) throw new ToolError(T($"la página {raw} no existe: el documento tiene {count}."));
            to = Math.Min(to, count);
            for (int i = from; from <= to ? i <= to : i >= to; i += from <= to ? 1 : -1) pages.Add(i - 1);
        }
        return [.. pages.Distinct()];

        static bool End(string s, int open, out int value)
        {
            value = open;
            return s.Length == 0 || int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        }
    }
}
