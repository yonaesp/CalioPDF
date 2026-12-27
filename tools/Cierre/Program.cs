// Cierre: qué ensamblados de una carpeta publicada no se alcanzan siguiendo las referencias desde el programa (el que tiene su .deps.json).
// Uso: Cierre <carpeta> [quitar]. Con «quitar» borra los de más de 400 KB y los saca del .deps.json. Los pequeños se quedan:
// apenas pesan, y alguno se carga por su nombre (System.Diagnostics.StackTrace).
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json.Nodes;

string folder = args[0];
string depsPath = Directory.GetFiles(folder, "*.deps.json").Single(), program = Path.GetFileName(depsPath)[..^".deps.json".Length];
var references = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
// Los que solo reenvían tipos a otro (netstandard, mscorlib): dónde está de verdad cada tipo.
var forwards = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
var used = new Dictionary<string, List<(string Facade, string Type)>>(StringComparer.OrdinalIgnoreCase);
foreach (string file in Directory.GetFiles(folder, "*.dll"))
{
    using var pe = new PEReader(File.OpenRead(file));
    if (!pe.HasMetadata) continue;
    MetadataReader r = pe.GetMetadataReader();
    string me = Path.GetFileNameWithoutExtension(file);
    string AssemblyName(EntityHandle h) => r.GetString(r.GetAssemblyReference((AssemblyReferenceHandle)h).Name);
    references[me] = [.. r.AssemblyReferences.Select(h => r.GetString(r.GetAssemblyReference(h).Name))];
    forwards[me] = r.ExportedTypes.Select(r.GetExportedType).Where(t => t.Implementation.Kind == HandleKind.AssemblyReference)
        .GroupBy(t => r.GetString(t.Namespace) + "." + r.GetString(t.Name)).ToDictionary(g => g.Key, g => AssemblyName(g.First().Implementation));
    used[me] = [.. r.TypeReferences.Select(r.GetTypeReference).Where(t => t.ResolutionScope.Kind == HandleKind.AssemblyReference)
        .Select(t => (AssemblyName(t.ResolutionScope), r.GetString(t.Namespace) + "." + r.GetString(t.Name)))];
}
bool Facade(string name) => forwards.TryGetValue(name, out var types) && types.Count > 0 && new FileInfo(Path.Combine(folder, name + ".dll")).Length < 120_000;
var reached = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
var next = new Stack<string>([program, "System.Private.CoreLib",
    // Se cargan por su nombre, sin referencia: textos de otras páginas de códigos y recursos.
    "System.Text.Encoding.CodePages", "System.Resources.ResourceManager", "System.Runtime.Loader", "netstandard", "mscorlib"]);
while (next.Count > 0)
{
    string name = next.Pop();
    if (!references.TryGetValue(name, out var uses) || !reached.Add(name)) continue;
    // Uno que solo reenvía no usa nada: cuenta lo que se le pide a través de él.
    if (Facade(name)) continue;
    foreach (string use in uses) next.Push(use);
    foreach (var (facade, type) in used[name])
        for (string at = facade; forwards.TryGetValue(at, out var types) && types.TryGetValue(type, out string? real); at = real) next.Push(real);
}
// En Windows, lo que Avalonia solo usa en Linux y en Mac (elige el sistema al arrancar y no llega a cargarlo), y dos recolectores de memoria y un HTTP/3 opcionales de .NET.
string[] elsewhere = File.Exists(Path.Combine(folder, program + ".exe"))
    ? ["Avalonia.X11.dll", "Avalonia.FreeDesktop.dll", "Avalonia.FreeDesktop.AtSpi.dll", "Tmds.DBus.Protocol.dll", "Avalonia.Native.dll", "Avalonia.DesignerSupport.dll", "clrgc.dll", "clrgcexp.dll", "msquic.dll"]
    : [];
var spare = references.Keys.Where(n => !reached.Contains(n)).OrderByDescending(n => new FileInfo(Path.Combine(folder, n + ".dll")).Length).ToList();
Console.WriteLine($"{references.Count} ensamblados, {spare.Count} sin uso: {spare.Sum(n => new FileInfo(Path.Combine(folder, n + ".dll")).Length) / 1e6:0.0} MB");
Console.WriteLine(string.Join(" ", spare.Select(n => $"{n}({new FileInfo(Path.Combine(folder, n + ".dll")).Length / 1000})")));
if (args.Length < 2 || args[1] != "quitar") return;
JsonNode deps = JsonNode.Parse(File.ReadAllText(depsPath))!;
var gone = spare.Where(n => new FileInfo(Path.Combine(folder, n + ".dll")).Length > 400_000).Select(n => n + ".dll").Concat(elsewhere.Where(n => File.Exists(Path.Combine(folder, n)))).ToHashSet(StringComparer.OrdinalIgnoreCase);
foreach (var target in deps["targets"]!.AsObject())
    foreach (var library in target.Value!.AsObject())
        foreach (string kind in new[] { "runtime", "native" })
            if (library.Value![kind] is JsonObject runtime)
            foreach (string key in runtime.Select(p => p.Key).Where(k => gone.Contains(Path.GetFileName(k))).ToList()) runtime.Remove(key);
File.WriteAllText(depsPath, deps.ToJsonString(new() { WriteIndented = true }));
foreach (string name in gone) File.Delete(Path.Combine(folder, name));
Console.WriteLine($"Quitados: {string.Join(" ", gone)}");
