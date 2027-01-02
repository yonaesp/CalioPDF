using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using KillerPdf.Engine.Authoring;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Los controles de formato: fuente, tamaño, color, alternancias. Avisan solo cuando los cambia el usuario.</summary>
public static class FormatControls
{
    public static string Hex(PdfRgbColor c) => $"#{(int)Math.Round(c.Red * 255):X2}{(int)Math.Round(c.Green * 255):X2}{(int)Math.Round(c.Blue * 255):X2}";

    /// <summary>Un número. Avisa cuando el usuario deja de cambiarlo un instante, no a cada paso.</summary>
    public static Control Number(double value, double min, double max, double step, string format, string tip, Action<double> changed)
    {
        var box = new NumericUpDown
        {
            Minimum = (decimal)min, Maximum = (decimal)max, Increment = (decimal)step, FormatString = format,
            Value = (decimal)Math.Clamp(value, min, max), Width = 118, MinHeight = 30, FontSize = 13
        };
        ToolTip.SetTip(box, tip);
        double last = value;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        void Fire()
        {
            timer.Stop();
            if (box.Value is not { } typed) return;
            // Lo tecleado no lo limita el control: un valor fuera de sus topes llegaba al objeto, y su ficha dejaba de valer.
            double v = Math.Clamp((double)typed, min, max);
            if (Math.Abs(v - (double)typed) > 1e-9 && !box.IsKeyboardFocusWithin) box.Value = (decimal)v;
            if (Math.Abs(v - last) < 1e-6) return;
            last = v;
            changed(last);
        }
        timer.Tick += (_, _) => Fire();
        box.ValueChanged += (_, _) => { timer.Stop(); timer.Start(); };
        MainWindow.PanelBox.On(box, tip, () => box.Value is { } typed && Math.Abs((double)typed - last) >= 1e-6, Fire);
        return box;
    }

    /// <summary>Un número que puede no estar. Vacío, null.</summary>
    public static NumericUpDown Optional(double? value, double max, double step, string format, string tip, Action<double?> changed)
    {
        var box = new NumericUpDown { Minimum = 0, Maximum = (decimal)max, Increment = (decimal)step, FormatString = format, Value = value is { } v ? (decimal)Math.Clamp(v, 0, max) : null, Width = 118, MinHeight = 30, FontSize = 13 };
        ToolTip.SetTip(box, tip);
        decimal? last = box.Value;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        void Fire()
        {
            timer.Stop();
            if (box.Value == last) return;
            last = box.Value;
            changed((double?)last);
        }
        timer.Tick += (_, _) => Fire();
        box.ValueChanged += (_, _) => { timer.Stop(); timer.Start(); };
        MainWindow.PanelBox.On(box, tip, () => box.Value != last, Fire);
        return box;
    }

    public static Control Letter(string text, bool bold = false, bool italic = false, TextDecorationCollection? decoration = null) => new Label
    {
        Text = text, FontSize = 14, TextDecorations = decoration, HorizontalAlignment = HorizontalAlignment.Center,
        FontWeight = bold ? FontWeight.Bold : FontWeight.Normal, FontStyle = italic ? FontStyle.Italic : FontStyle.Normal
    };

