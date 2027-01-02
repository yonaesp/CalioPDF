using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using CalioPdf.Core.Overlay;
using Label = Avalonia.Controls.TextBlock;

namespace CalioPdf.App.Views;

/// <summary>Cómo se usa cada herramienta. Sale de aquí lo que se lee al dejar el ratón sobre su botón y lo que pone abajo al cogerla: así no dicen cosas distintas.</summary>
public partial class MainWindow
{
    private static string HintOf(OverlayKind kind) => kind switch
    {
        OverlayKind.Text => T("Haz clic donde quieras escribir."),
        OverlayKind.Highlight or OverlayKind.Underline or OverlayKind.Squiggly => T("Arrastra sobre el texto que quieras marcar; doble clic en lo marcado, para comentarlo. Esc para terminar."),
        OverlayKind.StrikeOut => T("Arrastra sobre el texto: le pone una raya encima, pero no lo borra. Para que no se pueda leer, «Buscar y tachar datos». Esc para terminar."),
        OverlayKind.Ink => T("Dibuja con el ratón, todos los trazos que quieras. Esc para terminar."),
        OverlayKind.Polygon or OverlayKind.PolyLine or OverlayKind.Perimeter or OverlayKind.Area => T("Un clic en cada punto; doble clic para acabar. Retroceso quita el último."),
        OverlayKind.Count => T("Un clic en cada uno de los que quieras contar. Encima de uno puesto, lo quita. Esc para acabar."),
        OverlayKind.Number => T("Un clic en cada sitio pone el número siguiente. Esc para terminar."),
        OverlayKind.Circle => T("Arrastra del centro al borde del círculo."),
        OverlayKind.Angle => T("Tres clics: en un lado, en el vértice y en el otro lado. Retroceso quita el último."),
        OverlayKind.Cloud => T("Arrastra alrededor de lo que quieras rodear."),
        OverlayKind.Callout => T("Arrastra desde lo que quieras señalar hasta donde vaya el texto."),
        OverlayKind.Distance => T("Arrastra de un punto al otro, o haz un clic en cada uno. Con Mayúsculas sale recta."),
        OverlayKind.Rectangle => T("Arrastra en la página para dibujarlo. Con Mayúsculas sale cuadrado."),
        OverlayKind.Ellipse => T("Arrastra en la página para dibujarla. Con Mayúsculas sale redonda."),
        OverlayKind.Line or OverlayKind.Arrow => T("Arrastra de un punto al otro. Con Mayúsculas sale recta."),
        OverlayKind.Note or OverlayKind.Seal or OverlayKind.Attachment => T("Haz clic donde quieras ponerlo."),
        OverlayKind.Check or OverlayKind.Cross or OverlayKind.Dot => T("En un cuadrito, un clic lo marca a su medida y otro lo quita, uno detrás de otro. Fuera de ellos, donde hagas clic; con Mayúsculas pulsada, varios. Esc para terminar."),
        _ => T("Haz clic donde quieras ponerlo. Con Mayúsculas pulsada, puedes poner varios.")
    };

    private (string Icon, string Text, string Hint, Key Letter, Action Action) Put(string icon, string text, OverlayKind kind, Key letter = Key.None) => (icon, text, HintOf(kind), letter, () => _ = PlaceAsync(kind));

    private static Control HintBox(string name, string hint) => new StackPanel
    {
        Spacing = 3, MaxWidth = 260,
        Children = { new Label { Text = name, FontWeight = FontWeight.SemiBold }, new Label { Text = Keyboard.Say(hint), TextWrapping = TextWrapping.Wrap } }
    };
}
