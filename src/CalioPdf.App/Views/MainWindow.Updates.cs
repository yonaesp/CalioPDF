using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CalioPdf.Core;
using CalioPdf.Core.Documents;

namespace CalioPdf.App.Views;

// El aviso de versión nueva: una franja encima de la barra de estado, que solo sale cuando la hay.
public sealed partial class MainWindow
{
    private readonly Border _updateBar = new() { IsVisible = false, Background = Paleta.AccentSoft, BorderBrush = Paleta.Divider, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 5) };
    private Update? _update;
    private CancellationTokenSource? _downloading;
    /// <summary>El instalador que se abre al cerrarse la ventana.</summary>
    private string? _installer;

    private static Version Current => typeof(MainWindow).Assembly.GetName().Version ?? new Version(0, 0, 0);

    private Control[] UpdateItems() => Store.Packaged ? [Item("_Buscar actualizaciones…", "", () => _ = OpenStoreAsync())]
        : !Updates.Available ? []
        : [Item("_Buscar actualizaciones", "", () => _ = CheckUpdatesAsync(asked: true)), CheckItem("A_visar de las versiones nuevas", "", _prefs.UpdateNotices, on => { _prefs.UpdateNotices = on; _prefs.Save(); })];

    private async Task OpenStoreAsync()
    {
        if (!await Launcher.LaunchUriAsync(new Uri("ms-windows-store://pdp/?ProductId=" + Brand.StoreId))) SetStatus("Windows no ha podido abrir la Microsoft Store.", Paleta.Bad);
    }

    /// <summary>Una vez al día, con la ventana ya en marcha y sin molestar si no hay conexión.</summary>
    private void WatchUpdates()
    {
        if (!Updates.Available) return;
        Opened += (_, _) => DispatcherTimer.RunOnce(() =>
        {
            DateTime now = DateTime.UtcNow;
            // Una fecha futura es de un reloj que se cambió: no puede dejarlo mudo.
            if (_testing || !_prefs.UpdateNotices || now - _prefs.UpdateChecked is { TotalHours: >= 0 and < 24 }) return;
            _ = CheckUpdatesAsync(asked: false);
        }, TimeSpan.FromSeconds(8));
        Closed += (_, _) => { _downloading?.Cancel(); if (_installer is { } file) StartInstaller(file); };
    }

    private async Task CheckUpdatesAsync(bool asked)
    {
        if (_downloading is not null) return;
        if (asked) SetStatus("Buscando una versión nueva…");
        try
        {
            Update? found = await Task.Run(() => Updates.CheckAsync(Current));
            _prefs.UpdateChecked = DateTime.UtcNow;
            _prefs.Save();
            if (found is null) { _updateBar.IsVisible = false; if (asked) SetStatus($"Tienes la última versión de {Brand.Name} ({Current.ToString(3)}).", Paleta.Good); return; }
            // «Ahora no» la calla una semana, no para siempre: puede arreglar un fallo serio.
            if (!asked && _prefs.UpdateLater == found.Name && DateTime.UtcNow - _prefs.UpdateLaterSince is { TotalDays: >= 0 and < 7 }) return;
            _update = found;
            if (asked) SetStatus($"Hay una versión nueva: {found.Name}.");
            OfferUpdate();
        }
        catch (CalioPdf.Core.Tools.ToolError e) { if (asked) SetStatus(Reason.Sentence(e), Paleta.Bad); }
    }

    private void OfferUpdate()
    {
        bool direct = _update!.Installer is not null && (OperatingSystem.IsWindows() || _testing);
        ShowUpdateBar($"Hay una versión nueva: {Brand.Name} {_update.Name}. Tienes la {Current.ToString(3)}.",
            ("Ahora no", false, () => { _updateBar.IsVisible = false; _prefs.UpdateLater = _update.Name; _prefs.UpdateLaterSince = DateTime.UtcNow; _prefs.Save(); }),
            ("Novedades", false, () => _ = OpenUpdatePageAsync()),
            direct ? ("Actualizar", true, () => _ = InstallUpdateAsync()) : ("Descargar", true, () => _ = OpenUpdatePageAsync()));
    }

    private async Task OpenUpdatePageAsync()
    {
        if (!await Launcher.LaunchUriAsync(new Uri(_update!.Page))) SetStatus($"{Brand.System} no ha podido abrir el enlace.", Paleta.Bad);
    }

    private TextBlock ShowUpdateBar(string text, params (string Text, bool Main, Action Do)[] actions)
    {
        var label = new TextBlock { Text = text, Foreground = Paleta.TextMain, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach ((string name, bool main, Action act) in actions)
        {
            var button = new Button { Content = name, Padding = new Thickness(12, 4), FontSize = 12 };
            // El gris de fábrica, sobre el azul de la franja, parece apagado.
            if (main) button.Classes.Add("accent"); else { button.Background = Paleta.Chrome; button.BorderBrush = Paleta.Divider; button.BorderThickness = new Thickness(1); }
            button.Click += (_, _) => act();
            buttons.Children.Add(button);
        }
        _updateBar.Child = new DockPanel { Children = { Docked(buttons, Dock.Right), label } };
        _updateBar.IsVisible = true;
        return label;
    }

    private async Task InstallUpdateAsync()
    {
        if (_downloading is not null || _update is not { Installer: not null } update) return;
        using var cancel = new CancellationTokenSource();
        _downloading = cancel;
        string size = $"{update.Size / 1e6:0} MB";
        TextBlock label = ShowUpdateBar($"Descargando {Brand.Name} {update.Name} ({size})…", ("Cancelar", false, cancel.Cancel));
        int shown = -1;
        try
        {
            string file = await Task.Run(() => Updates.DownloadAsync(update, done =>
            {
                int percent = (int)(done * 100);
                if (percent == shown) return;
                shown = percent;
                Dispatcher.UIThread.Post(() => label.Text = $"Descargando {Brand.Name} {update.Name} ({size}): {percent} %");
            }, cancel.Token));
            _downloading = null;
            // Al cerrar se pregunta por los cambios sin guardar. Si se dice «Cancelar», OnClosing quita el instalador y todo sigue como estaba.
            _installer = file;
            ShowUpdateBar($"{Brand.Name} {update.Name} está lista. El programa se cierra, se actualiza y se vuelve a abrir.", ("Ahora no", false, () => { _installer = null; _updateBar.IsVisible = false; }), ("Actualizar", true, () => { _installer = file; Close(); }));
            if (!_testing) Close();
        }
        catch (OperationCanceledException) { OfferUpdate(); }
        catch (CalioPdf.Core.Tools.ToolError e) { OfferUpdate(); SetStatus(Reason.Sentence(e), Paleta.Bad); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { OfferUpdate(); SetStatus("No se ha podido guardar la versión nueva: " + Reason.Of(e), Paleta.Bad); }
        finally { _downloading = null; }
    }

    private string UpdateBarText() => !_updateBar.IsVisible ? "no" : (_updateBar.Child as DockPanel)!.Children.OfType<TextBlock>().First().Text + " [" + string.Join("] [", (_updateBar.Child as DockPanel)!.Children.OfType<StackPanel>().First().Children.OfType<Button>().Select(b => b.Content)) + "]";

    private void StartInstaller(string file)
    {
        if (_testing) return;
        try { Process.Start(new ProcessStartInfo(file, "/ACTUALIZAR") { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { CrashLog.Write(e); }
    }
}
