using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;

namespace CalioPdf.Core.Documents;

/// <summary>Por qué no se ha podido hacer algo, en castellano. El motor y .NET dan sus motivos en inglés, también en un Windows en español.</summary>
public static partial class Reason
{
    /// <summary>Lo que lanza la app ya está escrito para el usuario y pasa tal cual. Lo demás se traduce; lo que no se conoce lleva el texto original como detalle.</summary>
    public static string Of(Exception e)
    {
        while (e is AggregateException or TargetInvocationException && e.InnerException is { } inner) e = inner;
        if (e is System.Runtime.InteropServices.COMException com) return Windows(com);
        if (IsOurs(e)) return e.Message;
        if (File(e) is { } file) return file;
        if (e is RegexMatchTimeoutException) return T("lleva un texto demasiado enrevesado para analizarlo.");
        if (Origin(e)!.StartsWith("KillerPdf", StringComparison.Ordinal)) return Engine(e.Message);
        return e is OutOfMemoryException ? T("no queda memoria suficiente.") : T($"ha fallado algo por dentro (detalle: {Detail(e.Message)}).");
    }

    /// <summary>Con la primera letra en mayúscula, para cuando va solo.</summary>
    public static string Sentence(Exception e) => Of(e) is { Length: > 0 } text ? char.ToUpper(text[0]) + text[1..] : "";

    /// <summary>La lanzó el código de la app, no una biblioteca. Los ensamblados empiezan por el nombre del programa: si se escribe aquí a mano y cambia, deja de pedirse la contraseña de los PDF (pasó en la 1.0.0).</summary>
    public static bool IsOurs(Exception e) => e is Tools.ToolError || Origin(e) is not { } origin || origin.StartsWith(Brand.Id, StringComparison.OrdinalIgnoreCase);

    /// <summary>Qué ensamblado lo lanzó. Compilada a código máquina, .NET no lo sabe y contesta «&lt;unknown&gt;»: entonces, la función donde saltó, que es el primer renglón de la pila y empieza igual.</summary>
    private static string? Origin(Exception e)
    {
        if (e.Source is not { } source || !source.StartsWith('<')) return e.Source;
        string first = (e.StackTrace ?? "").TrimStart().Split('\n')[0];
        return first[(first.IndexOf(' ') + 1)..];
    }

    /// <summary>Lo que contesta otro programa de Windows (la voz, Office…).</summary>
    private static string Windows(System.Runtime.InteropServices.COMException e) => (uint)e.HResult switch
    {
        0x8004503A or 0x80045042 => T("este equipo no tiene por dónde sonar. Conecta unos altavoces o unos auriculares."),
        0x80080005 or 0x800706BA or 0x800706BE or 0x80010108 or 0x80010001 => T("el programa de Windows que lo hace no responde. Ciérralo y prueba otra vez."),
        _ => T($"el programa de Windows que lo hace ha fallado (código {(uint)e.HResult:X8})."),
    };

    private static string? File(Exception e)
    {
        switch (e)
        {
            case FileNotFoundException: return T("el fichero ya no está ahí.");
            case DirectoryNotFoundException: return T("esa carpeta no existe.");
            case DriveNotFoundException: return T("esa unidad no está conectada.");
            case PathTooLongException: return T("la ruta es demasiado larga. Usa un nombre más corto o una carpeta más cercana.");
            case UnauthorizedAccessException: return T($"{Brand.System} no da permiso para usar ese fichero o esa carpeta, o el fichero es de solo lectura.");
            case EndOfStreamException: return T("el fichero está cortado.");
            case XmlException x: return T($"hay algo mal escrito en la línea {x.LineNumber}.");
            case JsonException j: return j.LineNumber is { } line ? T($"hay algo mal escrito en la línea {line + 1}.") : T("hay algo mal escrito.");
        }
        if (e is not IOException) return null;
        // 0x8007xxxx: un error de Windows, con su código en los 16 bits bajos.
        return ((uint)e.HResult >> 16 == 0x8007 ? e.HResult & 0xFFFF : 0) switch
        {
            32 or 33 => T("otro programa tiene abierto ese fichero. Ciérralo y prueba otra vez."),
            39 or 112 => T("no queda sitio en el disco."),
            19 => T("el disco está protegido contra escritura."),
            21 => T("la unidad no está lista."),
            53 or 59 or 64 or 67 => T("no se llega a esa carpeta de red."),
            _ => T($"no se ha podido leer o escribir el fichero (detalle: {Detail(e.Message)})."),
        };
    }

