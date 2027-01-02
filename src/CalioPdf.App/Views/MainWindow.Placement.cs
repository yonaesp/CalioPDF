using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;

namespace CalioPdf.App.Views;

/// <summary>Dónde se abre la ventana. La primera vez, maximizada (al centrarla con un tamaño fijo, en una pantalla
/// pequeña o al 125 % sobresalía por arriba). Después, donde la dejó el usuario, siempre dentro de la zona útil de una
/// pantalla que exista (sin la barra de tareas).</summary>
public sealed partial class MainWindow
{
    internal sealed record Placement(int X, int Y, double Width, double Height, bool Maximized);

    private static string PlacementPath => Path.Combine(CrashLog.Folder, "ventana.json");

    /// <summary>Último tamaño y posición sin maximizar: es lo que se guarda aunque se cierre maximizada.</summary>
    private PixelRect? _normalBounds;

    /// <summary>Se llama desde el constructor. Con <paramref name="fixedSize"/> (pruebas con guion) no se lee ni se guarda nada.</summary>
    private void SetupPlacement(bool fixedSize)
    {
        if (fixedSize) return;
        Placement? saved = null;
        try
        {
            if (File.Exists(PlacementPath)) saved = JsonSerializer.Deserialize(File.ReadAllText(PlacementPath), AppJson.Default.Placement);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }

        if (saved is not null)
        {
            // Si las pantallas aún no se conocen (pasa en X11), se pone tal cual y KeepInsideScreen lo encaja al abrir.
            var (position, width, height) = Fit(saved) ?? (new PixelPoint(saved.X, saved.Y), saved.Width, saved.Height);
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = position;
            Width = Math.Max(MinWidth, width);
            Height = Math.Max(MinHeight, height);
            if (saved.Maximized) WindowState = WindowState.Maximized;
        }
        else
        {
            // Al desmaximizar, un tamaño que quepa en esta pantalla, no los 1280 × 820 fijos.
            if (Screens.Primary is { } primary)
            {
                double scaling = primary.Scaling > 0 ? primary.Scaling : 1;
                Width = Math.Max(MinWidth, Math.Min(Width, primary.WorkingArea.Width / scaling * 0.9));
                Height = Math.Max(MinHeight, Math.Min(Height, (primary.WorkingArea.Height / scaling - 40) * 0.9));
            }
            WindowState = WindowState.Maximized;
        }

        PositionChanged += (_, _) => RememberNormalBounds();
        Resized += (_, _) => RememberNormalBounds();
        Opened += (_, _) => { KeepInsideScreen(); StartRoutines(); };
        Closed += (_, _) => { SavePlacement(); RememberOpen(); };
    }

    /// <summary>Lo que corre solo mientras el programa está abierto. En las pruebas no arranca, salvo con «real on».</summary>
    private void StartRoutines() { StartRescue(); WatchTray(); StartWatching(); _ = LoadKeptAsync(); _ = Task.Run(ForgetOldCopies); }

    /// <summary>El sitio guardado, encajado en la pantalla donde cae su centro (o null si esa pantalla ya no está).</summary>
    private (PixelPoint Position, double Width, double Height)? Fit(Placement p)
    {
        IReadOnlyList<Screen> screens = Screens.All;
        if (screens.Count == 0 || p.Width < 200 || p.Height < 150 || p.Width > 20000 || p.Height > 20000) return null;
        Screen? screen = screens.FirstOrDefault(s =>
        {
            double scale = s.Scaling > 0 ? s.Scaling : 1;
            var center = new PixelPoint(p.X + (int)(p.Width * scale / 2), p.Y + (int)(p.Height * scale / 2));
            return s.WorkingArea.Contains(center);
        });
        if (screen is null) return null;
        double scaling = screen.Scaling > 0 ? screen.Scaling : 1;
        PixelRect area = screen.WorkingArea;
        // Margen para el marco y la barra de título, que van fuera del tamaño de cliente.
        const int frame = 40;
        double width = Math.Min(p.Width, (area.Width - 16) / scaling);
        double height = Math.Min(p.Height, (area.Height - frame) / scaling);
        int x = Math.Clamp(p.X, area.X, Math.Max(area.X, area.Right - (int)(width * scaling)));
        int y = Math.Clamp(p.Y, area.Y, Math.Max(area.Y, area.Bottom - (int)(height * scaling) - frame));
        return (new PixelPoint(x, y), width, height);
    }

    /// <summary>Red de seguridad al abrir: si la barra de título queda por encima de la zona útil, la ventana baja; si no
    /// cabe de alto, se maximiza.</summary>
    private void KeepInsideScreen()
    {
        if (WindowState != WindowState.Normal || Screens.ScreenFromWindow(this) is not { } screen) return;
        PixelRect area = screen.WorkingArea;
        double scaling = screen.Scaling > 0 ? screen.Scaling : 1;
        Size frame = FrameSize ?? new Size(Width, Height + 32);
        int frameHeight = (int)Math.Ceiling(frame.Height * scaling);
        if (frameHeight > area.Height) { WindowState = WindowState.Maximized; return; }
        int y = Math.Clamp(Position.Y, area.Y, area.Bottom - frameHeight);
        int x = Math.Clamp(Position.X, area.X, Math.Max(area.X, area.Right - (int)Math.Ceiling(frame.Width * scaling)));
        if (x != Position.X || y != Position.Y) Position = new PixelPoint(x, y);
    }

    private void RememberNormalBounds()
    {
        if (WindowState != WindowState.Normal) return;
        _normalBounds = new PixelRect(Position, new PixelSize((int)Width, (int)Height));
    }

    private void SavePlacement()
    {
        PixelRect bounds = _normalBounds ?? new PixelRect(Position, new PixelSize((int)Width, (int)Height));
        var placement = new Placement(bounds.X, bounds.Y, bounds.Width, bounds.Height, (_beforeFullScreen?.State ?? WindowState) == WindowState.Maximized);
        try
        {
            Directory.CreateDirectory(CrashLog.Folder);
            File.WriteAllText(PlacementPath, JsonSerializer.Serialize(placement, AppJson.Default.Placement));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
