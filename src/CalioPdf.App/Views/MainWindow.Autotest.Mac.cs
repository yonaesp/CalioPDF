using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using Avalonia;
using Avalonia.Controls;
using CalioPdf.Core.Creation;
using CalioPdf.Core.Documents;

namespace CalioPdf.App.Views;

/// <summary>Las órdenes de los guiones que solo existen en un Mac.</summary>
public sealed partial class MainWindow
{
    [SupportedOSPlatform("macos")]
    private async Task RunMacCommandAsync(string arg, Action<string> log)
    {
        string[] words = arg.Split(' ', 2);
        string rest = words.Length > 1 ? words[1] : "";
        void Say(bool good, string what) => log((good ? "  bien " : "  FALLO ") + what);
        switch (words[0])
        {
            case "menus":
                // mac menus: lo que hay en la barra de arriba, con sus teclas.
                foreach (NativeMenuItem top in Real(NativeMenu.GetMenu(Application.Current!))) log($"    app: {top.Header} {top.Gesture}");
                foreach (NativeMenuItem top in Real(NativeMenu.GetMenu(this)))
                    log($"    {top.Header}: " + string.Join(" · ", Real(top.Menu).Select(i => $"{i.Header}{(i.Gesture is { } g ? $" [{g}]" : "")}{(i.IsEnabled ? "" : " (apagado)")}")));
                Say(Real(NativeMenu.GetMenu(this)).Count() > 6 && Real(NativeMenu.GetMenu(Application.Current!)).Count() > 4, "menús en la barra del Mac");
                break;
            case "menu":
            {
                // mac menu Ver > A lo ancho
                NativeMenu? at = NativeMenu.GetMenu(this);
                NativeMenuItem? found = null;
                foreach (string name in rest.Split(" > ")) { found = Real(at).FirstOrDefault(i => i.Header?.TrimEnd('…') == name); at = found?.Menu; }
                Say(found is { IsEnabled: true }, $"menú «{rest}»");
                if (found is { IsEnabled: true }) ((INativeMenuItemExporterEventsImplBridge)found).RaiseClicked();
                await Settle(900);
                break;
            }
            case "print":
            {
                // mac print <salida.pdf> [página [x,y,ancho,alto en puntos]]: imprime a un fichero, sin preguntar.
                string[] w = rest.Split(' ');
                double[]? v = w.Length > 2 ? w[2].Split(',').Select(n => double.Parse(n, System.Globalization.CultureInfo.InvariantCulture)).ToArray() : null;
                await PrintOnMacAsync(_session!, w.Length > 1 ? int.Parse(w[1]) - 1 : null, v is null ? null : new Rect(v[0], v[1], v[2], v[3]), w[0]);
                for (int i = 0; i < 50 && !File.Exists(w[0]); i++) await Settle(200);
                Say(File.Exists(w[0]), $"impreso en {Path.GetFileName(w[0])} · {_status.Text}");
                break;
            }
            case "voice":
            {
                string? voice = Mac.MacServices.Voice();
                Say(voice is not null, $"voz en español: {voice ?? "ninguna"}");
                break;
            }
            case "mark":
            {
                // mac mark <fichero>: lo que se saca de un PDF queda marcado como de internet.
                File.WriteAllText(rest, "hola");
                using (Process look = Process.Start(new ProcessStartInfo("/usr/bin/xattr", ["-p", "com.apple.quarantine", rest]) { RedirectStandardOutput = true, RedirectStandardError = true })!) { await look.WaitForExitAsync(); Say(look.ExitCode != 0, "recién hecho, sin marca"); }
                ForeignFile.Mark(rest);
                using Process again = Process.Start(new ProcessStartInfo("/usr/bin/xattr", ["-p", "com.apple.quarantine", rest]) { RedirectStandardOutput = true })!;
                string value = (await again.StandardOutput.ReadToEndAsync()).Trim();
                Say(value.StartsWith("0081;"), $"marcado como de internet: {value}");
                string old = Path.ChangeExtension(rest, ".doc");
                File.WriteAllText(old, "hola");
                bool before = Programs.NeedsTrust(old);
                ForeignFile.Mark(old);
                Say(!before && Programs.NeedsTrust(old), "un .doc de internet pide confianza, y uno propio no");
                break;
            }
            case "certificates":
            {
                using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
                store.Open(OpenFlags.ReadOnly);
                log($"  certificados en el llavero: {store.Certificates.Count}, con clave: {store.Certificates.Count(c => c.HasPrivateKey)}");
                break;
            }
            case "programs":
                log($"  navegador para convertir páginas web: {Programs.Browser() ?? "no"}");
                break;
            default: Say(false, $"orden desconocida: mac {arg}"); break;
        }

        static IEnumerable<NativeMenuItem> Real(NativeMenu? menu) => menu?.Items.OfType<NativeMenuItem>().Where(i => i is not NativeMenuItemSeparator) ?? [];
    }
}
