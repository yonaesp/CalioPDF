using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CalioPdf.Core.Documents;

namespace CalioPdf.App.Views;

/// <summary>Dos documentos a la vez. Se edita uno, el de siempre (<c>_session</c>); el otro se ve en <see cref="SecondView"/>. Al hacer clic en él cambian los papeles, y cada
/// documento sigue en su lado de la ventana.</summary>
public sealed partial class MainWindow
{
    private readonly Avalonia.Controls.Grid _halves = new();
    private readonly MenuItem _secondMenu = new() { Header = T("_Dos documentos a la vez") };
    private SecondView? _second;
    private DocTab? _secondTab;
    private bool _secondOnLeft;

    private double MainPosition { get => SecondView.PositionOf(_scroll, _pagesPanel, _pages); set => SecondView.MoveTo(_scroll, _pagesPanel, _pages, value); }

    private void ShowSecond(DocTab tab, double at)
    {
        bool linked = _second?.Linked ?? true;
        DropSecond();
        var view = new SecondView(tab.Session, RenderScaling) { Linked = linked };
        (_second, _secondTab) = (view, tab);
        view.Chosen += () => _ = ChooseSecondAsync();
        view.Dismissed += () => { DropSecond(); ArrangeHalves(); };
        view.Scrolled += () => Follow(fromMain: false);
        view.LinkChanged += Relink;
        view.Said += text => SetStatus(text);
        if (_searchBar?.IsVisible == true) view.Query = _searchedFor;
        ArrangeHalves();
        _following = true;
        Dispatcher.UIThread.Post(() => { view.Zoom(null); view.Go(at); Settled(); }, DispatcherPriority.Loaded);
    }

    /// <summary>Lo quita, sin recolocar la ventana.</summary>
    private void DropSecond()
    {
        if (_second is not { } view) return;
        (_second, _secondTab) = (null, null);
        view.Leave();
        _halves.Children.Remove(view);
    }