    /// <summary>Un botón del mismo aspecto que los que se quedan marcados.</summary>
    public static Button Press(Control content, string tip)
    {
        var button = new Button
        {
            Content = content, MinWidth = 32, Height = 30, Padding = new Thickness(6, 2), Background = Brushes.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(button, tip);
        Avalonia.Automation.AutomationProperties.SetName(button, tip);
        return button;
    }

    public static ToggleButton Toggle(Control content, string tip, bool value, Action<bool> changed)
    {
        var toggle = new ToggleButton
        {
            Content = content, IsChecked = value, MinWidth = 32, Height = 30, Padding = new Thickness(6, 2),
            Background = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
        };
        // Marcado se nota por el fondo claro, y la letra sigue siendo negra.
        toggle.Resources["ToggleButtonBackgroundChecked"] = Paleta.Checked;
        toggle.Resources["ToggleButtonBackgroundCheckedPointerOver"] = Paleta.CheckedHover;
        toggle.Resources["ToggleButtonForegroundChecked"] = Paleta.TextMain;
        toggle.Resources["ToggleButtonForegroundCheckedPointerOver"] = Paleta.TextMain;
        ToolTip.SetTip(toggle, tip);
        toggle.Click += (_, _) => changed(toggle.IsChecked == true);
        return toggle;
    }

    private static readonly string[] Palette =
    [
        "#000000", "#434343", "#666666", "#999999", "#CCCCCC", "#EFEFEF", "#FFFFFF", "#7B4B2A",
        "#C00000", "#FF0000", "#FF9900", "#FFD400", "#38A169", "#00A3A3", "#1473E6", "#7030A0",
        "#F4B6B6", "#FFD9B3", "#FFF2A8", "#CDEBC5", "#BFE8E8", "#C6DCF9", "#DCCBF0", "#F6C9DD"
    ];

    public static Button ColorButton(string? current, bool allowNone, string tip, Action<string?> changed)
    {
        var swatch = new Border { Width = 34, Height = 16, BorderBrush = Paleta.TextMuted, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2) };
        var none = new Label { Text = T("sin"), FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Paleta.TextMuted };
        void Show(string? hex)
        {
            swatch.Background = hex is null ? Brushes.White : new SolidColorBrush(Color.Parse(hex));
            swatch.Child = hex is null ? none : null;
        }
        Show(current);
        var button = new Button { Content = swatch, Padding = new Thickness(8, 6), Height = 30 };
        ToolTip.SetTip(button, tip);
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        void Pick(string? hex) { Show(hex); flyout.Hide(); changed(hex); }
        var grid = new UniformGrid { Columns = 8 };
        foreach (string hex in Palette)
        {
            var cell = new Button
            {
                Width = 24, Height = 24, Margin = new Thickness(2), Padding = new Thickness(0), CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1),
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
                Content = new Border { Background = new SolidColorBrush(Color.Parse(hex)), CornerRadius = new CornerRadius(2), BorderBrush = Paleta.Divider, BorderThickness = new Thickness(1) }
            };
            ToolTip.SetTip(cell, hex);
            cell.Click += (_, _) => Pick(hex);
            grid.Children.Add(cell);
        }
        var code = new TextBox { Text = current ?? "", PlaceholderText = T("#RRGGBB"), Width = 110, FontSize = 13 };
        void PickCode()
        {
            string typed = "#" + (code.Text ?? "").Trim().TrimStart('#').ToUpperInvariant();
            if (typed.Length == 7 && Color.TryParse(typed, out _)) Pick(typed);
        }
        code.KeyDown += (_, e) => { if (e.Key == Key.Enter) { PickCode(); e.Handled = true; } };
        var use = new Button { Content = T("Usar"), Padding = new Thickness(10, 5) };
        use.Click += (_, _) => PickCode();
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { code, use } };
        if (allowNone)
        {
            var clear = new Button { Content = T("Sin color"), Padding = new Thickness(10, 5) };
            clear.Click += (_, _) => Pick(null);
            row.Children.Insert(0, clear);
        }
        flyout.Content = new StackPanel { Spacing = 8, Children = { grid, row } };
        button.Flyout = flyout;
        return button;
    }

    public static Control Row(string label, Control control)
    {
        DockPanel.SetDock(control, Dock.Right);
        // Varias filas dicen lo mismo al pasar por encima («En puntos»): se distinguen por su rótulo.
        if (MainWindow.PanelBox.Of(control) is { } box) box.Name = label;
        return new DockPanel
        {
            Children = { control, new Label { Text = label, FontSize = 12.5, Foreground = Paleta.TextMain, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap } }
        };
    }
}
