using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace CalioPdf.App;

/// <summary>La voz de Windows (SAPI), la del Mac o la de Linux, sin bibliotecas añadidas: viene con el sistema y no envía nada fuera.</summary>
internal sealed class Speaker : IDisposable
{
    private const int Async = 1, Purge = 2, NotXml = 16;
    private readonly object _voice;

    private Speaker(object voice) => _voice = voice;

    /// <summary>Null si no hay voces.</summary>
    public static Speaker? Create()
    {
        if (OperatingSystem.IsMacOS()) return Mac.MacServices.Voice() is { } name ? new Speaker(name) : null;
        if (Brand.Linux) return Linux.LinuxServices.Voice() is { } program ? new Speaker(program) : null;
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            if (Automation.Create("SAPI.SpVoice") is not { } voice) return null;
            var speaker = new Speaker(voice);
            speaker.UseLanguage();
            return speaker;
        }
        catch (COMException) { return null; }
    }

    /// <summary>Si hay una voz en el idioma de la app, esa. C0A es español de España y 80A, de México.</summary>
    [SupportedOSPlatform("windows")]
    private void UseLanguage()
    {
        var voice = (Automation)_voice;
        foreach (string language in Texts.Language switch { "en" => (string[])["409", "809"], "fr" => ["40C"], "de" => ["407"], "it" => ["410"], "pt" => ["416", "816"], _ => ["C0A", "40A", "80A"] })
        {
            if (voice.Call("GetVoices", "Language=" + language, "") is not Automation voices || voices.Get("Count") is not int count || count == 0) continue;
            if (voices.Call("Item", 0) is Automation first) voice.Set("Voice", first);
            return;
        }
    }

    /// <summary>De −10 (lenta) a 10 (rápida).</summary>
    public void Speak(string text, int rate, CancellationToken cancel)
    {
        if (OperatingSystem.IsMacOS()) { Mac.MacServices.Speak((string)_voice, text, rate, cancel); return; }
        if (Brand.Linux) { Linux.LinuxServices.Speak((string)_voice, text, rate, cancel); return; }
        if (!OperatingSystem.IsWindows()) return;
        var voice = (Automation)_voice;
        voice.Set("Rate", Math.Clamp(rate, -10, 10));
        voice.Call("Speak", text, Async | NotXml);
        while (voice.Call("WaitUntilDone", 100) is false)
            if (cancel.IsCancellationRequested) { voice.Call("Speak", "", Async | Purge); return; }
    }

    public void Dispose() { if (OperatingSystem.IsWindows()) (_voice as Automation)?.Dispose(); }
}
