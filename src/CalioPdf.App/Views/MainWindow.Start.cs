using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CalioPdf.Core;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Los primeros minutos: las carpetas de la nube en la portada y ofrecerse, una sola vez, para abrir los PDF.</summary>
public sealed partial class MainWindow
{
    // ───────────────────────── La nube ─────────────────────────

    private readonly WrapPanel _clouds = new() { Orientation = Orientation.Horizontal, IsVisible = false };

    private async Task LookForCloudsAsync()
    {
        // En las pruebas no: en cada equipo saldría una portada distinta. Las pone la orden «clouds».
        if (!_testing) ShowClouds(await Task.Run(CloudFolders.Find));
    }

    /// <summary>Las que ya están en el equipo. Sin ninguna, la portada no dice nada.</summary>
    private void ShowClouds(IReadOnlyList<CloudFolder> found)
    {
        _clouds.Children.Clear();
        if (found.Count > 0) _clouds.Children.Add(new Label { Text = T("Abrir desde"), FontSize = 13, Foreground = Paleta.TextMuted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 8) });
        foreach (CloudFolder cloud in found)
        {
            var button = new Button
            {
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 7,
                    Children = { Icons.Make(Icons.Open, 15, Paleta.TextMuted), new Label { Text = cloud.Name, FontSize = 13, MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center } }
                },
                Background = Paleta.Chrome, BorderBrush = Paleta.Divider, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 7), Margin = new Thickness(0, 0, 8, 8)
            };
            ToolTip.SetTip(button, cloud.Path);
            button.Click += async (_, _) => OpenFileDialog(await StorageProvider.TryGetFolderFromPathAsync(cloud.Path));
            _clouds.Children.Add(button);
        }
        _clouds.IsVisible = found.Count > 0;
    }

    // ───────────────────────── El programa de los PDF ─────────────────────────

    /// <summary>Una sola vez, y cuando ya se ha usado: al que acaba de llegar no se le pide nada.</summary>
    private void OfferDefault()
    {
        Opened += (_, _) => Dispatcher.UIThread.Post(() => _ = LookForCloudsAsync(), DispatcherPriority.Background);
        Opened += (_, _) => DispatcherTimer.RunOnce(async () =>
        {
            if (_testing || _prefs.DefaultOffered || _prefs.Recent.Count < 3 || _updateBar.IsVisible || OperatingSystem.IsMacOS()) return;
            if (await Task.Run(DefaultProgram.IsOurs) == false && !_updateBar.IsVisible) ShowDefaultOffer();
        }, TimeSpan.FromSeconds(20));
    }

    private void ShowDefaultOffer()
    {
        _prefs.DefaultOffered = true;
        _prefs.Save();
        ShowUpdateBar(T($"¿Abrir siempre los PDF con {Brand.Name}?"),
            (T("No"), false, () => { _updateBar.IsVisible = false; SetStatus(T("De acuerdo. Si cambias de idea, está en Ayuda.")); }),
            (T("Sí, ver cómo"), true, () => { _updateBar.IsVisible = false; _ = BecomeDefaultAsync(); }));
    }

    private async Task BecomeDefaultAsync()
    {
        string title = T("Abrir siempre los PDF con este programa");
        if (await Task.Run(DefaultProgram.IsOurs) == true) { await Dialogs.AskAsync(this, title, T($"Los PDF ya se abren con {Brand.Name}."), T("Cerrar")); return; }
        if (Brand.Linux)
        {
            bool done = await Task.Run(Linux.LinuxServices.OpenPdfHere);
            await Dialogs.AskAsync(this, title, done ? T($"Hecho: los PDF se abren con {Brand.Name}.")
                : T($"Hay que hacerlo desde el gestor de archivos: botón derecho en un PDF, «Abrir con», elige {Brand.Name} y marca que sea siempre."), T("Cerrar"));
            return;
        }
        if (OperatingSystem.IsMacOS())
        {
            await Dialogs.AskAsync(this, title, T($"El Mac solo deja que lo elijas tú:\n\n1. En el Finder, haz clic en un PDF y pulsa ⌘I.\n2. En «Abrir con», elige {Brand.Name}.\n3. Pulsa «Cambiar todo…»."), T("Cerrar"));
            return;
        }
        string steps = DefaultProgram.OwnPage
            ? T($"Windows solo deja que lo elijas tú. En la ventana que se abre:\n\n1. Pulsa donde pone «.pdf». Si no lo ves, escribe .pdf en el buscador.\n2. Elige {Brand.Name}.\n3. Pulsa «Establecer valor predeterminado».")
            : T($"Windows solo deja que lo elijas tú. En la ventana que se abre:\n\n1. Baja hasta «Elegir aplicaciones predeterminadas por tipo de archivo».\n2. Busca «.pdf» y pulsa lo que hay al lado.\n3. Elige {Brand.Name}.");
        if (await Dialogs.AskAsync(this, title, steps, T("Abrir la configuración"), T("Ahora no")) != T("Abrir la configuración")) return;
        if (!await LaunchAsync(DefaultProgram.SettingsPage)) SetStatus(T("Windows no ha podido abrir la configuración. Está en Configuración › Aplicaciones › Aplicaciones predeterminadas."), Paleta.Bad);
    }
}
