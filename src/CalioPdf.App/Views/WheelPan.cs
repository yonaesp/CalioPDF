using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace CalioPdf.App.Views;

/// <summary>Moverse por el documento arrastrando con la rueda del ratón pulsada. Va con cualquier herramienta: no cambia lo elegido, ni cierra lo que
/// se está escribiendo.</summary>
internal sealed class WheelPan
{
    private readonly ScrollViewer _scroll;
    private readonly Action<bool> _moving;
    private IPointer? _held;
    private Point _last;

    /// <param name="moving">Se llama con true al empezar y con false al acabar, para el dibujo del puntero.</param>
    public WheelPan(ScrollViewer scroll, Action<bool> moving)
    {
        (_scroll, _moving) = (scroll, moving);
        // Antes que nadie (Tunnel): si no, el clic llegaría a la página y a los cuadros de texto.
        scroll.AddHandler(InputElement.PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
        scroll.AddHandler(InputElement.PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel);
        scroll.AddHandler(InputElement.PointerReleasedEvent, (_, e) => { if (_held is null) return; e.Handled = true; Stop(); }, RoutingStrategies.Tunnel);
        scroll.PointerCaptureLost += (_, _) => Stop();
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(_scroll).Properties.IsMiddleButtonPressed) return;
        e.Handled = true;
        e.Pointer.Capture(_scroll);
        (_held, _last) = (e.Pointer, e.GetPosition(_scroll));
        _moving(true);
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (_held is null) return;
        e.Handled = true;
        // Se soltó fuera de la ventana y no llegó el aviso.
        if (!e.GetCurrentPoint(_scroll).Properties.IsMiddleButtonPressed) { Stop(); return; }
        // Paso a paso, y no desde donde empezó: mientras se arrastra también se puede girar la rueda o hacer zoom.
        Point now = e.GetPosition(_scroll);
        _scroll.Offset -= now - _last;
        _last = now;
    }

    private void Stop()
    {
        if (_held is not { } pointer) return;
        _held = null;
        if (ReferenceEquals(pointer.Captured, _scroll)) pointer.Capture(null);
        _moving(false);
    }
}
