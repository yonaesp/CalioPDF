using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Documents;

namespace CalioPdf.App.Views;

/// <summary>Girar solo la vista, para leer un escaneo o un plano tumbado. El documento no cambia, ni lo que se imprime. Es para mirar, seleccionar y copiar:
/// en cuanto se va a cambiar algo, la vista se endereza, o lo nuevo saldría tumbado en la página.</summary>
public sealed partial class MainWindow
{
    private int ViewTurn => _tab?.Turn ?? 0;

    private async Task TurnViewAsync(int quarters)
    {
        if (_session is not { } session || _tab is null) { SetStatus(T("Abre antes un PDF.")); return; }
        if (!await CommitAllAsync() || session != _session) return;
        // Suelta lo que esté a medias: una forma por poner, una zona, la goma…
        SetTool(_tool == Tool.Hand ? Tool.Hand : Tool.Select);
        Pick(null);
        ApplyViewTurn(ViewTurn + quarters);
        SetStatus(ViewTurn == 0 ? T("La vista está derecha.") : T("Vista girada. El documento no cambia, y se endereza sola al editar."));
    }

    /// <summary>La pone derecha para poder cambiar algo.</summary>
    /// <returns>Si estaba girada.</returns>
    private bool Straighten()
    {
        if (ViewTurn == 0) return false;
        ApplyViewTurn(0);
        SetStatus(T("La vista se ha puesto derecha para poder editar."));
        return true;
    }

    private void ApplyViewTurn(int turn)
    {
        if (_session is not { } session || _tab is not { } tab) return;
        int at = CurrentPage();
        tab.Turn = turn & 3;
        foreach (PageView page in _pages) page.SetGeometry(session.Render.GetGeometry(page.PageIndex), tab.Turn);
        ApplyZoom(_fitWidth ? FitZoom() : _zoom, keepFit: _fitWidth);
        ShowPicked();
        Dispatcher.UIThread.Post(() =>
        {
            if (session != _session) return;
            GoToPage(at);
            ScheduleVisibleWork();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Un trozo de la página tal como se ve, en partes de 0 a 1 de la página como es de verdad.</summary>
    private static (double Left, double Top, double Right, double Bottom) PartOf(PageView page, PdfContentBounds area)
    {
        PageGeometry own = page.Geometry.Turned(-page.Turn);
        (double w, double h) = own.Displayed;
        var (x0, y0) = own.ToDevice(area.Left, area.Top, 1);
        var (x1, y1) = own.ToDevice(area.Right, area.Bottom, 1);
        return (Math.Min(x0, x1) / w, Math.Min(y0, y1) / h, Math.Max(x0, x1) / w, Math.Max(y0, y1) / h);
    }
}
