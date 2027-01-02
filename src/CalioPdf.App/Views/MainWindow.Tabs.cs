using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CalioPdf.Core.Documents;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Varios documentos abiertos, uno por pestaña. Solo el que se ve tiene vistas de página; los demás guardan su sesión (con su historial
/// de deshacer) y por dónde se iba. La fila de pestañas sale a partir de dos.</summary>
public sealed partial class MainWindow
{
    private sealed class DocTab(DocumentSession session)
    {
        public DocumentSession Session { get; } = session;
        public double Zoom { get; set; } = 1;
        public bool FitWidth { get; set; } = true;
        public bool FitPage { get; set; }
        public Vector Offset { get; set; }
        /// <summary>Cuartos de vuelta de la vista. No se guarda.</summary>
        public int Turn { get; set; }
        public bool Visited { get; set; }
        /// <summary>La página por la que se iba, y la página en la que se abre la primera vez, si no es la primera.</summary>
        public int Page { get; set; }
        public double? StartAt { get; set; }
        /// <summary>El zoom viene de la última vez que se abrió este documento, o lo pide el propio PDF.</summary>
        public bool Placed { get; set; }
        /// <summary>La escala puesta a mano para todo el documento, y las de una sola página, por el número fijo de la página. Mandan sobre las que traiga el plano.</summary>
        public Core.Overlay.MeasureScale? Scale { get; set; }
        public Dictionary<int, Core.Overlay.MeasureScale> PageScales { get; } = [];
        /// <summary>Las guías de cada página, por su número fijo.</summary>
        public Dictionary<int, List<Guide>> Guides { get; } = [];
        /// <summary>Viene de la 1.4.1 o anterior: puede ser la primera que traía el plano, y no una puesta a mano.</summary>
        public bool OldScale { get; set; }
        /// <summary>Las escalas que trae el propio plano, y de qué versión del documento se han leído.</summary>
        public Core.Overlay.PlanScale? Own { get; set; }
        public int OwnVersion { get; set; } = -1;
        /// <summary>Lo que hereda la siguiente medida de cada clase: partida, precio, altura y pendiente. Se mide una partida seguida, pero en otro documento no pinta nada.</summary>
        public Dictionary<Core.Overlay.OverlayKind, Core.Overlay.OverlaySpec> Carried { get; } = [];
        /// <summary>Ya se ha dicho con qué escala se mide.</summary>
        public bool ToldScale { get; set; }
        /// <summary>Ya se ha dicho que el fichero cambió fuera.</summary>
        public bool Told { get; set; }
        public bool Thumbs { get; set; } = session.PageCount > 1;
    }

    private readonly List<DocTab> _tabs = [];
    /// <summary>En un guion: abrir pone otra pestaña, como en el programa.</summary>
    private bool _keepTabs;
    private DocTab? _tab;
    private readonly StackPanel _tabStrip = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    private Border? _tabBar;

    private Control BuildTabBar() => _tabBar = new Border
    {
        Background = Paleta.Workspace, BorderBrush = Paleta.Divider, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(8, 4, 8, 0), IsVisible = false,
        Child = new ScrollViewer { Content = _tabStrip, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled }
    };

    /// <summary>Abre un documento en su pestaña. En las pruebas con guion sustituye al que haya, salvo que se pida otra pestaña.</summary>
    private void OpenTab(DocumentSession session, bool keep = false)
    {
        if (_testing && !keep && !_keepTabs) CloseAllTabs();
        var tab = new DocTab(session);
        // En una ventana estrecha, el sitio es para el documento; las miniaturas se abren con F4.
        if (Bounds.Width is > 1 and < RoomForSide) tab.Thumbs = false;
        _tabs.Insert(_tab is null ? _tabs.Count : _tabs.IndexOf(_tab) + 1, tab);
        PlaceAsLast(tab);
        ShowTab(tab);
    }

    /// <summary>Un documento recién hecho (convertido, escaneado, impreso…) se pone delante cuando no se está en medio de nada: un diálogo abierto o un texto a
    /// medias caerían en él. Si lo que se escribe no se puede aplicar, se queda en su pestaña, sin quitar el sitio.</summary>
    private async Task<bool> ShowNewAsync(DocumentSession session)
    {
        if (Busy) SetStatus(T($"«{session.DisplayName}» se abrirá al terminar esto."));
        bool applied;
        do
        {
            while (Busy || _drag is not null) await Task.Delay(100);
            applied = await CommitAllAsync();
        }
        while (Busy || _drag is not null);
        if (applied) { OpenTab(session, keep: true); return true; }
        _tabs.Add(new DocTab(session));
        RefreshTabs();
        return false;
    }

    /// <summary>Espera a que acabe el cambio que esté en marcha: con otro documento delante, se perdería.</summary>
    private async Task SettledAsync()
    {
        string waiting = T("Terminando lo que está en marcha…");
        if (_editGate.CurrentCount == 0) SetStatus(waiting);
        await _editGate.WaitAsync();
        _editGate.Release();
        if (_status.Text == waiting) SetStatus("");
    }

    private void ShowTab(DocTab? tab)
    {
        DocTab? before = _tab;
        double beforeAt = MainPosition, secondAt = _second?.Position ?? 0;
        _following = true;
        if (_tab is { } old && _tabs.Contains(old))
        {
            old.Page = CurrentPage();
            (old.Zoom, old.FitWidth, old.FitPage, old.Offset, old.Thumbs) = (_zoom, _fitWidth, _fitPage, _scroll.Offset, _leftPanel.IsVisible || _tool == Tool.Organize && old.Session.PageCount > 1);
        }
        if (_session is not null) _session.Changed -= OnSessionChanged;
        _tab = tab;
        SetSession(tab?.Session, tab);
        RefreshTabs();
        SecondAfterTab(before, beforeAt, secondAt);
    }

    private void CloseTabNow(DocTab tab)
    {
        RememberPlace(tab);
        int at = _tabs.IndexOf(tab);
        _tabs.Remove(tab);
        if (tab == _secondTab && tab != _tab) { DropSecond(); ArrangeHalves(); }
        if (_signedAccepted == tab.Session) _signedAccepted = null;
        if (tab == _tab) ShowTab(_tabs.Count == 0 ? null : _tabs[Math.Min(at, _tabs.Count - 1)]);
        else RefreshTabs();
        tab.Session.Dispose();
    }

    private void CloseAllTabs()
    {
        List<DocTab> all = [.. _tabs];
        _tabs.Clear();
        DropSecond();
        ArrangeHalves();
        ShowTab(null);
        foreach (DocTab tab in all) tab.Session.Dispose();
    }

    private async Task<bool> CloseTabAsync(DocTab tab)
    {
        await SettledAsync();
        if (!await (tab == _tab ? CommitOutAsync() : CommitAllAsync()) || !_tabs.Contains(tab)) return false;
        if (tab.Session.Dirty)
        {
            if (tab != _tab) ShowTab(tab);
            if (!await ConfirmDiscardAsync() || !_tabs.Contains(tab)) return false;
        }
        CloseEditor();
        CloseTabNow(tab);
        if (_tab is null) SetStatus(T("Documento cerrado."));
        return true;
    }

    private void StepTab(int step)
    {
        if (_tabs.Count < 2 || _tab is null) return;
        _ = SwitchTabAsync(_tabs[(_tabs.IndexOf(_tab) + step + _tabs.Count) % _tabs.Count]);
    }

    /// <summary>Lo que se esté escribiendo se aplica antes de irse a otro documento.</summary>
    private async Task SwitchTabAsync(DocTab tab)
    {
        if (tab == _tab) return;
        await SettledAsync();
        if (!await (tab == _tab ? CommitOutAsync() : CommitAllAsync()) || !_tabs.Contains(tab)) return;
        CloseEditor();
        CloseOverlayText();
        ShowTab(tab);
        SetStatus(tab.Session.DisplayName);
    }

    private void RefreshTabs()
    {
        if (_tabBar is null) return;
        _tabBar.IsVisible = _tabs.Count > 1 && _beforeFullScreen is null;
        _tabStrip.Children.Clear();
        foreach (DocTab tab in _tabs)
        {
            DocTab own = tab;
            bool now = tab == _tab;
            var close = new Button { Content = Icons.Make(Icons.Close, 9), Background = Brushes.Transparent, Padding = new Thickness(4), VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(close, T("Cerrar (Ctrl+W)"));
            close.Click += (_, e) => { e.Handled = true; _ = CloseTabAsync(own); };
            var item = new Border
            {
                Background = now ? Paleta.Chrome : Brushes.Transparent, CornerRadius = new CornerRadius(5, 5, 0, 0), Padding = new Thickness(12, 4, 4, 5), Cursor = new Cursor(StandardCursorType.Hand),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 6,
                    Children =
                    {
                        new Label { Text = (tab.Session.Dirty ? "• " : "") + tab.Session.DisplayName, MaxWidth = 200, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Foreground = now ? Paleta.TextMain : Paleta.TextMuted, FontWeight = now ? FontWeight.SemiBold : FontWeight.Normal },
                        close
                    }
                }
            };
            ToolTip.SetTip(item, tab.Session.FilePath ?? tab.Session.DisplayName);
            if (!now) item.ContextMenu = new ContextMenu { Items = { Item(T("Ver al lado"), "", () => ShowSecond(own, own.StartAt ?? own.Page)) } };
            item.PointerPressed += (_, e) =>
            {
                e.Handled = true;
                if (e.GetCurrentPoint(item).Properties.IsMiddleButtonPressed) _ = CloseTabAsync(own); else if (e.GetCurrentPoint(item).Properties.IsRightButtonPressed) e.Handled = false; else _ = SwitchTabAsync(own);
            };
            _tabStrip.Children.Add(item);
            if (now) Dispatcher.UIThread.Post(item.BringIntoView, DispatcherPriority.Background);
        }
    }
}
