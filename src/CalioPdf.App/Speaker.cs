using System.Globalization;
using System.Reflection;

namespace CalioPdf.App;

/// <summary>La voz de Windows (SAPI) o la del Mac, sin bibliotecas añadidas: viene con el sistema y no envía nada fuera.</summary>
internal sealed class Speaker
{
    private const int Async = 1, Purge = 2, NotXml = 16;
    private readonly object _voice;

    private Speaker(object voice) => _voice = voice;

    /// <summary>Null si no hay voces.</summary>
    public static Speaker? Create()
    {
        if (OperatingSystem.IsMacOS()) return Mac.MacServices.Voice() is { } name ? new Speaker(name) : null;
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            if (Type.GetTypeFromProgID("SAPI.SpVoice") is not { } type || Activator.CreateInstance(type) is not { } voice) return null;
            var speaker = new Speaker(voice);
            speaker.UseSpanish();
            return speaker;
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or TargetInvocationException or MissingMethodException or UnauthorizedAccessException) { return null; }
    }

    private static object? Call(object on, string name, BindingFlags how, params object[] args) => on.GetType().InvokeMember(name, how, null, on, args, CultureInfo.InvariantCulture);

    /// <summary>Si hay una voz en español, esa. C0A es español de España y 80A, de México.</summary>
    private void UseSpanish()
    {
        foreach (string language in new[] { "C0A", "40A", "80A" })
        {
            if (Call(_voice, "GetVoices", BindingFlags.InvokeMethod, "Language=" + language, "") is not { } voices || Call(voices, "Count", BindingFlags.GetProperty) is not int count || count == 0) continue;
            if (Call(voices, "Item", BindingFlags.InvokeMethod, 0) is { } first) Call(_voice, "Voice", BindingFlags.PutRefDispProperty, first);
            return;
        }
    }

    /// <summary>De −10 (lenta) a 10 (rápida).</summary>
    public void Speak(string text, int rate, CancellationToken cancel)
    {
        if (OperatingSystem.IsMacOS()) { Mac.MacServices.Speak((string)_voice, text, rate, cancel); return; }
        Call(_voice, "Rate", BindingFlags.SetProperty, Math.Clamp(rate, -10, 10));
        Call(_voice, "Speak", BindingFlags.InvokeMethod, text, Async | NotXml);
        while (Call(_voice, "WaitUntilDone", BindingFlags.InvokeMethod, 100) is false)
            if (cancel.IsCancellationRequested) { Call(_voice, "Speak", BindingFlags.InvokeMethod, "", Async | Purge); return; }
    }
}
