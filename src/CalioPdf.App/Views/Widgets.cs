using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CalioPdf.Core.Rendering;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Una miniatura del panel izquierdo.</summary>
public sealed class ThumbItem : Border
{
    private readonly StackPanel _stack = new() { Spacing = 4 };
    public bool Selected
    {
        set => Background = value ? Paleta.AccentSoft : Brushes.Transparent;
    }

    private readonly Image _image = new() { Width = 120, Stretch = Stretch.Uniform };
    private readonly Border _frame;
    public int PageIndex { get; }
    public int Version { get; private set; } = -1;

    public ThumbItem(int pageIndex)
    {
        PageIndex = pageIndex;
        Child = _stack;
        Padding = new Thickness(8, 6);
        CornerRadius = new CornerRadius(4);
        Background = Brushes.Transparent;
        Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
        _frame = new Border
        {
            Child = new Panel { Children = { _image, _view } },
            Background = Brushes.White,
            MinHeight = 150,
            BorderBrush = Paleta.Divider,
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _stack.Children.Add(_frame);
        _stack.Children.Add(_number);
        SetLabel(null);
    }

    private readonly Label _number = new() { HorizontalAlignment = HorizontalAlignment.Center, FontSize = 12, Foreground = Paleta.TextMuted, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 128 };
    /// <summary>Su etiqueta de página; null, el número. Con etiqueta, el número se dice al pasar el puntero.</summary>
    public void SetLabel(string? label)
    {
        _number.Text = label ?? (PageIndex + 1).ToString();
        Avalonia.Controls.ToolTip.SetTip(_number, label is null ? null : T($"{label} · página {PageIndex + 1}"));
    }
    public string Shown => _number.Text ?? "";

    public void Outdate() => Version = -1;

    private readonly Border _view = new() { BorderBrush = Paleta.AccentBrush, BorderThickness = new Thickness(1.5), Background = new SolidColorBrush(Color.Parse("#221473E6")), IsVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
    /// <summary>La parte de la página que se ve en la ventana, de 0 a 1. Null, o si se ve entera, sin recuadro.</summary>
    public void ShowView(Rect? part)
    {
        Size size = _image.Bounds.Size;
        if (part is not { } p || size.Width < 1 || p.Width > 0.98 && p.Height > 0.98 || p.Width <= 0 || p.Height <= 0) { _view.IsVisible = false; return; }
        (_view.Width, _view.Height, _view.Margin) = (Math.Max(4, p.Width * size.Width), Math.Max(4, p.Height * size.Height), new Thickness(p.X * size.Width, p.Y * size.Height, 0, 0));
        _view.IsVisible = true;
    }

    /// <summary>Dónde se ha pulsado, de 0 a 1; null fuera de la página.</summary>
    public Point? PlaceOf(Avalonia.Input.PointerEventArgs e)
    {
        Point at = e.GetPosition(_image);
        Size size = _image.Bounds.Size;
        return size.Width < 1 || at.X < 0 || at.Y < 0 || at.X > size.Width || at.Y > size.Height ? null : new Point(at.X / size.Width, at.Y / size.Height);
    }

    public void SetBitmap(PageBitmap page, int version, double renderScaling)
    {
        // A 96 ppp, como las páginas: la imagen se encoge a 120 DIP con Stretch y queda nítida en pantallas al 125 %.
        var bitmap = new WriteableBitmap(new PixelSize(page.Width, page.Height), new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (ILockedFramebuffer buffer = bitmap.Lock())
            for (int y = 0; y < page.Height; y++)
                System.Runtime.InteropServices.Marshal.Copy(page.Bgra, y * page.Stride, buffer.Address + y * buffer.RowBytes, page.Stride);
        (_image.Source as IDisposable)?.Dispose();
        _image.Source = bitmap;
        _frame.MinHeight = 0;
        Version = version;
    }
}

/// <summary>Diálogos sencillos y modales.</summary>
public static class Dialogs
{
    /// <summary>El alto que puede ocupar lo de dentro de un diálogo en la pantalla donde está <paramref name="owner"/>, sin pasar de <paramref name="most"/>.
    /// En un portátil de 1366 × 768 al 125 % quedan 566 puntos: sin esto, los botones caían fuera de la pantalla. <paramref name="around"/>: la barra de título, los
    /// márgenes y los botones.</summary>
    public static double Room(Window owner, double most, double around = 150)
    {
        var screen = owner.Screens.ScreenFromWindow(owner) ?? owner.Screens.Primary;
        if (screen is null) return most;
        double scaling = screen.Scaling > 0 ? screen.Scaling : 1;
        // La zona útil no cuenta la barra de tareas; por si no se sabe (pasa en Linux), se descuenta siempre.
        double usable = Math.Min(screen.WorkingArea.Height, screen.Bounds.Height - 48 * scaling) / scaling;
        return Math.Clamp(usable - around, 160, most);
    }

    /// <summary>Una lista larga dentro de un formulario: se desplaza ella sola, y lo que va encima y debajo queda siempre a la vista.</summary>
    /// <param name="around">Lo que ocupa el resto del formulario.</param>
    public static ScrollViewer Rows(Window owner, Control rows, double around) =>
        new() { Content = rows, MaxHeight = Math.Max(110, Room(owner, 720) - around), HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, AllowAutoHide = false };

    /// <summary>Lo que cuesta (una miniatura) se hace cuando la fila llega a verse, no todas a la vez: un juego tiene cientos de hojas.</summary>
    public static void WhenSeen(Control row, Func<Task> show)
    {
        bool done = false;
        row.EffectiveViewportChanged += async (_, e) => { if (done || !e.EffectiveViewport.Intersects(new Rect(row.Bounds.Size))) return; done = true; await show(); };
    }

    private static ScrollViewer Fitted(Window owner, Control content) =>
        new() { Content = content, MaxHeight = Room(owner, 900), HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };

    /// <summary>Pide un número entero entre <paramref name="min"/> y <paramref name="max"/>; null si se cancela.</summary>
    public static async Task<int?> AskNumberAsync(Window owner, string title, string message, int min, int max, int value)
    {
        int? result = null;
        var dialog = new Window
        {
            Title = title,
            Width = 400,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Background = Paleta.Chrome
        };
        var number = new NumericUpDown { Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max), Increment = 1, FormatString = "0", Width = 120, HorizontalAlignment = HorizontalAlignment.Left };
        var cancel = new Button { Content = T("Cancelar"), Padding = new Thickness(14, 6), IsCancel = true };
        var ok = new Button { Content = T("Aceptar"), Padding = new Thickness(14, 6), IsDefault = true, Background = Paleta.AccentBrush, Foreground = Brushes.White };
        cancel.Click += (_, _) => dialog.Close();
        ok.Click += (_, _) => { result = (int?)number.Value; dialog.Close(); };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 14,
            Children =
            {
                new Label { Text = message, TextWrapping = TextWrapping.Wrap, Foreground = Paleta.TextMain },
                number,
                // La acción principal, a la derecha.
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, ok } }
            }
        };
        await dialog.ShowDialog(owner);
        return result;
    }

    /// <summary>Un formulario modal. <paramref name="accept"/> devuelve false si falta algo, y entonces no se cierra.</summary>
    public static async Task<bool> FormAsync(Window owner, string title, double width, Control content, string okText, Func<bool>? accept = null)
    {
        bool result = false;
        var dialog = new Window
        {
            Title = title, Width = width, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, Background = Paleta.Chrome
        };
        var cancel = new Button { Content = T("Cancelar"), Padding = new Thickness(14, 6), IsCancel = true };
        var ok = new Button { Content = okText, Padding = new Thickness(14, 6), IsDefault = true, Background = Paleta.AccentBrush, Foreground = Brushes.White };
        cancel.Click += (_, _) => dialog.Close();
        ok.Click += (_, _) => { if (accept?.Invoke() == false) return; result = true; dialog.Close(); };
        // Si solo se enseña algo, no hay nada que cancelar.
        if (okText == T("Cerrar")) (cancel.IsVisible, cancel.IsCancel, ok.IsCancel) = (false, false, true);
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20), Spacing = 16,
            Children = { Fitted(owner, content), new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, ok } } }
        };
        Current = (dialog, ok);
        await dialog.ShowDialog(owner);
        Current = null;
        return result;
    }

    /// <summary>El formulario abierto, para las pruebas con guion.</summary>
    internal static (Window Window, Button Ok)? Current { get; set; }

    /// <summary>Pide un texto (o una contraseña); null si se cancela.</summary>
    public static async Task<string?> AskTextAsync(Window owner, string title, string message, bool secret = false, string value = "")
    {
        var box = new TextBox { Text = value, PasswordChar = secret ? '●' : '\0' };
        box.AttachedToVisualTree += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => { box.Focus(); box.SelectAll(); });
        bool ok = await FormAsync(owner, title, 420, new StackPanel { Spacing = 10, Children = { new Label { Text = message, TextWrapping = TextWrapping.Wrap, Foreground = Paleta.TextMain }, box } }, T("Aceptar"));
        return ok ? box.Text ?? "" : null;
    }

    public static async Task<string> AskAsync(Window owner, string title, string message, params string[] buttons)
    {
        string result = buttons.Length > 0 ? buttons[^1] : "";
        var dialog = new Window
        {
            Title = title,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Background = Paleta.Chrome
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        for (int i = 0; i < buttons.Length; i++)
        {
            string label = buttons[i];
            var button = new Button { Content = label, Padding = new Thickness(14, 6), IsDefault = i == 0, IsCancel = i == buttons.Length - 1 };
            if (i == 0) { button.Background = Paleta.AccentBrush; button.Foreground = Brushes.White; }
            button.Click += (_, _) => { result = label; dialog.Close(); };
            row.Children.Add(button);
        }
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 18,
            Children =
            {
                Fitted(owner, new Label { Text = message, TextWrapping = TextWrapping.Wrap, Foreground = Paleta.TextMain }),
                row
            }
        };
        // Un aviso puede salir sobre un formulario: al cerrarlo, los guiones vuelven a ver el de abajo.
        var below = Current;
        Current = (dialog, (Button)row.Children[0]);
        await dialog.ShowDialog(owner);
        Current = below;
        return result;
    }
}
