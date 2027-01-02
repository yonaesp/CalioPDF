using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using CalioPdf.Core.Conversion;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Forms;
using KillerPdf.Engine.Documents;

namespace CalioPdf.Core.Tools;

/// <summary>Formularios: reconocer las casillas de un impreso, llevar y traer datos, y rellenar muchos de una vez.</summary>
public static class FormTools
{
    private static string Group => T("Formularios");
    private static readonly string[] DataFiles = ["csv", "xlsx", "json", "fdf", "xfdf"];

    public static IEnumerable<DocumentTool> All() =>
    [
        new("reconocer-casillas", Group, T("Reconocer casillas"), "Detect", T("Convierte un impreso en un formulario que se rellena"), Detect)
        {
            Words = T("formulario detectar campos rellenar impreso preparar"), Accept = T("Reconocer"), Fields = [new("páginas", T("Páginas"), FieldKind.Pages)]
        },
        new("exportar-datos", Group, T("Sacar los datos"), "Export", T("Lo rellenado, a un fichero de datos"), Export)
        {
            Words = T("formulario exportar fdf xfdf csv json"), Accept = T("Sacar"),
            Fields = [new("formato", T("Formato"), FieldKind.Choice, "csv") { Choices = [("csv", T("Hoja de cálculo (CSV)")), ("fdf", T("FDF, el de Acrobat")), ("xfdf", "XFDF"), ("json", T("JSON"))] }]
        },
        new("importar-datos", Group, T("Rellenar con un fichero"), "Import", T("Pone en cada casilla su dato"), Import)
        {
            Words = T("formulario importar fdf xfdf csv excel json"), Accept = T("Rellenar"), Fields = [new("fichero", T("Fichero de datos"), FieldKind.File) { Extensions = DataFiles, Hint = T("CSV o Excel con el nombre de las casillas en la primera fila, JSON, FDF o XFDF.") }]
        },
        new("combinar-datos", Group, T("Rellenar uno por fila"), "Merge", T("Un documento por cada fila de una hoja de cálculo"), Merge)
        {
            Words = T("formulario combinar correspondencia excel csv lote masivo cartas certificados"), Accept = T("Crear"),
            Fields =
            [
                new("fichero", T("Hoja de cálculo"), FieldKind.File) { Extensions = ["csv", "xlsx", "json"], Hint = T("El nombre de las casillas, en la primera fila.") },
                new("salida", T("Resultado"), FieldKind.Choice, "uno") { Choices = [("uno", T("Todos seguidos en un PDF")), ("varios", T("Un PDF por fila"))] },
                new("nombre", T("Columna que da nombre a cada PDF"), FieldKind.Text) { When = "salida=varios", Hint = T("Vacío: se numeran.") },
                new("fijo", T("Dejarlo fijo, sin casillas"), FieldKind.Check, "sí") { When = "salida=varios" }
            ]
        },
        new("juntar-formularios", Group, T("Juntar formularios rellenos"), "Table", T("Lo que pone en muchos PDF, en una hoja: una fila por cada uno"), Gather)
        {
            Creates = true, Words = T("recoger recopilar compilar respuestas encuestas excel csv"), Accept = T("Juntar"),
            Fields =
            [
                new("ficheros", T("Formularios rellenos"), FieldKind.Files) { Extensions = ["pdf"] },
                new("formato", T("Formato"), FieldKind.Choice, "xlsx") { Choices = [("xlsx", T("Excel")), ("csv", T("Hoja de cálculo (CSV)"))] }
            ]
        },
        new("vaciar-formulario", Group, T("Vaciar el formulario"), "Clear", T("Cada casilla, como al principio"), input =>
        {
            Need(input.Bytes);
            byte[] cleared = FormService.Clear(input.Bytes, out int count);
            return new ToolResult(count == 0 ? null : cleared, count == 0 ? T("Ya estaba vacío.") : $"{Many(count, T("casilla vaciada"), T("casillas vaciadas"))}.");
        }) { Words = T("borrar limpiar restablecer reset") },
        new("aplanar-formulario", Group, T("Dejar fijo lo rellenado"), "Flatten", T("Las casillas pasan a ser parte de la página"), input =>
        {
            int count = Need(input.Bytes);
            return ToolResult.Of(FormService.Flatten(input.Bytes), T($"{Many(count, T("casilla fijada"), T("casillas fijadas"))}: ya no se pueden cambiar."));
        }) { Words = T("acoplar aplanar bloquear") }
    ];

    private static string Many(int n, string one, string more) => n == 1 ? "1 " + one : $"{n} {more}";

