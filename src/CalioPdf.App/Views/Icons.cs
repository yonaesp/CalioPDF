using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;

namespace CalioPdf.App.Views;

/// <summary>Iconos propios, de trazo, en una rejilla de 24×24.</summary>
public static class Icons
{
    public const string Results = "M4 6H5.5 M8.5 6H20 M4 12H5.5 M8.5 12H20 M4 18H5.5 M8.5 18H20";
    public const string FieldText = "M3 7H21V17H3Z M6.5 10V14 M5.5 10H7.5 M5.5 14H7.5";
    public const string FieldCheck = "M5 5H19V19H5Z M8.5 12L11 14.5L15.5 9.5";
    public const string FieldRadio = "M12 4A8 8 0 1 1 12 20A8 8 0 1 1 12 4Z M12 9.5A2.5 2.5 0 1 1 12 14.5A2.5 2.5 0 1 1 12 9.5Z";
    public const string FieldCombo = "M3 7H21V17H3Z M15 7V17 M16.6 11L18 13L19.4 11";
    public const string FieldList = "M4 4H20V20H4Z M7 8H17 M7 12H17 M7 16H13";
    public const string Form = "M5 3H19V21H5Z M8 7H16V10H8Z M8 14H10V16H8Z M12.5 15H16";
    public const string Detect = "M4 8V4H8 M16 4H20V8 M20 16V20H16 M8 20H4V16 M8 10H16V14H8Z";
    public const string Merge = "M3 4H12V20H3Z M3 9H12 M3 14H12 M7.5 4V20 M15 12H21 M18.5 9.5L21 12L18.5 14.5";
    public const string Clear = "M5 3H19V21H5Z M9 9L15 15 M15 9L9 15";
    public const string Flatten = "M12 3V11 M9 8.5L12 11.5L15 8.5 M4 15H20 M4 19H20";
    public const string Lock = "M6 11H18V21H6Z M8 11V8A4 4 0 0 1 16 8V11 M12 15V17.5";
    public const string Unlock = "M6 11H18V21H6Z M8 11V8A4 4 0 0 1 15.5 6.2 M12 15V17.5";
    public const string Redact = "M4 5H20 M4 9H9 M4 12H20V16H4Z M5 13.3H19 M5 14.7H19 M4 20H14";
    public const string Eraser = "M9 20L3.5 14.5L13 5L20 12L12 20Z M8.5 9.5L15.5 16.5 M12 20H20";
    public const string Layers = "M12 3L21 8L12 13L3 8Z M3 12L12 17L21 12 M3 16L12 21L21 16";
    public const string Watermark = "M5 3H15L19 7V21H5Z M8 17L16 9 M8 13L12 9 M12 17L16 13";
    public const string HeaderFooter = "M5 3H19V21H5Z M8 6H16 M8 18H16";
    public const string PageNumbers = "M5 3H19V21H5Z M10.5 13L12.5 11.5V18 M10.5 18H14.5";
    public const string Bates = "M3 7H21V17H3Z M6 10V14 M9 10H11V14H9Z M14 10H16V14H14Z M19 10V14";
    public const string Background = "M5 3H19V21H5Z M5 15L10 10L14 14L16 12L19 15 M15 7.5V7.6";
    public const string Invert = "M12 3A9 9 0 1 1 12 21A9 9 0 1 1 12 3Z M12 3V21 M12 7H15.5 M12 11H20 M12 15H19 M12 19H15.5";
    public const string Compress = "M12 3V9 M9 6.5L12 9.5L15 6.5 M12 21V15 M9 17.5L12 14.5L15 17.5 M4 12H20";
    public const string Gray = "M12 3C12 3 5.5 10 5.5 15A6.5 6.5 0 0 0 18.5 15C18.5 10 12 3 12 3Z M12 8V21 M12 13H18 M12 17H17.5";
    public const string Picture = "M3 5H21V19H3Z M3 16L9 10L14 15L17 12L21 16 M16 8.5V8.6";
    public const string Repair = "M4 12A8 8 0 0 1 18 6.5L20 8.5 M20 4V8.5H15.5 M20 12A8 8 0 0 1 6 17.5L4 15.5 M4 20V15.5H8.5";
    public const string Crop = "M7 2V17H22 M2 7H17V22";
    public const string Resize = "M4 4H20V20H4Z M8 16L16 8 M11 8H16V13 M8 11V16H13";
    public const string SplitPage = "M4 4H20V20H4Z M12 2V5 M12 8V11 M12 14V17 M12 20V22";
    public const string NUp = "M4 3H20V21H4Z M7 6H11V11H7Z M13 6H17V11H13Z M7 13H11V18H7Z M13 13H17V18H13Z";
    public const string Booklet = "M12 6C10 4 6 4 3 5V19C6 18 10 18 12 20C14 18 18 18 21 19V5C18 4 14 4 12 6Z M12 6V20";
    public const string Poster = "M3 3H21V21H3Z M12 3V21 M3 12H21";
    public const string Reverse = "M8 4V20 M4.5 16.5L8 20L11.5 16.5 M16 20V4 M12.5 7.5L16 4L19.5 7.5";
    public const string Interleave = "M4 4H12V9H4Z M12 9.5H20V14.5H12Z M4 15H12V20H4Z";
    public const string Duplicate = "M8 8H20V21H8Z M16 8V3H4V16H8";
    public const string Replace = "M4 3H11V11H4Z M13 13H20V21H13Z M15 5H18V10 M16 8L18 10L20 8 M9 19H6V14 M4 16L6 14L8 16";
    public const string Table = "M3 5H21V19H3Z M3 9.5H21 M3 14H21 M9 5V19 M15 5V19";
    public const string Word = "M5 3H15L19 7V21H5Z M8 11L9.5 17L12 12L14.5 17L16 11";
    public const string Slides = "M3 4H21V16H3Z M12 16V20 M8 20H16 M10 7.5L14.5 10L10 12.5Z";
    public const string Book = "M5 4H17A2 2 0 0 1 19 6V20H7A2 2 0 0 1 5 18Z M5 18A2 2 0 0 1 7 16H19 M9 8H15";
    public const string Grid = "M4 4H9V9H4Z M10 10 M15 4H20V9H15Z M4 15H9V20H4Z M15 15H20V20H15Z";