    /// <summary>Trozos de los motivos del motor y lo que se dice en su lugar. Manda el primero que casa: lo concreto, antes que lo general.</summary>
    private static readonly (string Has, string Say)[] Known =
    [
        // Editar texto.
        ("cut off by the area", T("el texto nuevo es más largo que la zona donde se dibuja esa línea y quedaría cortado. Acórtalo o reparte el texto en más líneas.")),
        ("past the clipped area", T("el texto nuevo es más largo que la zona donde se dibuja y quedaría cortado. Acórtalo.")),
        ("would cover the new text", T("algo que se pinta después de esta línea (una imagen o un recuadro) taparía el texto nuevo.")),
        ("would cover the new box", T("el párrafo reajustado crecería sobre lo que hay debajo. Acorta el texto.")),
        ("would land on other text", T("el texto nuevo caería encima de otro. Acórtalo o mueve antes el de al lado.")),
        ("overflows the paragraph box", T("el texto nuevo no cabe en su sitio. Acórtalo o baja el tamaño de la letra.")),
        ("extend outside the page", T("el texto nuevo se saldría de la página. Acórtalo o muévelo.")),
        ("original font cannot show", T("la fuente original no tiene alguna de las letras nuevas y no hay ninguna instalada que sirva.")),
        ("has no letters for the new text", T("esta línea usa una fuente dibujada (Type 3) que no tiene las letras nuevas.")),
        ("characters the PDF does not identify", T("este texto lleva letras que el PDF no dice cuáles son. Escríbelas de nuevo o quítalas.")),
        ("font that cannot be decoded", T("el PDF no dice qué letras son las de este texto, así que no se puede cambiar.")),
        ("font or other data that is damaged", T("la página usa una fuente dañada.")),
        ("extraction diagnostics", T("la página tiene texto que no se puede leer entero, y el párrafo no se puede reajustar.")),
        ("drawn invisibly", T("es texto invisible (la capa de OCR de un escaneo).")),
        ("underlined or struck through", T("el texto vertical no se puede subrayar ni tachar.")),
        ("Vertical text", T("el texto vertical solo se puede reescribir con las letras que ya tiene.")),
        ("needs shaping", T("esa escritura une las letras entre sí, y todavía no se puede reajustar el párrafo.")),
        ("looks like a table", T("parece una tabla: edita celda a celda.")),
        ("rotated pages", T("la página está girada: de momento, edita línea a línea.")),
        ("PDF embedding", T("el fabricante de esa fuente no permite meterla en un PDF. Elige otra.")),
        ("does not permit embedding", T("el fabricante de esa fuente no permite meterla en un PDF. Elige otra.")),
        ("has no glyph for", T("la fuente no tiene alguna de las letras. Elige otra.")),
        // Anotaciones y adjuntos.
        ("four-number /Rect", T("una página tiene una anotación mal escrita.")),
        ("does not permit attachments", T("es un PDF/A-4, y esa norma de archivo no permite adjuntar ficheros.")),
        // Firmas y permisos.
        ("certification signature must be the first", T("ese documento ya lleva una firma, y solo la primera puede decidir qué se permite después. Firma con «Nada en especial».")),
        ("prohibits all subsequent", NoSeals),
        ("prohibits annotation", NoSeals),
        ("certified", T("el documento está certificado y no admite ese cambio.")),
        ("certification", T("el documento está certificado y no admite ese cambio.")),
        ("password", Locked), ("encrypt", Locked), ("permission", Locked),
    ];

    private static string NoSeals => T("quien certificó este documento no deja añadir sellos. Si permite firmar, quita la marca de «Poner un sello visible» o usa una de sus casillas de firma.");
    private static string Locked => T("el documento está protegido y no lo permite.");

    private static string Engine(string message)
    {
        bool Has(string text) => message.Contains(text, StringComparison.OrdinalIgnoreCase);
        string With(string text) => T($"{text} (detalle: {Detail(message)}).");
        if (Has("copy") && Has("permission")) return T("el PDF de origen no permite copiar su contenido.");
        foreach (var (has, say) in Known) if (Has(has)) return say;
        if (Signed().IsMatch(message)) return T("el documento está firmado.");
        if (Has("redact")) return With(T("no se puede asegurar que el tachado lo borre todo, así que no se ha hecho"));
        if (Has("PDF/A") || Has("PDF/UA")) return With(T("sigue una norma de archivo o de accesibilidad (PDF/A o PDF/UA) que no lo permite"));
        if (Has("limit") || Has("too many") || Has("too deep")) return With(T("el fichero es demasiado complejo para hacerlo"));
        if (Has("unsupported") || Has("not supported") || Has("not implemented") || Has("not yet support")) return With(T("el fichero lleva algo que el programa aún no admite"));
        return With(T("el fichero tiene algo mal escrito por dentro"));
    }

    /// <summary>La primera línea, sin el punto final: va entre paréntesis.</summary>
    private static string Detail(string message) => message.Split('\n')[0].Trim().TrimEnd('.');

    // Suelta: «signed» a secas también está en «assigned».
    [GeneratedRegex(@"\bsigned\b", RegexOptions.IgnoreCase)] private static partial Regex Signed();
}
