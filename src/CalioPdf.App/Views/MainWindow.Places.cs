using Avalonia;
using Avalonia.Threading;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Overlay;

namespace CalioPdf.App.Views;

/// <summary>Volver a cada documento por donde se dejó, y enterarse de que otro programa lo ha cambiado en el disco.</summary>
public sealed partial class MainWindow
{
    private const int MostPlaces = 200;

    /// <summary>Con la escala de este documento; si no se ha dicho, la última que se usó.</summary>
    private MeasureScale ScaleNow => _tab?.Scale ?? _prefs.Scale;

    /// <summary>En los guiones no, salvo que se pida: cada uno espera abrir por el principio.</summary>
    private bool _placesInTests;

    private void PlaceAsLast(DocTab tab)
    {
        if (_testing && !_placesInTests || !_prefs.KeepPlaces || tab.Session.FilePath is not { } path || _prefs.Places.FirstOrDefault(p => p.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) is not { } place) return;
        tab.Scale = place.Scale;
        if (place.At >= tab.Session.PageCount || !double.IsFinite(place.At) || place.Zoom is not (> 0.01 and < 100)) return;
        (tab.Placed, tab.Zoom, tab.FitWidth, tab.FitPage) = (true, place.Zoom, place.FitWidth, place.FitPage);
        if (place.At > 0.02) tab.StartAt = place.At;
    }

    /// <summary>Apunta por dónde se va. Devuelve si ha cambiado algo.</summary>
    private bool RememberPlace(DocTab tab, bool save = true)
    {
        if (_testing && !_placesInTests || !_prefs.KeepPlaces || tab.Session is not { FilePath: { } path, Practice: false }) return false;
        bool front = tab == _tab;
        // Una pestaña que no se ha llegado a mirar conserva lo que tenía.
        if (!front && !tab.Visited) return false;
        var now = new DocPlace(path, Math.Round(front ? MainPosition : tab.Page, 2), Math.Round(front ? _zoom : tab.Zoom, 4), front ? _fitWidth : tab.FitWidth, front ? _fitPage : tab.FitPage, tab.Scale);
        int at = _prefs.Places.FindIndex(p => p.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (at >= 0 && _prefs.Places[at] == now) return false;
        if (at >= 0) _prefs.Places.RemoveAt(at);
        _prefs.Places.Insert(0, now);
        if (_prefs.Places.Count > MostPlaces) _prefs.Places.RemoveRange(MostPlaces, _prefs.Places.Count - MostPlaces);
        if (save) _prefs.Save();
        return true;
    }

    // ───────────────────────── Cambios desde fuera ─────────────────────────

    private bool _lookingOutside;

    /// <summary>Al volver a la ventana: si el fichero ha cambiado en el disco y aquí no se ha tocado, se vuelve a leer por la misma página. Así se ve lo nuevo al sacar otra vez un plano desde AutoCAD.</summary>
    private async Task LookOutsideAsync()
    {
        if (_lookingOutside || Busy || _tab is not { } tab || tab.Session is not { FilePath: { } path } session) return;
        _lookingOutside = true;
        try
        {
            if (!await Task.Run(session.ChangedOutside) || tab != _tab || Busy) return;
            if (session.Dirty || session.WasProtected || _editorBox is not null || _textEditor is not null || _drag is not null)
            {
                if (!tab.Told) SetStatus(T($"Otro programa ha cambiado «{session.DisplayName}» en el disco. Aquí sigues con lo tuyo; al guardar se te preguntará."), Paleta.Warn);
                tab.Told = true;
                return;
            }
            DocumentSession fresh;
            // A medio escribir por el otro programa: se mira otra vez la próxima.
            try { fresh = await Task.Run(() => DocumentSession.Open(path)); }
            catch (Exception e) when (e is not OutOfMemoryException) { return; }
            if (tab != _tab || !_tabs.Contains(tab) || session.Dirty || Busy) { fresh.Dispose(); return; }
            await SettledAsync();
            Reload(tab, fresh);
            SetStatus(T($"«{fresh.DisplayName}» había cambiado en el disco: ya ves lo nuevo."), Paleta.Good);
        }
        finally { _lookingOutside = false; }
    }

    private void Reload(DocTab old, DocumentSession fresh)
    {
        double page = Math.Min(MainPosition, Math.Max(0, fresh.PageCount - 1));
        bool same = fresh.PageCount == old.Session.PageCount;
        var tab = new DocTab(fresh) { Zoom = _zoom, FitWidth = _fitWidth, FitPage = _fitPage, Offset = _scroll.Offset, Visited = same, Placed = true, StartAt = same ? null : page, Scale = old.Scale, Thumbs = fresh.PageCount > 1 && _leftPanel.IsVisible };
        _tabs[_tabs.IndexOf(old)] = tab;
        if (old == _secondTab) { DropSecond(); ArrangeHalves(); }
        ShowTab(tab);
        old.Session.Dispose();
    }
}