    public const string Up = "M6 15L12 9L18 15";
    public const string Globe = "M12 3A9 9 0 1 1 12 21A9 9 0 1 1 12 3Z M3 12H21 M12 3C8.5 7 8.5 17 12 21 M12 3C15.5 7 15.5 17 12 21";
    public const string TextBox = "M4 4H20V20H4Z M8 8.5H16 M12 8.5V16";

    private static readonly Dictionary<string, string> Named = typeof(Icons).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
        .Where(f => f is { IsLiteral: true, FieldType.Name: "String" }).ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!);

    /// <summary>El icono de ese nombre (los declara el núcleo, que no conoce la ventana).</summary>
    public static string Find(string name) => Named.GetValueOrDefault(name, Tools);

    public const string Open = "M3 7V19H21V9H11L9 7Z";
    public const string Save = "M5 4H16L20 8V20H4V4Z M8 4V9H15V4 M7 20V14H17V20";
    public const string Scan = "M4 8V4H8 M16 4H20V8 M20 16V20H16 M8 20H4V16 M4 12H20";
    public const string Receipt = "M6 3H18V21L15 19L12 21L9 19L6 21Z M9 8H15 M9 12H15";
    public const string User = "M12 12A4 4 0 1 0 12 4A4 4 0 0 0 12 12Z M4 21C4 16.5 8 15 12 15S20 16.5 20 21";
    public const string Letter = "M3 6H21V18H3Z M3 7L12 13L21 7";
    public const string Card = "M3 6H21V18H3Z M6 10H12 M6 13H10 M15 10H18V14H15Z";
    public const string Qr = "M4 4H10V10H4Z M14 4H20V10H14Z M4 14H10V20H4Z M14 14H17V17H14Z M20 14V17 M17 20H20 M14 20V20.1";
    public const string Print = "M7 9V4H17V9 M5 9H19V17H5Z M7 14H17V20H7Z";
    public const string Undo = "M9 6L4 11L9 16 M4 11H14C17.3 11 20 13.7 20 17V19";
    public const string Redo = "M15 6L20 11L15 16 M20 11H10C6.7 11 4 13.7 4 17V19";
    public const string Pointer = "M6 3L6 19L10.5 14.5L13.5 21L16 20L13 13.5L19 13.5Z";
    public const string Hand = "M8 12V5.5C8 4.7 8.7 4 9.5 4S11 4.7 11 5.5V11 M11 5V3.5C11 2.7 11.7 2 12.5 2S14 2.7 14 3.5V11 M14 5C14 4.2 14.7 3.5 15.5 3.5S17 4.2 17 5V11 M17 7.5C17 6.7 17.7 6 18.5 6S20 6.7 20 7.5V15C20 18.9 16.9 22 13 22H12C9.5 22 7.6 20.8 6.3 18.8L3.6 14.6C3.1 13.8 3.4 12.8 4.2 12.4C4.9 12 5.8 12.2 6.3 12.9L8 15";
    public const string EditText = "M4 5H14 M9 5V19 M14 19L20 13L22 15L16 21H14Z";
    public const string ZoomIn = "M11 4A7 7 0 1 1 11 18A7 7 0 1 1 11 4Z M16 16L21 21 M8 11H14 M11 8V14";
    public const string ZoomOut = "M11 4A7 7 0 1 1 11 18A7 7 0 1 1 11 4Z M16 16L21 21 M8 11H14";
    public const string FitWidth = "M3 5V19 M21 5V19 M7 12H17 M10 9L7 12L10 15 M14 9L17 12L14 15";
    public const string Down = "M6 9L12 15L18 9";
    public const string Prev = "M15 6L9 12L15 18";
    public const string Next = "M9 6L15 12L9 18";
    public const string Pages = "M4 3H11V11H4Z M13 3H20V11H13Z M4 13H11V21H4Z M13 13H20V21H13Z";
    public const string Sidebar = "M3 4H21V20H3Z M9 4V20";
    public const string RotateRight = "M20 11A8 8 0 1 0 17.7 17 M20 4V11H13", FlipAcross = "M12 3V21 M9 7L3 17H9Z M15 7L21 17H15Z", FlipDown = "M3 12H21 M7 9L17 3V9Z M7 15L17 21V15Z";
    public const string RotateLeft = "M4 11A8 8 0 1 1 6.3 17 M4 4V11H11";
    public const string Insert = "M6 3H14L18 7V21H6Z M12 10V17 M8.5 13.5H15.5";
    public const string Extract = "M6 3H14L18 7V21H6Z M12 17V9 M9 12L12 9L15 12";
    public const string Split = "M4 4H10V20H4Z M14 4H20V20H14Z";
    public const string Combine = "M4 4H10V12H4Z M14 4H20V12H14Z M7 12V16H17V12 M12 16V21";
    public const string Bookmark = "M6 3H18V21L12 16L6 21Z";
    public const string Tools = "M14 6A4 4 0 0 0 19 11L21 9 M14 6L4 16L8 20L18 10 M14 6L17 3";
    public const string Check = "M5 12L10 17L19 7";
    public const string Warning = "M12 3L22 20H2Z M12 9V14 M12 17V17.5";
    public const string Close = "M6 6L18 18 M18 6L6 18";
    public const string Rotate = "M20 11A8 8 0 1 0 17.7 17 M20 4V11H13";
    public const string Voice = "M4 10V14H7L12 18V6L7 10Z M15 9A4 4 0 0 1 15 15 M17.5 6.5A7.5 7.5 0 0 1 17.5 17.5";
    public const string Squiggle = "M6 4V9A6 6 0 0 0 18 9V4 M4 20L6.7 17.5L9.3 20L12 17.5L14.7 20L17.3 17.5L20 20";
    public const string Callout = "M10 4H21V12H10Z M10 9L3 19 M3 14.5V19H7.5";
    public const string Cloud = "M6 7A3.2 3.2 0 0 1 11 5A3.6 3.6 0 0 1 17 6A3.2 3.2 0 0 1 20 11A3.4 3.4 0 0 1 18 17A3.6 3.6 0 0 1 12 19A3.6 3.6 0 0 1 6 17A3.4 3.4 0 0 1 4 11.5A3.2 3.2 0 0 1 6 7Z";
    public const string Polygon = "M12 3L21 10L17.5 20H6.5L3 10Z";
    public const string PolyLine = "M3 18L9 7L14 15L21 5";
    public const string Angle = "M20 20H4L17 5 M11 20A7 7 0 0 0 8.58 14.71";
    /// <summary>Contar: puntos marcados y un visto.</summary>
    public const string Number = "M12 3A9 9 0 1 1 11.99 3Z M9.5 9L12.5 7V17";
    public const string Count = "M6 4A2 2 0 1 1 6 8A2 2 0 1 1 6 4Z M17 4A2 2 0 1 1 17 8A2 2 0 1 1 17 4Z M6 15A2 2 0 1 1 6 19A2 2 0 1 1 6 15Z M13 17L16 20L21 13";
    /// <summary>Un círculo con su radio.</summary>
    public const string Circle = "M12 3A9 9 0 1 1 12 21A9 9 0 1 1 12 3Z M12 12H21 M11.5 12H12.5";
    public const string Ruler = "M3 16L16 3L21 8L8 21Z M7 12L9 14 M10 9L13 12 M13 6L15 8";
    public const string Import = "M12 3V14 M8 10L12 14L16 10 M4 15V20H20V15";
    public const string Download = "M12 14V3 M8 7L12 3L16 7 M4 15V20H20V15";
    public const string Add = "M12 5V19 M5 12H19";
    public const string Ocr = "M4 8V4H8 M16 4H20V8 M20 16V20H16 M8 20H4V16 M8 9H16 M12 9V16";
    public const string Compare = "M3 4H10V20H3Z M14 4H21V20H14Z M5 8H8 M5 11H8 M16 8H19 M16 14H19 M5 14H8";
    public const string Archive = "M3 4H21V9H3Z M5 9V20H19V9 M10 13H14";
    public const string Access = "M12 2.5A2 2 0 1 1 12 6.5A2 2 0 1 1 12 2.5Z M4 8.5L10 9.8V14L7.5 21 M20 8.5L14 9.8V14L16.5 21 M10 9.8H14 M10 14H14";
    public const string Magic = "M5 19L15 9 M13 7L17 11 M18 3V7 M16 5H20 M6 4V8 M4 6H8 M19 14V18 M17 16H21";
    public const string Link = "M10 14L14 10 M8.5 11.5L6 14A3.5 3.5 0 0 0 11 19L13.5 16.5 M15.5 12.5L18 10A3.5 3.5 0 0 0 13 5L10.5 7.5";
    public const string Attach = "M18 11L11 18A4 4 0 0 1 5.3 12.3L13 4.6A2.7 2.7 0 0 1 16.8 8.4L9.4 15.8A1.3 1.3 0 0 1 7.5 13.9L14 7.4";
    public const string Trash = "M4 7H20 M9 7V4H15V7 M6 7L7 21H17L18 7";
    public const string Search = "M10 3A7 7 0 1 1 10 17A7 7 0 1 1 10 3Z M15 15L21 21";

    public const string EdgeLeft = "M4 3V21 M8 6H18V10H8Z M8 14H14V18H8Z", EdgeRight = "M20 3V21 M6 6H16V10H6Z M10 14H16V18H10Z", EdgeCenter = "M12 3V6 M12 10V14 M12 18V21 M6 6H18V10H6Z M8 14H16V18H8Z";
    public const string EdgeTop = "M3 4H21 M6 8H10V18H6Z M14 8H18V14H14Z", EdgeBottom = "M3 20H21 M6 6H10V16H6Z M14 10H18V16H14Z", EdgeMiddle = "M3 12H6 M10 12H14 M18 12H21 M6 6H10V18H6Z M14 8H18V16H14Z";
    public const string SpreadAcross = "M4 4V20 M20 4V20 M9.5 8H14.5V16H9.5Z", SpreadDown = "M4 4H20 M4 20H20 M8 9.5H16V14.5H8Z";
    public const string SameWidth = "M4 5H20V9H4Z M4 17H20 M7 14L4 17L7 20 M17 14L20 17L17 20", SameHeight = "M5 4H9V20H5Z M17 4V20 M14 7L17 4L20 7 M14 17L17 20L20 17";
    public const string AlignLeft = "M4 5H20 M4 10H14 M4 15H20 M4 20H14";
    public const string AlignCenter = "M4 5H20 M7 10H17 M4 15H20 M7 20H17";
    public const string Bullets = "M9 6H20 M9 12H20 M9 18H20 M4 5H5V7H4Z M4 11H5V13H4Z M4 17H5V19H4Z";
    public const string Numbers = "M10 6H20 M10 12H20 M10 18H20 M4 5L5.5 4V9 M3.5 14.5C3.5 13 6.5 13 6.5 14.5C6.5 15.5 3.5 18 3.5 19H6.7";
    public const string AlignRight = "M4 5H20 M10 10H20 M4 15H20 M10 20H20";
    public const string Text = "M5 6V4H19V6 M12 4V20 M9 20H15";
    public const string Image = "M3 5H21V19H3Z M3 16L9 11L13 15L16 12L21 16 M16 9A1 1 0 1 1 16 9.1";
    public const string Shapes = "M3 10H13V20H3Z M15 4A5 5 0 1 1 15 14";
    public const string Rectangle = "M4 6H20V18H4Z";
    public const string Ellipse = "M12 6C17 6 21 8.7 21 12S17 18 12 18S3 15.3 3 12S7 6 12 6Z";
    public const string Line = "M5 19L19 5";
    public const string Arrow = "M5 19L19 5 M10 5H19V14";
    public const string Ink = "M4 17C7 9 10 9 10 13S13 19 15 13S19 8 20 10";
    public const string Cross = "M6 6L18 18 M18 6L6 18";
    public const string Dot = "M12 8A4 4 0 1 1 12 16A4 4 0 1 1 12 8Z";
    public const string Calendar = "M4 6H20V20H4Z M4 10H20 M8 3V8 M16 3V8";
    public const string Stamp = "M5 20H19 M6 16H18V13H14V10C14 9 15.5 8 15.5 6.2A3.5 3.5 0 0 0 8.5 6.2C8.5 8 10 9 10 10V13H6Z";
    public const string Signature = "M3 18H21 M4 14C7 6 9 4 9.5 7S6 15 8 14S12 9 13 10S12 14 14 13S17 10 20 11";
    public const string Certificate = "M12 3A5.5 5.5 0 1 1 12 14A5.5 5.5 0 1 1 12 3Z M9 13L7.5 21L12 18.5L16.5 21L15 13";
    public const string Highlight = "M5 20H19 M8 15L15 5L19 8L12 17H8Z";
    public const string Underline = "M7 4V11A5 5 0 0 0 17 11V4 M5 20H19";
    public const string Strike = "M4 12H20 M16.5 7C15.5 4.5 8 4 8 8C8 9.5 9 10.5 10.5 11 M7.5 16.5C8.5 20 16.5 20 16.5 15.5";
    public const string Note = "M4 4H20V16H12L8 20V16H4Z M8 8H16 M8 12H13";
    public const string Copy = "M8 8H20V20H8Z M16 8V4H4V16H8";
    public const string Export = "M12 15V4 M8 8L12 4L16 8 M5 13V20H19V13";
    public const string Pin = "M9 3H15 M10 3V10L7 14H17L14 10V3 M12 14V21";
    public const string BlankPage = "M6 3H14L18 7V21H6Z M14 3V7H18";
    public const string CopyPage = "M8 7H16L20 11V21H8Z M16 7V11H20 M16 4H4V17H8";
    public const string PrintView = "M4 9V4H9 M15 4H20V9 M20 15V20H15 M9 20H4V15 M8 9H16V15H8Z";
    public const string Paste = "M9 4H15V7H9Z M9 5.5H5V21H19V5.5H15 M9 12H15 M9 16H13";
    public const string Restore = "M4 12A8 8 0 1 0 6.5 6.2 M4 4V9H9 M12 8V12.5L15 14.5";
    public const string Star = "M12 4L14.4 9.3L20 9.9L15.8 13.7L17 19.3L12 16.4L7 19.3L8.2 13.7L4 9.9L9.6 9.3Z";
    public const string Info = "M12 3A9 9 0 1 1 12 21A9 9 0 1 1 12 3Z M12 11V16 M12 7.5V8";

    public static Control Make(string data, double size = 18, IBrush? brush = null, double thickness = 1.7) => new Avalonia.Controls.Shapes.Path
    {
        Data = Geometry.Parse(data),
        Stroke = brush ?? Paleta.TextMain,
        Fill = data == Dot ? brush ?? Paleta.TextMain : null,
        StrokeThickness = thickness,
        StrokeLineCap = PenLineCap.Round,
        StrokeJoin = PenLineJoin.Round,
        Width = size,
        Height = size,
        Stretch = Stretch.Uniform,
        Margin = new Thickness(0)
    };
}