    private static int Need(byte[] bytes)
    {
        int count = FormService.Read(bytes).Count(f => f.Kind != FormKind.Signature);
        return count > 0 ? count : throw new ToolError(T("este PDF no tiene casillas. Si es un impreso, usa antes «Reconocer casillas»."));
    }

    private static ToolResult Detect(ToolInput input)
    {
        int total = PdfDocumentInformation.Read(TextEditService.OpenDocument(input.Bytes)).PageCount;
        byte[] made = FormService.Detect(input.Bytes, input.Pages(total).ToHashSet(), out int count, input.Cancel);
        return new ToolResult(count == 0 ? null : made, count == 0 ? T("No se ha encontrado ningún hueco que rellenar. Puedes poner las casillas a mano con «Preparar formulario».")
            : T($"{Many(count, T("casilla puesta"), T("casillas puestas"))}. Repásalas: puedes moverlas, cambiarlas o quitarlas."));
    }

    private static ToolResult Export(ToolInput input)
    {
        Need(input.Bytes);
        PdfDocument document = TextEditService.OpenDocument(input.Bytes);
        string format = input.Text("formato"), name = Path.GetFileNameWithoutExtension(input.Name) + T("-datos.") + format;
        FormField[] fields = [.. FormService.Read(document).Where(f => f.Kind is not (FormKind.Button or FormKind.Signature)).DistinctBy(f => f.Name)];
        byte[] data = format switch
        {
            "fdf" => PdfFdfFormData.Write(PdfFormDataExporter.Export(document, input.Name)),
            "xfdf" => PlainStates(PdfXfdfFormData.Write(PdfFormDataExporter.Export(document, input.Name)), fields),
            "json" => JsonSerializer.SerializeToUtf8Bytes(fields.ToDictionary(f => f.Name, Shown), new CoreJson(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).DictionaryStringString),
            // Con punto y coma y la marca de UTF-8, el Excel en español lo abre bien con doble clic.
            _ => [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(string.Join(CsvSeparator, fields.Select(f => Csv(f.Name))) + "\r\n" + string.Join(CsvSeparator, fields.Select(f => Csv(Here(f)))) + "\r\n")]
        };
        return new ToolResult(null, T($"{Many(fields.Length, T("dato"), T("datos"))} en {name}.")) { Files = [(name, data)] };
    }

    /// <summary>El motor escribe el estado de una casilla como «/Off»; en XFDF va sin la barra, que es como lo lee Acrobat.</summary>
    private static byte[] PlainStates(byte[] xfdf, FormField[] fields)
    {
        XDocument xml = XDocument.Load(new MemoryStream(xfdf));
        HashSet<string> marks = [.. fields.Where(f => f.Kind is FormKind.Check or FormKind.Radio).Select(f => f.Name)];
        foreach (XElement value in xml.Descendants().Where(e => e.Name.LocalName == "value" && e.Value.StartsWith('/')))
            if (marks.Contains(string.Join('.', value.Ancestors().Where(a => a.Name.LocalName == "field").Reverse().Select(a => (string?)a.Attribute("name"))))) value.Value = value.Value[1..];
        using var made = new MemoryStream();
        xml.Save(made);
        return made.ToArray();
    }

    /// <summary>Un texto que empieza como una fórmula no puede ejecutarse al abrirlo en Excel.</summary>
    private static string Csv(string text)
    {
        return SheetWriter.Cell(text);
    }

