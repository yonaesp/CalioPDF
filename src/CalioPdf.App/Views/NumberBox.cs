using System.Globalization;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using CalioPdf.Core.Forms;

namespace CalioPdf.App.Views;

/// <summary>Un cuadro de números. Siempre este, y nunca <see cref="NumericUpDown"/> a secas: aquel lee según el idioma de Windows y se salta el separador de miles esté donde esté, así que «7.25» valía 725
/// en español y «12,5», 125 en inglés, sin avisar.</summary>
public sealed class NumberBox : NumericUpDown
{
    public NumberBox() => TextConverter = new Typed(this);

    protected override Type StyleKeyOverride => typeof(NumericUpDown);

    private sealed class Typed(NumberBox box) : IValueConverter
    {
        /// <summary>De lo escrito al número. Si no lo es, el cuadro se queda con el que tenía, como siempre.</summary>
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not string { Length: > 0 } text || string.IsNullOrWhiteSpace(text) ? null
            : FormService.ParseNumber(text, Texts.Culture.NumberFormat.NumberDecimalSeparator == ".") is { } number ? (decimal)number : throw new FormatException();

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is decimal number ? number.ToString(box.FormatString, Texts.Culture) : "";
    }
}
