using System.Runtime.InteropServices;
using System.Text;
using CalioPdf.App.Views;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Tools;

namespace CalioPdf.App;

/// <summary>Usar las herramientas sin abrir la ventana: <c>programa.exe --herramienta comprimir nivel=alto --salida C:\hechos *.pdf</c>.</summary>
internal static class CommandLine
{
    private static string Help => T($"""
        {Brand.Name}, sin ventana:
          {Brand.Id}.exe --lista                                          las herramientas que hay
          {Brand.Id}.exe --ayuda <herramienta>                            sus opciones
          {Brand.Id}.exe --herramienta <nombre> [opción=valor …] --salida <carpeta> <ficheros…>
          {Brand.Id}.exe --accion "<acción guardada>" --salida <carpeta> <ficheros…>
        Se pueden poner varias --herramienta seguidas. Los originales no se tocan. Devuelve 0 si todo ha ido bien.
        """);

    public static bool Wants(string[] args) => args.Any(a => a is "--herramienta" or "--accion" or "--lista" or "--ayuda" or "--help" or "/?");

    [DllImport("kernel32.dll")] private static extern bool AttachConsole(int process);

    public static int Run(string[] args)
    {
        if (OperatingSystem.IsWindows() && AttachConsole(-1))
        {
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), Console.OutputEncoding) { AutoFlush = true });
            Console.WriteLine();
        }
        if (args.Contains("--lista"))
        {
            foreach (var group in ToolCatalog.All.GroupBy(t => t.Group)) { Console.WriteLine(group.Key); foreach (DocumentTool t in group) Console.WriteLine($"  {t.Id,-24} {t.Name}"); }
            return 0;
        }
        int at = Array.IndexOf(args, "--ayuda");
        if (at >= 0 && at + 1 < args.Length)
        {
            if (ToolCatalog.Find(args[at + 1]) is not { } tool) { Console.WriteLine(T($"No hay ninguna herramienta «{args[at + 1]}». Míralas con --lista.")); return 2; }
            Console.WriteLine($"{tool.Name}. {tool.Description}");
            foreach (ToolField f in tool.Fields)
                Console.WriteLine($"  {f.Key}={f.Default,-14} {f.Label}{(f.Choices.Count > 0 ? ": " + string.Join(", ", f.Choices.Select(c => c.Value)) : f.Kind == FieldKind.Check ? T(": sí, no") : "")}");
            return 0;
        }
        if (args.Any(a => a is "--ayuda" or "--help" or "/?")) { Console.WriteLine(Help); return 0; }

        var steps = new List<BatchStep>();
        var files = new List<string>();
        string? folder = null;
        for (int n = 0; n < args.Length; n++)
        {
            string a = args[n];
            if (a == "--herramienta" && n + 1 < args.Length) steps.Add(new(args[++n], []));
            else if (a == "--accion" && n + 1 < args.Length)
            {
                if (!Preferences.Load().Actions.TryGetValue(args[++n], out List<BatchStep>? saved)) { Console.WriteLine(T($"No hay ninguna acción guardada con el nombre «{args[n]}».")); return 2; }
                steps.AddRange(saved);
            }
            else if (a == "--salida" && n + 1 < args.Length) folder = args[++n];
            else if (a == "--") { files.AddRange(args[(n + 1)..]); if (files.FirstOrDefault(f => !File.Exists(f)) is { } lost) { Console.WriteLine(T($"No existe «{lost}».")); return 2; } break; }
            // Después del primer fichero todo son ficheros: con «*.pdf», en Linux y en Mac, uno llamado «abrir=x.pdf» cambiaría la contraseña de todos.
            else if (files.Count == 0 && steps.Count > 0 && a.IndexOf('=') is > 0 and var equal && ToolCatalog.Find(steps[^1].Tool)?.Fields.Any(f => f.Key == a[..equal]) == true)
            {
                if (File.Exists(a)) { Console.WriteLine(T($"«{a}» es una opción y también un fichero de esta carpeta. Si es el fichero, escribe ./{a}")); return 2; }
                steps[^1].Values[a[..equal]] = a[(equal + 1)..];
            }
            else if (a.Contains('*') || a.Contains('?')) files.AddRange(Directory.Exists(Path.GetDirectoryName(Path.GetFullPath(a))) ? Directory.GetFiles(Path.GetDirectoryName(Path.GetFullPath(a))!, Path.GetFileName(a)).Order() : []);
            else if (File.Exists(a)) files.Add(a);
            else { Console.WriteLine(T($"No existe «{a}».")); return 2; }
        }
        if (steps.FirstOrDefault(s => ToolCatalog.Find(s.Tool) is null) is { } unknown) { Console.WriteLine(T($"No hay ninguna herramienta «{unknown.Tool}». Míralas con --lista.")); return 2; }
        if (steps.Count == 0 || files.Count == 0) { Console.WriteLine(Help); return 2; }
        folder ??= Path.GetDirectoryName(Path.GetFullPath(files[0]))!;
        var results = Batch.Run(files, steps, folder, new FontResolver(SystemFontIndex.Build()));
        foreach (BatchOutcome r in results) Console.WriteLine($"{(r.Ok ? T("bien ") : T("FALLO"))} {Path.GetFileName(r.File)}: {r.Message}{(r.Made.Count > 0 ? " -> " + string.Join(", ", r.Made.Select(Path.GetFileName)) : "")}");
        return results.All(r => r.Ok) ? 0 : 1;
    }
}
