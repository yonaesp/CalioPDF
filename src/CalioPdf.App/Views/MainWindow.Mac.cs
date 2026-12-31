using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace CalioPdf.App.Views;

/// <summary>Lo que en Mac es distinto: el menú va en la barra de arriba de la pantalla, y algunas teclas son otras.</summary>
public sealed partial class MainWindow
{
    /// <summary>Las teclas que en Mac se esperan y en Windows no están. <paramref name="held"/>, ya con ⌘ como Ctrl y Control como Meta.</summary>
    private bool MacKey(Key key, KeyModifiers held)
    {
        switch (key, held)
        {
            case (Key.F, KeyModifiers.Control | KeyModifiers.Alt): ShowReplace(true); return true;
            case (Key.F, KeyModifiers.Control | KeyModifiers.Meta): ToggleFullScreen(); return true;
            case (Key.OemComma, KeyModifiers.Control): _ = ShowPreferencesAsync(); return true;
            case (Key.G, KeyModifiers.Control | KeyModifiers.Alt): FocusPageBox(); return true;
            // ⌘G es el siguiente de lo que se busca, como en todo el Mac.
            case (Key.G, KeyModifiers.Control or (KeyModifiers.Control | KeyModifiers.Shift)): if (_hits.Count > 0) StepHit((held & KeyModifiers.Shift) != 0 ? -1 : 1); else ShowSearch(); return true;
            // ⌘Tab cambia de programa: entre documentos se pasa con Control.
            case (Key.Tab, KeyModifiers.Meta or (KeyModifiers.Meta | KeyModifiers.Shift)): StepTab((held & KeyModifiers.Shift) != 0 ? -1 : 1); return true;
            default: return false;
        }
    }