    /// <summary>Las filas de un fichero de datos: por cada una, qué va en cada columna.</summary>
    public static IReadOnlyList<IReadOnlyDictionary<string, string?>> Rows(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        try
        {
            IReadOnlyList<IReadOnlyDictionary<string, string?>> rows = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".fdf" => [PdfDataRecordReader.FromFdf(data)],
                ".xfdf" => [PdfDataRecordReader.FromXfdf(data)],
                ".json" => Json(data),
                ".xlsx" => PdfDataRecordReader.FromXlsx(Sound(data)),
                _ => CsvRows(data)
            };
            return rows.Count > 0 ? rows : throw new ToolError(T("el fichero no tiene ninguna fila de datos."));
        }
        catch (Exception e) when (e is FormatException or JsonException or InvalidDataException or ArgumentException or System.Xml.XmlException) { throw new ToolError(T($"no se entiende el fichero de datos: {Reason.Of(e)}")); }
    }

    /// <summary>Una hoja con una sola letra en la última columna vale por filas de 16.384 casillas: se cuenta antes de leerla.</summary>
    private static byte[] Sound(byte[] data)
    {
        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(data));
        foreach (var sheet in zip.Entries.Where(e => e.FullName.StartsWith("xl/worksheets/", StringComparison.OrdinalIgnoreCase) && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)))
        {
            long rows = 0;
            int widest = 0;
            using Stream open = sheet.Open();
            using var reader = System.Xml.XmlReader.Create(open, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null });
            while (reader.Read())
            {
                if (reader.NodeType != System.Xml.XmlNodeType.Element) continue;
                if (reader.LocalName == "row") rows++;
                else if (reader.LocalName == "c" && reader.GetAttribute("r") is { } place) widest = Math.Max(widest, place.TakeWhile(char.IsAsciiLetter).Take(4).Aggregate(0, (n, c) => n * 26 + (c & 31)));
                if (widest > 5000) throw new InvalidDataException(T("tiene demasiadas columnas."));
                if (rows * widest > 5_000_000) throw new InvalidDataException(T("tiene demasiadas filas: pártelo en varios."));
            }
        }
        return data;
    }

    private static IReadOnlyList<IReadOnlyDictionary<string, string?>> Json(byte[] data)
    {
        using JsonDocument json = JsonDocument.Parse(data);
        IEnumerable<JsonElement> rows = json.RootElement.ValueKind == JsonValueKind.Array ? json.RootElement.EnumerateArray() : [json.RootElement];
        return [.. rows.Where(r => r.ValueKind == JsonValueKind.Object).Select(r => (IReadOnlyDictionary<string, string?>)r.EnumerateObject().DistinctBy(p => p.Name).ToDictionary(p => p.Name, p => (string?)p.Value.ToString()))];
    }

    /// <summary>CSV con coma, punto y coma o tabulador, y en UTF-8 o en el juego de Windows, que es como lo guarda Excel.</summary>
    private static List<IReadOnlyDictionary<string, string?>> CsvRows(byte[] data)
    {
        string text;
        try { text = new UTF8Encoding(false, true).GetString(data).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException) { text = Encoding.Latin1.GetString(data).Replace('\u0080', '€'); }
        string first = text.Split('\n', 2)[0];
        char comma = new[] { ';', '\t', ',' }.MaxBy(c => first.Count(x => x == c));
        var table = new List<List<string>> { new() };
        var cell = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (quoted) { if (c != '"') cell.Append(c); else if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; } else quoted = false; }
            else if (c == '"' && cell.Length == 0) quoted = true;
            else if (c == comma)
            {
                table[^1].Add(cell.ToString());
                cell.Clear();
                if (table[^1].Count > 5000) throw new InvalidDataException(T("tiene demasiadas columnas."));
            }
            else if (c == '\n')
            {
                table[^1].Add(cell.ToString().TrimEnd('\r'));
                cell.Clear();
                table.Add([]);
                if (table.Count > 100_000 || (long)table.Count * table[0].Count > 5_000_000) throw new InvalidDataException(T("tiene demasiadas filas: pártelo en varios."));
            }
            else cell.Append(c);
        }
        table[^1].Add(cell.ToString().TrimEnd('\r'));
        List<string> head = table[0];
        return [.. table.Skip(1).Where(r => r.Any(v => v.Trim().Length > 0)).Select(r => (IReadOnlyDictionary<string, string?>)head.Select((h, i) => (Name: h.Trim(), Value: i < r.Count ? r[i] : ""))
            .Where(p => p.Name.Length > 0).DistinctBy(p => p.Name).ToDictionary(p => p.Name, p => (string?)p.Value))];
    }

    /// <summary>De una fila, lo que tiene casilla en el formulario, dicho como lo entiende cada una.</summary>
    private static Dictionary<string, IReadOnlyList<string>> Match(ILookup<string, FormField> fields, IReadOnlyDictionary<string, string?> row)
    {
        var values = new Dictionary<string, IReadOnlyList<string>>();
        foreach (var (column, value) in row)
        {
            FormField[] widgets = [.. fields[Key(column)].Where(f => f.Fillable && f.Visible)];
            // Una casilla que no se ve se llevaría datos de la hoja sin que nadie lo supiera.
            if (widgets.Length == 0 || value is null) continue;
            FormField f = widgets[0];
            string text = value.Trim();
            // En FDF y XFDF, el estado puede venir como un nombre de PDF: «/Off», «/Yes».
            if (f.Kind is FormKind.Check or FormKind.Radio) text = text.TrimStart('/');
            values[f.Name] = f.Kind switch
            {
                FormKind.Text => [value],
                FormKind.Check => [text.ToLowerInvariant() is "" or "no" or "0" or "false" or "falso" or "off" ? "" : "x"],
                FormKind.Radio => [widgets.FirstOrDefault(w => Key(w.OnValue) == Key(text))?.OnValue ?? ""],
                FormKind.Combo => [Option(f, text) ?? (f.Editable ? text : f.Value)],
                _ => [.. text.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(t => Option(f, t)).OfType<string>()]
            };
        }
        return values;

        static string? Option(FormField f, string text) => f.Options.Where(o => Key(o.Value) == Key(text) || Key(o.Text) == Key(text)).Select(o => o.Value).FirstOrDefault();
    }

    /// <summary>«Código Postal», «codigo postal» y «Código postal:» son la misma columna.</summary>
    private static string Key(string name) =>
        string.Concat(name.Normalize(NormalizationForm.FormD).Where(char.IsLetterOrDigit)).ToLowerInvariant();

    private static ILookup<string, FormField> ByKey(byte[] bytes) => FormService.Read(bytes).ToLookup(f => Key(f.Name));

    private static ToolResult Import(ToolInput input)
    {
        Need(input.Bytes);
        if (input.Text("fichero").Length == 0) throw new ToolError(T("falta elegir un fichero."));
        IReadOnlyDictionary<string, string?> row = Rows(input.Text("fichero"))[0];
        ILookup<string, FormField> fields = ByKey(input.Bytes);
        Dictionary<string, IReadOnlyList<string>> values = Match(fields, row);
        if (values.Count == 0) throw new ToolError(T("ningún nombre de columna del fichero coincide con una casilla. Con «Sacar los datos» ves cómo se llaman."));
        int lost = row.Count(c => !string.IsNullOrWhiteSpace(c.Value) && !fields.Contains(Key(c.Key)));
        return ToolResult.Of(FormService.Fill(input.Bytes, values, IsStored(input.Text("fichero"))), $"{Many(values.Count, T("casilla rellenada"), T("casillas rellenadas"))}.{(lost > 0 ? T($" {Many(lost, T("columna no tiene"), T("columnas no tienen"))} casilla.") : "")}");
    }

    /// <summary>Un formulario devuelto por cada persona: una fila por PDF y una columna por casilla, aunque no todos tengan las mismas.</summary>
    private static ToolResult Gather(ToolInput input)
    {
        string[] files = input.Paths("ficheros");
        if (files.Length == 0) throw new ToolError(T("elige los formularios rellenos."));
        if (files.Length > 5000) throw new ToolError(T($"son {files.Length} ficheros; el máximo de una vez son 5.000."));
        var columns = new List<string>();
        var known = new HashSet<string>();
        var rows = new List<(string File, Dictionary<string, FormField> Values)>();
        var left = new List<(string Name, string Value)>();
        for (int n = 0; n < files.Length; n++)
        {
            input.Cancel.ThrowIfCancellationRequested();
            string name = Path.GetFileName(files[n]);
            input.Progress?.Invoke(T($"Leyendo {n + 1} de {files.Length}…"));
            try
            {
                using DocumentSession one = DocumentSession.Open(files[n]);
                if (!one.CanCopy) { left.Add((name, T("su autor no deja copiar el contenido"))); continue; }
                FormField[] fields = [.. one.Fields.Where(f => f.Show != KillerPdf.Engine.Authoring.PdfFormFieldVisibility.Hidden && f.Kind is not (FormKind.Button or FormKind.Signature)).DistinctBy(f => f.Name)];
                if (fields.Length == 0) { left.Add((name, T("no tiene casillas"))); continue; }
                foreach (FormField f in fields) if (known.Add(f.Name)) columns.Add(f.Name);
                if (columns.Count > 5000) throw new ToolError(T("entre todos tienen demasiadas casillas distintas."));
                rows.Add((name, fields.ToDictionary(f => f.Name)));
            }
            // Uno malo no deja sin los demás, pero se dice cuál es.
            catch (Exception e) when (e is not (ToolError or OperationCanceledException or OutOfMemoryException)) { left.Add((name, Reason.Of(e))); }
        }
        if (rows.Count == 0) throw new ToolError(T("ninguno de esos PDF tiene casillas que leer."));
        SheetCell Cell(FormField f) => Shown(f) is var text && (f.IsNumber || f.Computed) && FormService.StoredNumber(f.Value) is { } number ? new SheetCell(number.ToString(Culture), Right: true) { Known = (number, "") } : new SheetCell(text);
        List<IReadOnlyList<SheetCell?>> table = [[new SheetCell(T("Archivo"), Bold: true), .. columns.Select(c => new SheetCell(c, Bold: true) { Words = true })]];
        foreach (var (file, values) in rows) table.Add([new SheetCell(file) { Words = true }, .. columns.Select(c => values.TryGetValue(c, out FormField? f) ? Cell(f) : null)]);
        var block = new SheetBlock(table, [180, .. columns.Select(_ => 90.0)], Ruled: false, Table: true);
        bool excel = input.Text("formato") != "csv";
        string called = T("Formularios") + (excel ? ".xlsx" : ".csv");
        string said = T($"{Many(rows.Count, T("formulario"), T("formularios"))} en {called}, con {Many(columns.Count, T("columna"), T("columnas"))}.");
        if (left.Count > 0) said += " " + (left.Count == 1 ? T($"Falta {left[0].Name}: {left[0].Value}.") : T($"Faltan {left.Count}, que no se han podido leer: {string.Join(", ", left.Take(5).Select(l => l.Name))}{(left.Count > 5 ? "…" : "")}."));
        return new ToolResult(null, said) { Files = [(called, excel ? SheetWriter.Excel([(T("Formularios"), [block])]) : SheetWriter.Csv(block, CsvSeparator))], Report = left };
    }

    /// <summary>Lo mismo, con los decimales de aquí: el CSV lo abre una persona con su Excel, y «2.625» sería allí dos mil seiscientos.</summary>
    private static string Here(FormField f) => (f.IsNumber || f.Computed) && FormService.StoredNumber(f.Value) is { } number && f.Kind == FormKind.Text ? number.ToString("0.##########", Culture) : Shown(f);

    /// <summary>En estos ficheros los números van como los guarda el PDF, con punto; en una hoja de texto, como los escribe una persona.</summary>
    private static bool IsStored(string path) => Path.GetExtension(path).ToLowerInvariant() is ".fdf" or ".xfdf" or ".json" or ".xlsx";

    /// <summary>Lo que se lee de una casilla: sin marcar es vacío, y de una lista, lo elegido.</summary>
    private static string Shown(FormField f) => f.Kind is FormKind.Check or FormKind.Radio && f.Value == "Off" ? "" : f.Values.Count > 1 ? string.Join("; ", f.Values) : f.Value;

    private static ToolResult Merge(ToolInput input)
    {
        Need(input.Bytes);
        if (input.Text("fichero").Length == 0) throw new ToolError(T("falta elegir un fichero."));
        IReadOnlyList<IReadOnlyDictionary<string, string?>> rows = Rows(input.Text("fichero"));
        if (rows.Count > 2000) throw new ToolError(T($"son {rows.Count} filas; el máximo de una vez son 2.000."));
        ILookup<string, FormField> fields = ByKey(input.Bytes);
        if (Match(fields, rows[0]).Count == 0) throw new ToolError(T("ningún nombre de columna del fichero coincide con una casilla. Con «Sacar los datos» ves cómo se llaman."));
        bool one = input.Text("salida") != "varios", still = one || input.On("fijo");
        string root = Path.GetFileNameWithoutExtension(input.Name), by = Key(input.Text("nombre"));
        var made = new List<(string Name, byte[] Data)>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < rows.Count; i++)
        {
            input.Cancel.ThrowIfCancellationRequested();
            input.Progress?.Invoke(T($"Rellenando {i + 1} de {rows.Count}…"));
            byte[] filled = FormService.Fill(input.Bytes, Match(fields, rows[i]), IsStored(input.Text("fichero")));
            if (still) filled = FormService.Flatten(filled);
            string called = by.Length == 0 ? "" : PageTools.Safe(rows[i].Where(c => Key(c.Key) == by).Select(c => c.Value ?? "").FirstOrDefault() ?? "");
            string name = called.Length > 0 ? called : $"{root}-{(i + 1).ToString(new string('0', rows.Count.ToString().Length))}", free = name;
            for (int n = 2; !names.Add(free); n++) free = $"{name} ({n})";
            made.Add((free + ".pdf", filled));
        }
        if (!one) return new ToolResult(null, $"{Many(made.Count, T("PDF relleno"), T("PDF rellenos"))}.") { Files = made };
        input.Progress?.Invoke(T("Juntando…"));
        return new ToolResult(PageOperations.Combine([.. made.Select(m => m.Data)]), T($"{Many(made.Count, T("documento relleno"), T("documentos rellenos"))} en un PDF.")) { OpensNew = true };
    }
}
