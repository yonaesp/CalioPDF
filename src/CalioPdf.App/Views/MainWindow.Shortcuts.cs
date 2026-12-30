using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Rendering;

namespace CalioPdf.App.Views;

/// <summary>Los atajos de teclado. De esta tabla salen a la vez lo que hace cada tecla y la lista que se enseña en la guía. Las teclas son las
/// de Acrobat siempre que la función es la misma.</summary>
public partial class MainWindow
{
    /// <param name="Keys">Como se lee: «Ctrl+Mayús+D».</param>
    /// <param name="Run">Sin acción: la tecla la atiende otra parte del programa, y aquí solo se cuenta.</param>
    private sealed record Shortcut(string Group, string Keys, string What, Key Key = Key.None, KeyModifiers Held = KeyModifiers.None, Action? Run = null)
    {
        /// <summary>Una tecla suelta que elige una herramienta: se puede apagar.</summary>
        public bool Single => Run is not null && (Held & KeyModifiers.Control) == 0 && Key is >= Key.A and <= Key.Z;
    }

    private const string ToolKeys = "Herramientas con una tecla", MoveKeys = "Moverse por el documento", PickKeys = "Elegir y mover", TextKeys = "Seleccionar texto", PageKeys = "Páginas", FileKeys = "Documento";

