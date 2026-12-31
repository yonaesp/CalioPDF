using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CalioPdf.Core;

/// <summary>Una sugerencia o un informe de fallo, para que lo mande la persona desde su correo o desde GitHub. El programa no envía nada: solo escribe el texto,
/// y se enseña entero antes.</summary>
public static partial class Report
{
    /// <summary>Lo más larga que puede ser una dirección: Windows y algunos programas de correo cortan a partir de unas 2.000 letras.</summary>
    public const int Longest = 1900;
    private static string Ask => T("Cuenta aquí qué hacías y qué ha pasado, o qué echas de menos:\n\n\n\n");

    /// <summary>El último fallo de errores.log, si es de esta semana. Solo queda el tipo de error y las funciones por las que pasó: el mensaje se quita, porque puede
    /// llevar el nombre de un fichero, una ruta o texto del documento.</summary>
    public static string LastFailure(string log, DateTime now)
    {
        Match? last = Entry().Matches(log).LastOrDefault();
        if (last is null || !DateTime.TryParseExact(last.Groups["when"].Value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime when) || now - when is not { TotalDays: > -1 and < 7 }) return "";
        var lines = new List<string>();
        foreach (string line in log[(last.Index + last.Length)..].Split('\n'))
        {
            if (Frame().Match(line) is { Success: true } frame) lines.Add("  " + frame.Groups["where"].Value);
            else if ((lines.Count == 0 || line.StartsWith(" ---> ", StringComparison.Ordinal)) && Kind().Match(line) is { Success: true } kind) lines.Add(kind.Groups["kind"].Value);
        }
        return lines.Count == 0 ? "" : T($"Último fallo ({when:dd-MM-yyyy HH:mm}):\n") + string.Join('\n', lines.Take(16));
    }

    /// <summary>«Linux: Ubuntu 24.04.3 LTS»: la distribución, que en Linux es lo que dice de qué se habla. No lleva nada del usuario.</summary>
    private static string LinuxName()
    {
        try { return Brand.Linux && File.ReadLines("/etc/os-release").FirstOrDefault(l => l.StartsWith("PRETTY_NAME=", StringComparison.Ordinal)) is { } line ? $"Linux: {line[12..].Trim('"')}" : "Linux"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "Linux"; }
    }

    /// <summary>Lo técnico, tal como se enseña y como se manda.</summary>
    public static string Details(Version version, string failure)
    {
        Version os = Environment.OSVersion.Version;
        string system = OperatingSystem.IsMacOS() ? $"macOS {os} ({System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture})" : !OperatingSystem.IsWindows() ? LinuxName() : $"Windows {(os.Build >= 22000 ? 11 : os.Major)} ({os.Build})";
        return $"{Brand.Name} {version.ToString(3)}, {(Store.Packaged ? T("de la Microsoft Store") : T("de la web"))}\n{system}" + (failure.Length > 0 ? "\n\n" + failure : "");
    }

    /// <summary>Lo que se copia para pegarlo en un correo.</summary>
    public static string Text(string details) => Ask + details;

    public static string Mail(string details) => Fit(details, d => $"mailto:{Brand.Mail}?subject={Uri.EscapeDataString(Brand.Name + T(": sugerencia o fallo"))}&body={Uri.EscapeDataString(Text(d).Replace("\n", "\r\n"))}");

    public static string Issue(string details) => Fit(details, d => $"{Brand.Source}/issues/new?template=fallo.yml&detalles={Uri.EscapeDataString(d)}");

    /// <summary>Si no cabe, se quitan líneas por el final: lo que más dice de un fallo es el principio.</summary>
    private static string Fit(string details, Func<string, string> address)
    {
        while (address(details) is var whole)
        {
            int cut = details.LastIndexOf('\n');
            if (whole.Length <= Longest || cut < 0) return whole;
            details = details[..cut];
        }
        return "";
    }

    [GeneratedRegex(@"^\[(?<when>\d{4}-\d\d-\d\d \d\d:\d\d:\d\d)\] ", RegexOptions.Multiline)]
    private static partial Regex Entry();
    /// <summary>«   at Clase.Función(Tipo nombre) in fichero:line 3»: se queda sin el fichero.</summary>
    [GeneratedRegex(@"^ +(?:at|en) (?<where>[\w.<>$`+\[\],|]+\([^()""'\\/:]*\))")]
    private static partial Regex Frame();
    [GeneratedRegex(@"^(?: ---> )?(?<kind>[A-Za-z_][\w.+`]*(?:Exception|Error))\b")]
    private static partial Regex Kind();
}
