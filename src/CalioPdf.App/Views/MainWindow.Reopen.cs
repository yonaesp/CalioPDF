using CalioPdf.Core.Documents;

namespace CalioPdf.App.Views;

/// <summary>Un documento que estaba abierto: dónde está y por qué página se iba. Del contenido no se guarda nada.</summary>
public sealed record LeftOpen(string Path, int Page, bool Front);

/// <summary>Al abrir el programa, los documentos de la última vez, si así se ha pedido en Preferencias.</summary>
public sealed partial class MainWindow
{
    private const int MostReopened = 20;
    private bool _reopening;

    private List<LeftOpen> OpenNow() => !_prefs.Reopen ? [] :
        [.. _tabs.Where(t => t.Session is { FilePath: not null, Practice: false }).TakeLast(MostReopened).Select(t => new LeftOpen(t.Session.FilePath!, t == _tab ? CurrentPage() : (int)(t.StartAt ?? t.Page), t == _tab))];

    /// <summary>Se apunta al cerrar y cada medio minuto: tras un cierre inesperado también se vuelve a lo de antes.</summary>
    private void RememberOpen()
    {
        if (_reopening) return;
        bool moved = _prefs.Reopening;
        _prefs.Reopening = false;
        foreach (DocTab tab in _tabs) moved |= RememberPlace(tab, save: false);
        List<LeftOpen> now = OpenNow();
        if (!moved && now.SequenceEqual(_prefs.LeftOpen)) return;
        _prefs.LeftOpen = now;
        _prefs.Save();
    }

    /// <summary>Los pone cada uno en su pestaña y enseña el que estaba delante. Lo que ya no está o pide contraseña no se abre, y se dice.</summary>
    private async Task ReopenAsync()
    {
        List<LeftOpen> last = [.. _prefs.LeftOpen.Take(MostReopened)];
        if (!_prefs.Reopen || last.Count == 0) return;
        if (_prefs.Reopening)
        {
            // Abrirlo otra vez volvería a cerrarlo, y no se podría usar el programa.
            _prefs.Reopening = false;
            _prefs.Save();
            SetStatus(T("La última vez el programa se cerró nada más abrir lo de antes, así que no se ha vuelto a abrir. Está en «Recientes»."), Paleta.Warn);
            return;
        }
        _prefs.Reopening = true;
        _prefs.Save();
        _reopening = true;
        await _opening.WaitAsync();
        try
        {
            SetStatus(T("Abriendo lo de la última vez…"));
            DocTab? front = null;
            var missing = new List<string>();
            foreach (LeftOpen one in last)
            {
                if (_tabs.Any(t => IsAt(t.Session, one.Path))) continue;
                DocumentSession session;
                // Una carpeta de red apagada tarda mucho en contestar: no se espera por ella.
                Task<DocumentSession> open = Task.Run(() => DocumentSession.Open(one.Path));
                try { session = await open.WaitAsync(TimeSpan.FromSeconds(8)); }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    if (e is TimeoutException) _ = open.ContinueWith(late => { if (late.IsCompletedSuccessfully) late.Result.Dispose(); else _ = late.Exception; }, TaskScheduler.Default);
                    missing.Add(Path.GetFileName(one.Path));
                    continue;
                }
                var tab = new DocTab(session);
                PlaceAsLast(tab);
                tab.StartAt = Math.Clamp(one.Page, 0, Math.Max(0, session.PageCount - 1));
                if (Bounds.Width is > 1 and < RoomForSide) tab.Thumbs = false;
                _tabs.Add(tab);
                if (one.Front || front is null) front = tab;
            }
            // Si entretanto se ha abierto otro, ese se queda delante.
            if (_tab is null && front is not null) ShowTab(front); else RefreshTabs();
            string gone = missing.Count == 0 ? "" : missing.Count == 1 ? T($" No se ha podido abrir «{missing[0]}».") : T($" No se han podido abrir {missing.Count}: {string.Join(", ", missing.Take(3))}{(missing.Count > 3 ? "…" : "")}.");
            int opened = last.Count - missing.Count;
            SetStatus((opened == 1 ? T("Abierto el documento de la última vez.") : opened > 1 ? T($"Abiertos los {opened} documentos de la última vez.") : "") + gone, missing.Count > 0 ? Paleta.Bad : null);
        }
        finally { _opening.Release(); _reopening = false; }
    }
}