    private Shortcut[]? _shortcuts;
    private Shortcut[] Shortcuts => _shortcuts ??=
    [
        One(ToolKeys, Key.V, "Seleccionar", () => SetTool(Tool.Select)),
        One(ToolKeys, Key.H, "Mano, para moverte por la página", () => SetTool(Tool.Hand)),
        new(ToolKeys, "Espacio", "Mantenla para tener la mano un momento"),
        One(ToolKeys, Key.T, "Editar texto e imágenes", () => SetTool(Tool.EditText)),
        One(ToolKeys, Key.X, "Añadir texto", () => _ = PlaceAsync(OverlayKind.Text)),
        One(ToolKeys, Key.S, "Nota", () => _ = PlaceAsync(OverlayKind.Note)),
        One(ToolKeys, Key.U, "Resaltar, o la última marca de texto usada", () => _ = PlaceAsync(_lastMark)),
        Up(ToolKeys, Key.U, "Pasar de resaltar a subrayar y a tachar", () => _ = PlaceAsync(NextOf(Marks, _lastMark))),
        One(ToolKeys, Key.K, "Sello", () => _ = AddStampAsync()),
        One(ToolKeys, Key.D, "Dibujar: la última forma usada", () => _ = PlaceAsync(_lastShape)),
        Up(ToolKeys, Key.D, "Pasar a la forma siguiente: rectángulo, elipse, línea, flecha, nube…", () => _ = PlaceAsync(NextOf(Shapes, _lastShape))),
        One(ToolKeys, Key.Q, "Nube", () => _ = PlaceAsync(OverlayKind.Cloud)),
        One(ToolKeys, Key.J, "Adjuntar un fichero en la página", () => _ = AttachHereAsync()),
        One(ToolKeys, Key.L, "Enlace", () => _ = AddLinkAsync()),
        One(ToolKeys, Key.C, "Recortar la página", () => _ = CropByHandAsync()),
        One(ToolKeys, Key.A, "Preparar un formulario", () => _ = PrepareFormAsync()),
        Up(ToolKeys, Key.Y, "Tachar datos", () => _ = RedactZonesAsync()),
        One(ToolKeys, Key.Z, "Ampliar la zona que marques", () => _ = ZoomZoneAsync()),
        One(ToolKeys, Key.G, "Instantánea: copiar una zona como imagen o como texto", () => _ = SnapshotAsync()),
        new(ToolKeys, "Esc", "Dejar lo que se estaba haciendo"),

        new(PickKeys, "Arrastrar", "En «Editar», coge los textos que toca el marco"),
        new(PickKeys, "Ctrl+Arrastrar", "Coge todo: también recuadros, líneas e imágenes"),
        new(PickKeys, "Mayús+Arrastrar", "Suma a lo que ya estaba elegido"),
        new(PickKeys, "Mayús+Clic", "Pone o quita uno"),
        new(PickKeys, "Ctrl+A", "En «Editar», todo lo de la página"),
        new(PickKeys, "← ↑ → ↓", "Mover lo elegido; con Mayús, más deprisa"),
        new(PickKeys, "Supr", "Borrar lo elegido"),
        new(PickKeys, "Ctrl+C, Ctrl+V", "Copiar y pegar lo añadido"),
        new(PickKeys, "Ctrl+Mayús+C, Ctrl+Mayús+V", "Copiar el formato y pegarlo en otro"),
        new(PickKeys, "Mayús al colocar", "Seguir poniendo marcas, sellos o firmas hasta soltarla"),

        new(TextKeys, "Doble clic, triple clic", "Elegir una palabra o una línea"),
        new(TextKeys, "Mayús+← ↑ → ↓", "Alargar o acortar lo seleccionado; con Ctrl, por palabras"),
        new(TextKeys, "Ctrl+A", "Todo el texto de la página"),
        new(TextKeys, "Ctrl+C", "Copiar"),

        On(MoveKeys, Key.Home, "Inicio", "Primera página", () => GoToPage(0)),
        On(MoveKeys, Key.End, "Fin", "Última página", () => GoToPage(_pages.Count - 1)),
        new(MoveKeys, "Rueda pulsada", "Arrastrar la página, con cualquier herramienta; también con Espacio"),
        new(MoveKeys, "Mayús y rueda", "Moverse a los lados"),
        new(MoveKeys, "← →", "Página anterior y siguiente"),
        On(MoveKeys, Key.PageUp, "Ctrl+Re Pág", "Página anterior", () => GoToPage(CurrentPage() - _pagesPanel.Columns), KeyModifiers.Control),
        On(MoveKeys, Key.PageDown, "Ctrl+Av Pág", "Página siguiente", () => GoToPage(CurrentPage() + _pagesPanel.Columns), KeyModifiers.Control),
        On(MoveKeys, Key.N, "Ctrl+Mayús+N", "Ir a una página", FocusPageBox, KeyModifiers.Control | KeyModifiers.Shift),
        new(MoveKeys, "Alt+← Alt+→", "Volver a la vista de antes, y a la siguiente"),
        new(MoveKeys, "Ctrl++ Ctrl+-", "Acercar y alejar; con Ctrl y la rueda, hacia el puntero"),
        new(MoveKeys, "Ctrl+0", "La página entera"),
        new(MoveKeys, "Ctrl+1", "Tamaño real"),
        new(MoveKeys, "Ctrl+2", "A lo ancho"),
        new(MoveKeys, "Ctrl+Tab", "Pasar al documento siguiente"),
        new(MoveKeys, "F11", "Pantalla completa"),

        On(PageKeys, Key.I, "Ctrl+Mayús+I", "Insertar páginas de otro PDF", () => { SetTool(Tool.Organize); _ = InsertFromFileAsync(); }, KeyModifiers.Control | KeyModifiers.Shift),
        On(PageKeys, Key.T, "Ctrl+Mayús+T", "Página en blanco detrás de esta", () =>
        {
            int like = CurrentPage();
            _ = PageOperationAsync(like + 1, (b, p) => PageOperations.InsertBlank(b, p, like), "Página en blanco insertada.", goTo: like + 1);
        }, KeyModifiers.Control | KeyModifiers.Shift),
        On(PageKeys, Key.D, "Ctrl+Mayús+D", "Eliminar esta página", () =>
        {
            if (_pages.Count < 2) { SetStatus("Es la única página del documento."); return; }
            _ = PageOperationAsync(CurrentPage(), (b, p) => PageOperations.Delete(b, [p]), "Página eliminada. Deshacer la recupera.");
        }, KeyModifiers.Control | KeyModifiers.Shift),

        new(FileKeys, "Ctrl+O", "Abrir"),
        new(FileKeys, "Ctrl+S", "Guardar; con Mayús, guardar como"),
        new(FileKeys, "Ctrl+P", "Imprimir"),
        On(FileKeys, Key.F4, "Ctrl+F4", "Cerrar el documento; también Ctrl+W", () => _ = CloseDocumentAsync(), KeyModifiers.Control),
        new(FileKeys, "Ctrl+Z Ctrl+Y", "Deshacer y rehacer"),
        new(FileKeys, "Ctrl+F", "Buscar; F3 va al siguiente"),
        new(FileKeys, "Ctrl+H", "Buscar y reemplazar"),
        new(FileKeys, "Ctrl+T", "Todas las herramientas"),
        On(FileKeys, Key.Y, "Ctrl+Mayús+Y", "Leer en voz alta", () => _ = ReadAloudAsync(), KeyModifiers.Control | KeyModifiers.Shift),
        new(FileKeys, "F4", "Mostrar u ocultar el panel de miniaturas"),
        On(FileKeys, Key.F4, "Mayús+F4", "Mostrar u ocultar el panel de herramientas", TogglePanel, KeyModifiers.Shift),
        On(FileKeys, Key.F5, "F5", "Volver a la página desde un panel", () => _scroll.Focus()),
        new(FileKeys, "Ctrl+K", "Preferencias"),
        new(FileKeys, "F1", "Esta guía")
    ];

