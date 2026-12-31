using System.Globalization;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;

namespace CalioPdf.App.Views;

/// <summary>Las órdenes de los guiones para lo de cada día: volver a la página, cambios desde fuera, escala de medir.</summary>
public sealed partial class MainWindow
{
    private async Task<bool> RunDailyCommandAsync(string command, string arg, Action<string> log)
    {
        string[] w = arg.Split('|');
        void Say(bool good, string what) => log($"  {(good ? "bien" : "FALLO")} {what}");
        switch (command)
        {
            case "places":
                // places on: desde aquí se recuerda por dónde se iba. places close: cierra la pestaña. places at <página> <zoom %>: se está ahí.
                if (arg == "on") _placesInTests = true;
                else if (arg == "close") { await CloseTabAsync(_tab!); await Settle(500); }
                else
                {
                    string[] v = arg.Split(' ');
                    Say(CurrentPage() + 1 == int.Parse(v[1], CultureInfo.InvariantCulture) && Math.Abs(_zoom * 100 - double.Parse(v[2], CultureInfo.InvariantCulture)) < 1, $"página {CurrentPage() + 1} al {_zoom * 100:0} %");
                }
                return true;
            case "copyfile": File.Copy(w[0], w[1], true); File.SetLastWriteTimeUtc(w[1], DateTime.UtcNow.AddSeconds(5)); return true;
            case "outside":
                // Lo que se hace al volver a la ventana. outside <texto>: el estado lo dice.
                SetStatus("");
                await LookOutsideAsync();
                await Settle(900);
                if (arg.Length > 0) Say(_status.Text?.Contains(arg, StringComparison.Ordinal) == true, $"{_status.Text}"); else Say(string.IsNullOrEmpty(_status.Text) || !_status.Text.Contains("disco"), "nada que decir");
                return true;
            case "savenow": _ = SaveAsync(false); await Settle(900); return true;
            case "dialogscale": _ = AskScaleAsync(); await Settle(500); return true;
            case "clip":
                // clip texto|<texto>, clip imagen|<fichero>, clip fichero|<fichero>: lo que habría copiado otro programa.
                if (w[0] == "texto") await Clipboard!.SetTextAsync(w[1].Replace("\\n", "\n"));
                else if (w[0] == "imagen") { var bitmap = new Avalonia.Media.Imaging.Bitmap(w[1]); await Clipboard!.SetBitmapAsync(bitmap); }
                else await Clipboard!.SetFileAsync((await StorageProvider.TryGetFileFromPathAsync(w[1]))!);
                await Settle(300);
                return true;
            case "paste": await PasteAsync(); await Settle(900); log($"  {_status.Text}"); return true;
            case "copypicked": await CopyPickedAsync(); await Settle(300); log($"  {_status.Text}"); return true;
            case "pickedis":
            {
                // pickedis <clase> <ancho mínimo> <ancho máximo>: lo elegido, y que cabe en su página.
                string[] v = arg.Split(' ');
                Say(_picked?.Overlay is { } o && (o.Spec?.Kind.ToString() ?? o.Subtype) == v[0] && o.Bounds.Right - o.Bounds.Left is var wide && wide >= double.Parse(v[1], CultureInfo.InvariantCulture) && wide <= double.Parse(v[2], CultureInfo.InvariantCulture)
                    && _picked.Page.Geometry is var g && o.Bounds.Left >= g.CropLeft - 1 && o.Bounds.Right <= g.CropRight + 1 && o.Bounds.Bottom >= g.CropBottom - 1 && o.Bounds.Top <= g.CropTop + 1,
                    $"elegido: {_picked?.Overlay?.Spec?.Kind} {_picked?.Overlay?.Bounds} «{_picked?.Overlay?.Spec?.Text}» en la página {_picked?.Page.PageIndex + 1}");
                return true;
            }
            case "scaleis": Say($"{(ScaleNow.PerPoint * 72 / 2.54).ToString("0.###", CultureInfo.InvariantCulture)} {ScaleNow.Unit}" == arg, $"escala: 1 cm = {ScaleNow.PerPoint * 72 / 2.54:0.###} {ScaleNow.Unit} · {_status.Text}"); return true;
            default: return false;
        }
    }
}
