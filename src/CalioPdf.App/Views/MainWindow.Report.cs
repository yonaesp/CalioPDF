using Avalonia.Input.Platform;
using CalioPdf.Core;

namespace CalioPdf.App.Views;

// Sugerencias e informes de fallo: siempre los manda la persona, y ve antes lo que llevan.
public sealed partial class MainWindow
{
    /// <summary>La franja se ofrece una vez por sesión: si algo falla a menudo, no puede salir con cada clic.</summary>
    private bool _reportOffered;
    /// <summary>En las pruebas, la dirección que se habría abierto.</summary>
    private string _launched = "";

    private static string LastFailure()
    {
        try
        {
            string file = Path.Combine(CrashLog.Folder, "errores.log");
            if (!File.Exists(file)) return "";
            using var log = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            log.Seek(-Math.Min(log.Length, 64 * 1024), SeekOrigin.End);
            return Report.LastFailure(new StreamReader(log).ReadToEnd().Replace("\r", ""), DateTime.Now);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    private async Task ShowReportAsync()
    {
        string details = Report.Details(Current, LastFailure());
        string answer = await Dialogs.AskAsync(this, T("Sugerencias y fallos"),
            T("Cuenta qué falla o qué echas de menos. Se abre tu correo, o GitHub, con esto ya escrito; lo completas y lo envías tú:\n\n") + details +
            T("\n\nNo lleva tus documentos ni sus nombres. Lo que escribas en GitHub es público, y hace falta una cuenta."), T("Correo"), T("GitHub"), T("Copiar"), T("Cerrar"));
        if (answer == T("Copiar")) await CopyReportAsync(details, T("Informe copiado."));
        else if (answer == T("GitHub") && !await LaunchAsync(Report.Issue(details))) SetStatus(T($"{Brand.System} no ha podido abrir el enlace."), Paleta.Bad);
        else if (answer == T("Correo") && !await LaunchAsync(Report.Mail(details))) await CopyReportAsync(details, T("No hay ningún programa de correo, y el informe se ha copiado."));
    }

    private async Task CopyReportAsync(string details, string done)
    {
        if (Clipboard is { } clipboard) await clipboard.SetTextAsync(OperatingSystem.IsWindows() ? Report.Text(details).Replace("\n", "\r\n") : Report.Text(details));
        SetStatus(T($"{done} Pégalo en un correo para {Brand.Mail}."));
    }

    private async Task<bool> LaunchAsync(string address)
    {
        _launched = address;
        return _testing || await Launcher.LaunchUriAsync(new Uri(address));
    }

    private void OfferReport(string text)
    {
        // La franja es la misma que la de las versiones: si ya dice algo, no se tapa.
        if (_reportOffered || _updateBar.IsVisible) return;
        _reportOffered = true;
        ShowUpdateBar(text, (T("Ahora no"), false, () => _updateBar.IsVisible = false), (T("Ver el informe…"), true, () => { _updateBar.IsVisible = false; _ = ShowReportAsync(); }));
    }

    /// <summary>Si la vez anterior se cerró de golpe, se ofrece contarlo.</summary>
    private void WatchCrash() => Opened += (_, _) => { if (CrashLog.TakeCrash()) OfferReport(T($"{Brand.Name} se cerró de golpe la última vez. ¿Quieres contarlo?")); };
}