    private static Shortcut One(string group, Key key, string what, Action run) => new(group, key.ToString(), what, key, KeyModifiers.None, run);
    private static Shortcut Up(string group, Key key, string what, Action run) => new(group, "Mayús+" + key, what, key, KeyModifiers.Shift, run);
    private static Shortcut On(string group, Key key, string keys, string what, Action run, KeyModifiers held = KeyModifiers.None) => new(group, keys, what, key, held, run);

    private static readonly OverlayKind[] Marks = [OverlayKind.Highlight, OverlayKind.Underline, OverlayKind.StrikeOut];
    private static readonly OverlayKind[] Shapes = [OverlayKind.Rectangle, OverlayKind.Ellipse, OverlayKind.Line, OverlayKind.Arrow, OverlayKind.Cloud, OverlayKind.Polygon, OverlayKind.PolyLine, OverlayKind.Ink];
    private OverlayKind _lastMark = OverlayKind.Highlight, _lastShape = OverlayKind.Rectangle;

    private static OverlayKind NextOf(OverlayKind[] all, OverlayKind now) => all[(Array.IndexOf(all, now) + 1) % all.Length];

    /// <summary>Las letras y las flechas son de quien tiene el foco si es un menú, una lista o algo en lo que se escribe.</summary>
    private bool KeysAreFree()
    {
        if (WritingOnPage) return false;
        for (Visual? v = FocusManager?.GetFocusedElement() as Visual; v is not null; v = v.GetVisualParent())
            if (v is TextBox or ComboBox or ListBox or TreeView or MenuBase or RangeBase or Calendar) return false;
        return true;
    }

    private bool _spaceHand;

    private bool ShortcutKey(Key key, KeyModifiers held)
    {
        if (_session is null || !KeysAreFree()) return false;
        if (key == Key.Space && held == KeyModifiers.None && _tool != Tool.Organize && FocusManager?.GetFocusedElement() is not Button)
        {
            if (!_spaceHand) { _spaceHand = true; foreach (PageView page in _pages) SetCursor(page, StandardCursorType.Hand); }
            return true;
        }
        if (Shortcuts.FirstOrDefault(s => s.Run is not null && s.Key == key && s.Held == held) is { } found)
        {
            if (found.Single && !_prefs.SingleKeys) return false;
            if (_tool == Tool.Organize && found.Group == MoveKeys && held == KeyModifiers.None) return false;
            found.Run!();
            return true;
        }
        if (_tool == Tool.Organize) return false;
        if ((held & KeyModifiers.Shift) != 0 && HasTextSelection && key is Key.Left or Key.Right or Key.Up or Key.Down && (held & KeyModifiers.Shift) != 0) { ExtendByKey(key, (held & KeyModifiers.Control) != 0); return true; }
        if (held != KeyModifiers.None) return false;
        bool wide = _scroll.Extent.Width > _scroll.Viewport.Width + 1;
        const double Step = 60;
        Vector by = key switch
        {
            Key.Up => new(0, -Step), Key.Down => new(0, Step), Key.Left when wide => new(-Step, 0), Key.Right when wide => new(Step, 0),
            Key.PageUp => new(0, -_scroll.Viewport.Height * 0.9), Key.PageDown => new(0, _scroll.Viewport.Height * 0.9), _ => default
        };
        if (by != default)
        {
            _scroll.Offset = new Vector(Math.Clamp(_scroll.Offset.X + by.X, 0, Math.Max(0, _scroll.Extent.Width - _scroll.Viewport.Width)),
                Math.Clamp(_scroll.Offset.Y + by.Y, 0, Math.Max(0, _scroll.Extent.Height - _scroll.Viewport.Height)));
            return true;
        }
        if (key is Key.Left or Key.Right) { GoToPage(CurrentPage() + (key == Key.Left ? -1 : 1) * _pagesPanel.Columns); return true; }
        return false;
    }

