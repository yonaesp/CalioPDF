using Avalonia;
using Avalonia.Threading;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Overlay;

namespace CalioPdf.App.Views;

/// <summary>Volver a cada documento por donde se dejó, y enterarse de que otro programa lo ha cambiado en el disco.</summary>
public sealed partial class MainWindow
{
    private const int MostPlaces = 200;

    /// <summary>En los guiones no, salvo que se pida: cada uno espera abrir por el principio.</summary>
    private bool _placesInTests;

    private void PlaceAsLast(DocTab tab)
    {
        if (_testing && !_placesInTests || !_prefs.KeepPlaces || tab.Session.FilePath is not { } path || _prefs.Places.FirstOrDefault(p => p.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) is not { } place) return;
        (tab.Scale, tab.OldScale) = (place.Scale, place is { Scale: not null, Pages: null });
        foreach (PageScale one in place.Pages ?? []) if (one.Page >= 0 && one.Page < tab.Session.PageIds.Count) tab.PageScales[tab.Session.PageIds[one.Page]] = one.Scale;
        if (place.At >= tab.Session.PageCount || !double.IsFinite(place.At) || place.Zoom is not (> 0.01 and < 100)) return;
        (tab.Placed, tab.Zoom, tab.FitWidth, tab.FitPage) = (true, place.Zoom, place.FitWidth, place.FitPage);
        if (place.At > 0.02) tab.StartAt = place.At;
    }

    /// <summary>La primera vez que se abre, como pide el propio documento. Después manda por dónde se dejó.</summary>
    private async Task OpenAsSaidAsync(DocTab tab)
    {
        if (_testing && !_placesInTests || tab.Placed) return;
        DocumentSession session = tab.Session;
        OpeningView? said = await Task.Run(() => { try { lock (session.EngineLock) return OpeningView.Read(session.Engine); } catch (Exception e) when (e is ObjectDisposedException || TextEditService.IsEngineRefusal(e)) { return null; } });
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        // Si entretanto ya se ha movido por el documento, se queda donde está.
        if (said is null || tab != _tab || _scroll.Offset.Y > 1) return;
        if (said.Whole) { _fitPage = _fitWidth = true; ApplyZoom(FitZoom(), keepFit: true); UpdateChrome(); }
        else if (said.Zoom is { } zoom) { _fitPage = _fitWidth = false; ApplyZoom(zoom); }
        if (said.Page > 0 && said.Page < _pages.Count)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            if (tab != _tab) return;
            GoToPage(said.Page);
        }
        if (said.Panel.Length == 0) return;
        await _navLoading;
        if (tab != _tab) return;
        // El de adjuntos no: para enseñarlos hay que descomprimirlos, y bastaría abrir un PDF para llenar la memoria. Si los hay, su botón está a la vista.
        Side? side = said.Panel switch { "marcadores" when _nav.Bookmarks.Count > 0 => Side.Bookmarks, "miniaturas" => Side.Pages, "capas" when _nav.Layers.Count > 0 => Side.Layers, _ => null };
        // En una ventana estrecha el panel taparía la página.
        if (side is { } wanted && Bounds.Width >= 900) ShowSide(wanted);
    }

    /// <summary>Apunta por dónde se va. Devuelve si ha cambiado algo.</summary>
    private bool RememberPlace(DocTab tab, bool save = true)
    {
        if (_testing && !_placesInTests || !_prefs.KeepPlaces || tab.Session is not { FilePath: { } path, Practice: false }) return false;
        bool front = tab == _tab;
        // Una pestaña que no se ha llegado a mirar conserva lo que tenía.
        if (!front && !tab.Visited) return false;
        var now = new DocPlace(path, Math.Round(front ? MainPosition : tab.Page, 2), Math.Round(front ? _zoom : tab.Zoom, 4), front ? _fitWidth : tab.FitWidth, front ? _fitPage : tab.FitPage, tab.Scale, tab.OldScale ? null : ScalesByPage(tab));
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
            if (session.Dirty || session.WasProtected || _editorBox is not null || _textEditor is not null || CountPending || _drag is not null)
            {
                if (!tab.Told) SetStatus(T($"Otro programa ha cambiado «{session.DisplayName}» en el disco. Aquí sigues con lo tuyo; al guardar se te preguntará."), Paleta.Warn);
                tab.Told = true;
                return;
            }
            DocumentSession fresh;
            // A medio escribir por el otro programa: se mira otra vez la próxima.
            try { fresh = await Task.Run(() => DocumentSession.Open(path)); }
            catch (Exception e) when (e is not OutOfMemoryException) { return; }
            if (tab != _tab || !_tabs.Contains(tab) || session.Dirty || CountPending || Busy) { fresh.Dispose(); return; }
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
        var tab = new DocTab(fresh) { Zoom = _zoom, FitWidth = _fitWidth, FitPage = _fitPage, Offset = _scroll.Offset, Visited = same, Placed = true, StartAt = same ? null : page, Turn = old.Turn, Scale = old.Scale, OldScale = old.OldScale, Thumbs = fresh.PageCount > 1 && _leftPanel.IsVisible };
        foreach (PageScale one in ScalesByPage(old)) if (one.Page < fresh.PageIds.Count) tab.PageScales[fresh.PageIds[one.Page]] = one.Scale;
        for (int i = 0; i < Math.Min(old.Session.PageIds.Count, fresh.PageIds.Count); i++) if (old.Guides.TryGetValue(old.Session.PageIds[i], out List<Guide>? kept)) tab.Guides[fresh.PageIds[i]] = kept;
        _tabs[_tabs.IndexOf(old)] = tab;
        if (old == _secondTab) { DropSecond(); ArrangeHalves(); }
        ShowTab(tab);
        old.Session.Dispose();
    }
}