    /// <summary>Imprime con el diálogo del Mac. <paramref name="to"/>: en las pruebas, a un fichero.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    private async Task PrintOnMacAsync(CalioPdf.Core.Documents.DocumentSession session, int? only, Rect? view, string? to = null)
    {
        try
        {
            // Una copia: si se edita mientras imprime, el trabajo no se corta.
            string path = Path.Combine(Brand.NewTempFolder(), "imprimir.pdf");
            await File.WriteAllBytesAsync(path, session.Bytes);
            KillerPdf.Engine.Documents.PdfContentBounds? part = null;
            if (view is { } seen && only is { } index && _pages.ElementAtOrDefault(index) is { } page) part = page.ToUser(new Rect(seen.X * page.Scale, seen.Y * page.Scale, seen.Width * page.Scale, seen.Height * page.Scale));
            SetStatus("");
            if (Mac.MacServices.Print(path, session.DisplayName, only, part, to)) SetStatus(T("Enviado a imprimir."), Paleta.Good);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { CrashLog.Write(e); SetStatus(T($"No se pudo imprimir: {CalioPdf.Core.Documents.Reason.Of(e)}"), Paleta.Bad); }
    }

    /// <summary>Pasa los menús de la ventana a la barra del Mac. Son los mismos: lo que cambia en uno cambia en el otro.</summary>
    private void SetupMacMenu(Control bar)
    {
        if (!OperatingSystem.IsMacOS() || _menuBar is null) return;
        NativeMenu.SetMenu(this, NativeOf(_menuBar));
        bar.IsVisible = false;
        // Al salir de la pantalla completa se enseña lo de esta lista.
        _chrome = [.. _chrome.Where(c => c != bar)];
        if (Application.Current is not { } app) return;
        var menu = new NativeMenu
        {
            Plain(T($"Acerca de {Brand.Name}"), null, Free(() => _ = ShowAboutAsync())), new NativeMenuItemSeparator(),
            Plain(T("Preferencias…"), new KeyGesture(Key.OemComma, KeyModifiers.Meta), Free(() => _ = ShowPreferencesAsync())), new NativeMenuItemSeparator(),
            Plain(T($"Ocultar {Brand.Name}"), new KeyGesture(Key.H, KeyModifiers.Meta), () => Tell("hide:")),
            Plain(T("Ocultar los demás"), new KeyGesture(Key.H, KeyModifiers.Meta | KeyModifiers.Alt), () => Tell("hideOtherApplications:")),
            Plain(T("Mostrar todo"), null, () => Tell("unhideAllApplications:")), new NativeMenuItemSeparator(),
            Plain(T($"Salir de {Brand.Name}"), new KeyGesture(Key.Q, KeyModifiers.Meta), Free(Close))
        };
        NativeMenu.SetMenu(app, menu);

        static NativeMenuItem Plain(string text, KeyGesture? keys, Action action)
        {
            var item = new NativeMenuItem(text) { Gesture = keys };
            item.Click += (_, _) => action();
            return item;
        }
        // Con un diálogo delante, el menú de la app sigue vivo: estas esperan a que se conteste.
        Action Free(Action action) => () => { if (!Asking) action(); };
        static void Tell(string what) { if (OperatingSystem.IsMacOS()) Mac.Cocoa.Send(Mac.Cocoa.App, what, IntPtr.Zero); }
    }

    private NativeMenu NativeOf(ItemsControl from)
    {
        var menu = new NativeMenu();
        bool asked = false;
        void Fill()
        {
            asked = false;
            menu.Items.Clear();
            foreach (object? item in from.Items)
                if (item is Separator) menu.Items.Add(new NativeMenuItemSeparator());
                // «Salir» va en el menú de la app, que es donde se busca en un Mac.
                else if (item is MenuItem one && one.Header as string is not (null or "_Salir")) menu.Items.Add(NativeOf(one));
            if (menu.Items is [.., NativeMenuItemSeparator last]) menu.Items.Remove(last);
        }
        Fill();
        // Los recientes se rehacen de una vez: se espera a que estén todos.
        ((INotifyCollectionChanged)from.Items).CollectionChanged += (_, _) => { if (asked) return; asked = true; Dispatcher.UIThread.Post(Fill); };
        return menu;
    }

    private NativeMenuItem NativeOf(MenuItem from)
    {
        var item = new NativeMenuItem(NameOf(from)) { Gesture = from.InputGesture, IsEnabled = from.IsEnabled, IsChecked = from.IsChecked, ToggleType = from.ToggleType };
        if (from.Items.Count > 0 || from == _recentMenu) item.Menu = NativeOf((ItemsControl)from);
        from.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsEnabledProperty) item.IsEnabled = from.IsEnabled;
            else if (e.Property == MenuItem.IsCheckedProperty) item.IsChecked = from.IsChecked;
            else if (e.Property == Avalonia.Controls.Primitives.HeaderedSelectingItemsControl.HeaderProperty) item.Header = NameOf(from);
        };
        item.Click += (_, _) =>
        {
            if (Asking) return;
            // Las teclas del menú llegan antes que las del cuadro en el que se escribe: deshacer y seleccionar todo son de ese cuadro.
            if (FocusManager?.GetFocusedElement() is TextBox writing && from.InputGesture is { } keys)
                switch (keys.Key, Keyboard.Swap(keys.KeyModifiers))
                {
                    case (Key.Z, KeyModifiers.Control): writing.Undo(); return;
                    case (Key.Z, KeyModifiers.Control | KeyModifiers.Shift): writing.Redo(); return;
                    case (Key.A, KeyModifiers.Control): writing.SelectAll(); return;
                }
            if (from.ToggleType != MenuItemToggleType.None) from.IsChecked = !from.IsChecked;
            from.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        };
        return item;
    }

    /// <summary>Hay un diálogo que contestar.</summary>
    private bool Asking => OwnedWindows.Any(w => w.IsDialog);

    /// <summary>Sin la raya que en Windows marca la letra de Alt.</summary>
    private static string NameOf(MenuItem item) => ((item.Header as string) ?? "").Replace("__", "\u0001").Replace("_", "").Replace('\u0001', '_');
}