    private void ReleaseSpace()
    {
        if (!_spaceHand) return;
        _spaceHand = false;
        _panStart = null;
        foreach (PageView page in _pages) SetCursor(page, _tool == Tool.Hand ? StandardCursorType.Hand : StandardCursorType.Arrow);
    }

    /// <summary>Mayúsculas y las flechas alargan o acortan el texto seleccionado.</summary>
    private void ExtendByKey(Key key, bool word)
    {
        if (_session is not { } session || _textFocus is not { } focus) return;
        PageText text = session.Render.GetText(focus.Page);
        int at = focus.Letter;
        if (key is Key.Up or Key.Down)
        {
            PageLetter now = text.Letters[at];
            double height = Math.Max(4, now.Top - now.Bottom);
            // La línea de al lado es la primera que devuelve otra letra al alejarse.
            for (int i = 1; i <= 8 && at == focus.Letter; i++)
            {
                int hit = text.Hit((now.Left + now.Right) / 2, (now.Top + now.Bottom) / 2 + (key == Key.Up ? 1 : -1) * height * (0.6 + i * 0.5));
                if (hit >= 0 && Math.Abs(text.Letters[hit].Bottom - now.Bottom) > height * 0.5) at = hit;
            }
        }
        else
        {
            int step = key == Key.Left ? -1 : 1;
            bool Space(int i) => string.IsNullOrWhiteSpace(text.Letters[i].Text);
            do at += step; while (at > 0 && at < text.Letters.Count - 1 && (!text.Letters[at].HasBox || word && !Space(at + step)));
        }
        if (at < 0 || at >= text.Letters.Count) return;
        _textFocus = (focus.Page, at);
        ShowTextSelection();
        HideTextBar();
        SetStatus($"{SelectedText().Length} caracteres seleccionados · Ctrl+C los copia.");
    }

    private Task ZoomZoneAsync() => StartZoneAsync(new ZoneMode("Ampliar una zona", "Arrastra sobre lo que quieras ver más grande.", "Ampliar")
    {
        Immediate = true, OnlyLooks = true,
        Run = zones =>
        {
            var (index, area) = zones[^1];
            Rect box = _pages[index].FromUser(area);
            double zoom = _zoom * Math.Min(_scroll.Viewport.Width / Math.Max(4, box.Width), _scroll.Viewport.Height / Math.Max(4, box.Height)) * 0.95;
            StopZone();
            ApplyZoom(zoom);
            SetStatus("Alt+← vuelve a la vista de antes.");
            Dispatcher.UIThread.Post(() => Dispatcher.UIThread.Post(() =>
            {
                if (index >= _pages.Count) return;
                PageView page = _pages[index];
                Rect now = page.FromUser(area);
                _scroll.Offset = new Vector(Math.Max(0, page.Bounds.Left + _pagesPanel.Margin.Left + now.Center.X - _scroll.Viewport.Width / 2),
                    Math.Max(0, page.Bounds.Top + _pagesPanel.Margin.Top + now.Center.Y - _scroll.Viewport.Height / 2));
            }, DispatcherPriority.Background), DispatcherPriority.Loaded);
            return Task.FromResult(true);
        }
    });
}
