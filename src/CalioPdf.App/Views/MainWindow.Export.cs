using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Rendering;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Elegir páginas.</summary>
public sealed partial class MainWindow
{
    /// <summary>«1-3, 5, 8-» → índices desde 0, en el orden escrito. Null si no se entiende.</summary>
    public static IReadOnlyList<int>? ParsePages(string text, int count)
    {
        var pages = new List<int>();
        foreach (string part in text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] ends = part.Split('-', StringSplitOptions.TrimEntries);
            if (ends.Length > 2) return null;
            int first = 1, last = count;
            if (ends[0].Length > 0 && !int.TryParse(ends[0], out first)) return null;
            if (ends.Length == 1) last = first;
            else if (ends[1].Length > 0 && !int.TryParse(ends[1], out last)) return null;
            if (first < 1 || last > count || first > last) return null;
            for (int p = first; p <= last; p++) if (!pages.Contains(p - 1)) pages.Add(p - 1);
        }
        return pages.Count > 0 ? pages : null;
    }

    /// <summary>Todas, la actual o un intervalo. Devuelve el control y cómo leerlo (null si el intervalo está mal).</summary>
    private (Control Control, Func<IReadOnlyList<int>?> Read, Action<Action> OnChange) PagePicker(int? only = null)
    {
        int count = _session!.PageCount, current = only ?? CurrentPage();
        var all = new RadioButton { Content = count == 1 ? T("La única página") : T($"Todas ({count})"), IsChecked = only is null || count == 1, GroupName = "páginas" };
        var one = new RadioButton { Content = only is null ? T($"La actual ({current + 1})") : T($"Solo la {current + 1}"), IsChecked = only is not null && count > 1, GroupName = "páginas", IsVisible = count > 1 };
        var some = new RadioButton { Content = T("Estas:"), GroupName = "páginas", IsVisible = count > 1 };
        var range = new TextBox { PlaceholderText = "1-3, 5, 8-", Width = 130, FontSize = 13, MinHeight = 28, IsVisible = count > 1 };
        range.TextChanged += (_, _) => { if (!string.IsNullOrEmpty(range.Text)) some.IsChecked = true; };
        var control = new StackPanel { Spacing = 0, Children = { all, one, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { some, range } } } };
        return (control,
            () => all.IsChecked == true ? Enumerable.Range(0, count).ToList() : one.IsChecked == true ? [current] : ParsePages(range.Text ?? "", count),
            changed => { all.IsCheckedChanged += (_, _) => changed(); one.IsCheckedChanged += (_, _) => changed(); range.TextChanged += (_, _) => changed(); });
    }

    private static ComboBox Choice(params string[] options)
    {
        var box = new ComboBox { Width = 190, FontSize = 13 };
        foreach (string o in options) box.Items.Add(o);
        box.SelectedIndex = 0;
        return box;
    }
}
