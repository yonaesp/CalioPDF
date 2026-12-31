using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using CalioPdf.Core.Forms;
using CalioPdf.Core.Tools;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Al rellenar un formulario, lo que ya se escribió otras veces en casillas como esa.</summary>
public sealed partial class MainWindow
{
    private const int MostPerField = 8, MostFields = 400;
    private (PageView Page, Border Frame, ListBox List)? _offer;

    /// <summary>«Código postal:» y «codigo_postal» son la misma. Vacío si el nombre no dice nada, como «Texto1».</summary>
    private static string FieldKey(FormField field)
    {
        var key = new StringBuilder();
        foreach (char c in field.Label.Normalize(NormalizationForm.FormD))
            if (char.IsLetter(c)) key.Append(char.ToLowerInvariant(c));
        string made = key.ToString();
        return made.Length < 3 || made is "texto" or "text" or "textfield" or "campo" or "campodetexto" or "field" or "undefined" or "untitled" or "casilla" or "fill" or "champ" or "feld" or "row" or "fila" ? "" : made;
    }

    private void RememberWritten(FormField field, string text)
    {
        text = text.Trim();
        if (!_prefs.KeepWritten || field.Password || field.IsDate || text.Length is < 2 or > 200 || text.Contains('\n') || FieldKey(field) is not { Length: > 0 } key || ProtectTools.IsBankData(text)) return;
        if (!_prefs.Written.TryGetValue(key, out List<string>? known))
        {
            // El primero que se apuntó es el primero que se va.
            if (_prefs.Written.Count >= MostFields) _prefs.Written.Remove(_prefs.Written.Keys.First());
            _prefs.Written[key] = known = [];
        }
        if (known.Count > 0 && known[0] == text) return;
        known.RemoveAll(k => k.Equals(text, StringComparison.OrdinalIgnoreCase));
        known.Insert(0, text);
        if (known.Count > MostPerField) known.RemoveRange(MostPerField, known.Count - MostPerField);
        _prefs.Save();
    }

    private void OfferWritten(PageView page, TextBox box, FormField field)
    {
        if (!_prefs.KeepWritten || field.Password || field.Multiline || FieldKey(field) is not { Length: > 0 } key) return;
        string before = box.Text ?? "";
        void Refresh()
        {
            string typed = (box.Text ?? "").Trim();
            // Sin tocar todavía, se ofrece todo lo de esta casilla; al escribir, lo que empieza igual, también de otras.
            IEnumerable<string> own = _prefs.Written.GetValueOrDefault(key) ?? [];
            bool untouched = (box.Text ?? "") == before;
            var some = untouched ? own : own.Where(o => Starts(o, typed));
            if (!untouched && typed.Length >= 3) some = some.Concat(_prefs.Written.Where(w => w.Key != key).SelectMany(w => w.Value).Where(o => Starts(o, typed)));
            string[] shown = [.. some.Where(o => o != (box.Text ?? "")).Distinct(StringComparer.CurrentCultureIgnoreCase).Take(6)];
            CloseOffer();
            if (shown.Length > 0 && typed.Length + (untouched ? 1 : 0) > 0) ShowOffer(page, box, shown);
        }
        static bool Starts(string value, string typed) => CultureInfo.CurrentCulture.CompareInfo.IsPrefix(value, typed, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace);
        box.TextChanged += (_, _) => { if (_filling?.Box == box) Refresh(); };
        Refresh();
    }

    private void ShowOffer(PageView page, TextBox box, string[] shown)
    {
        var list = new ListBox { ItemsSource = shown, Background = Brushes.Transparent, Focusable = false, ItemTemplate = new FuncDataTemplate<string>((text, _) => new Label { Text = text, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis }) };
        list.Styles.Add(new Avalonia.Styling.Style(x => Avalonia.Styling.Selectors.OfType<ListBoxItem>(x)) { Setters = { new Avalonia.Styling.Setter(PaddingProperty, new Thickness(8, 3)), new Avalonia.Styling.Setter(MinHeightProperty, 0.0), new Avalonia.Styling.Setter(FocusableProperty, false) } });
        var frame = new Border { Child = list, Background = Paleta.Chrome, BorderBrush = Paleta.Divider, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Width = Math.Clamp(box.Width, 160, 360) };
        // El clic es de la lista, no de la página: si no, se cerraría la casilla antes de elegir.
        frame.AddHandler(PointerPressedEvent, (_, e) =>
        {
            e.Handled = true;
            if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is string chosen) TakeOffer(chosen);
        }, RoutingStrategies.Tunnel);
        double height = shown.Length * 24 + 4, top = Canvas.GetTop(box) + box.Height + 2;
        Canvas.SetLeft(frame, Math.Clamp(Canvas.GetLeft(box), 0, Math.Max(0, page.Width - frame.Width)));
        Canvas.SetTop(frame, top + height > page.Height ? Math.Max(0, Canvas.GetTop(box) - height - 2) : top);
        page.Children.Add(frame);
        _offer = (page, frame, list);
    }

    private void TakeOffer(string text)
    {
        if (_filling is not { } f) return;
        f.Box.Text = f.Field.MaxLength > 0 && text.Length > f.Field.MaxLength ? text[..f.Field.MaxLength] : text;
        f.Box.CaretIndex = f.Box.Text.Length;
        CloseOffer();
        f.Box.Focus();
    }

    private void CloseOffer()
    {
        if (_offer is not { } o) return;
        _offer = null;
        o.Page.Children.Remove(o.Frame);
    }

    /// <summary>Con la lista a la vista: flechas para elegir, Intro o Tab para ponerlo, Supr para olvidarlo y Esc para quitarla.</summary>
    private bool OfferKey(Key key)
    {
        if (_offer is not { List: var list }) return false;
        int at = list.SelectedIndex, count = list.ItemCount;
        switch (key)
        {
            case Key.Down: list.SelectedIndex = (at + 1) % count; return true;
            case Key.Up when at >= 0: list.SelectedIndex = at - 1; return true;
            case Key.Enter when list.SelectedItem is string chosen: TakeOffer(chosen); return true;
            // Tab pone lo elegido y sigue a la casilla siguiente.
            case Key.Tab when list.SelectedItem is string chosen: TakeOffer(chosen); return false;
            case Key.Delete when list.SelectedItem is string gone:
                foreach (List<string> known in _prefs.Written.Values) known.Remove(gone);
                foreach (string empty in _prefs.Written.Where(w => w.Value.Count == 0).Select(w => w.Key).ToList()) _prefs.Written.Remove(empty);
                _prefs.Save();
                string[] left = [.. list.Items.OfType<string>().Where(i => i != gone)];
                (PageView page, TextBox? box) = (_offer.Value.Page, _filling?.Box);
                CloseOffer();
                if (left.Length > 0 && box is not null) ShowOffer(page, box, left);
                return true;
            case Key.Escape: CloseOffer(); return true;
            default: return false;
        }
    }
}