    private void ArrangeHalves()
    {
        Control main = _halves.Children[0];
        foreach (Control extra in _halves.Children.Skip(1).ToList()) _halves.Children.Remove(extra);
        _halves.ColumnDefinitions.Clear();
        Avalonia.Controls.Grid.SetColumn(main, 0);
        if (_second is not { } view) { RefreshSecondMenu(); return; }
        _halves.ColumnDefinitions = [new ColumnDefinition(1, GridUnitType.Star) { MinWidth = 180 }, new ColumnDefinition(5, GridUnitType.Pixel), new ColumnDefinition(1, GridUnitType.Star) { MinWidth = 180 }];
        var bar = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, Background = Paleta.Divider, HorizontalAlignment = HorizontalAlignment.Stretch };
        Avalonia.Controls.Grid.SetColumn(main, _secondOnLeft ? 2 : 0);
        Avalonia.Controls.Grid.SetColumn(bar, 1);
        Avalonia.Controls.Grid.SetColumn(view, _secondOnLeft ? 0 : 2);
        _halves.Children.Add(bar);
        _halves.Children.Add(view);
        RefreshSecondMenu();
    }

    // ───────────────────────── Moverse a la vez ─────────────────────────

    /// <summary>Cuántas páginas va el otro por delante. Se mide al unirlos: si cada uno va por un sitio, siguen a esa distancia.</summary>
    private double _apart;
    /// <summary>Se están colocando: lo que se mueva ahora no lo ha movido nadie.</summary>
    private bool _following;
    private Vector? _putMain, _putSecond;

    private void Follow(bool fromMain)
    {
        if (_second is not { Linked: true } view || _following || _pages.Count == 0) return;
        // El aviso de lo que se acaba de mover aquí mismo no cuenta: si no, uno que ya está al final sujetaría al otro.
        if ((fromMain ? _putMain : _putSecond) is { } put && Near(put, fromMain ? _scroll.Offset : view.Offset)) return;
        if (fromMain) { view.Position = MainPosition + _apart; _putSecond = view.Offset; _putMain = null; }
        else { MainPosition = view.Position - _apart; _putMain = _scroll.Offset; _putSecond = null; }
        static bool Near(Vector a, Vector b) => Math.Abs(a.Y - b.Y) < 1;
    }

    private void Relink()
    {
        if (_second is { } view) _apart = view.Position - MainPosition;
        (_putMain, _putSecond) = (null, null);
    }

    /// <summary>Cuando ya están los dos en su sitio, se mide a qué distancia van.</summary>
    private void Settled() => Dispatcher.UIThread.Post(() => Dispatcher.UIThread.Post(() => { _following = false; Relink(); }, DispatcherPriority.Background), DispatcherPriority.Background);

    // ───────────────────────── Elegirlos ─────────────────────────

    /// <summary>El que se veía al lado pasa a ser el que se edita.</summary>
    private async Task ChooseSecondAsync()
    {
        if (_second is not { } view || _secondTab is not { } tab || Busy) return;
        if (tab != _tab) { await SwitchTabAsync(tab); return; }
        // El mismo documento a los dos lados: se cambian los sitios por los que se iba.
        double here = MainPosition, there = view.Position;
        _following = true;
        _secondOnLeft = !_secondOnLeft;
        ArrangeHalves();
        view.Go(here);
        Dispatcher.UIThread.Post(() => { MainPosition = there; Settled(); }, DispatcherPriority.Loaded);
    }

    /// <summary>Se ha cambiado de documento. Si el nuevo era el de al lado, el de antes ocupa su sitio.</summary>
    private void SecondAfterTab(DocTab? before, double beforeAt, double secondAt)
    {
        if (_second is null) { RefreshSecondMenu(); return; }
        if (_tab is null || _tab == _secondTab && (before is null || before == _tab || !_tabs.Contains(before))) { DropSecond(); ArrangeHalves(); return; }
        _following = true;
        if (_tab == _secondTab)
        {
            _tab.StartAt = null;
            _secondOnLeft = !_secondOnLeft;
            ShowSecond(before!, beforeAt);
            Dispatcher.UIThread.Post(() => Dispatcher.UIThread.Post(() => { MainPosition = secondAt; Settled(); }, DispatcherPriority.Loaded), DispatcherPriority.Loaded);
        }
        else Settled();
        RefreshSecondMenu();
    }

    private void RefreshSecondMenu()
    {
        _secondMenu.Items.Clear();
        _secondMenu.IsEnabled = _session is not null;
        if (_second is not null)
        {
            _secondMenu.Items.Add(Item(T("_Ver solo uno"), "", () => { DropSecond(); ArrangeHalves(); }));
            _secondMenu.Items.Add(new Separator());
        }
        foreach (DocTab tab in _tabs)
            if (tab != _tab && tab != _secondTab) _secondMenu.Items.Add(Item(tab.Session.DisplayName.Replace("_", "__"), "", () => ShowSecond(tab, tab.StartAt ?? tab.Page)));
        _secondMenu.Items.Add(Item(T("_Este mismo, por otra página"), "", () => { if (_tab is { } own) ShowSecond(own, MainPosition); }));
        _secondMenu.Items.Add(Item(T("_Otro PDF…"), "", () => _ = OpenSecondAsync()));
    }

    private async Task OpenSecondAsync(string? path = null)
    {
        if (_tab is null) return;
        if (path is null)
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = T("El documento de al lado"), FileTypeFilter = [new FilePickerFileType("PDF") { Patterns = ["*.pdf"], MimeTypes = ["application/pdf"] }] });
            if (files.Count == 0 || files[0].TryGetLocalPath() is not { } chosen) return;
            path = chosen;
        }
        if (_tabs.FirstOrDefault(t => IsAt(t.Session, path)) is { } open) { ShowSecond(open, open == _tab ? MainPosition : open.StartAt ?? open.Page); return; }
        DocumentSession session;
        try { session = await Task.Run(() => DocumentSession.Open(path)); }
        catch (Exception e) when (e is not OutOfMemoryException) { SetStatus(T($"No se pudo abrir: {Reason.Of(e)}"), Paleta.Bad); return; }
        if (_tab is null) { session.Dispose(); return; }
        var tab = new DocTab(session);
        _tabs.Insert(_tabs.IndexOf(_tab) + 1, tab);
        _prefs.AddRecent(path);
        RefreshRecent();
        RefreshTabs();
        ShowSecond(tab, 0);
    }

    /// <summary>Las teclas que son del documento de al lado cuando el foco está en él: moverse y copiar.</summary>
    private bool SecondKey(KeyEventArgs e, bool ctrl)
    {
        if (_second is not { IsKeyboardFocusWithin: true } view) return false;
        if (ctrl && e.Key == Key.C && view.Selected() is { Length: > 0 } text) { _ = CopyToClipboardAsync(text, view.Session); return true; }
        return view.Press(e.Key, ctrl);
    }
}
