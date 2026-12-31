using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace CalioPdf.App;

/// <summary>El teclado del Mac. Todo el programa habla de Ctrl, y aquí se cambia por ⌘: al leer una tecla (<see cref="Held(KeyEventArgs)"/>) y al enseñarla
/// (<see cref="Say"/>). La tecla Control del Mac queda como Meta.</summary>
internal static partial class Keyboard
{
    /// <summary>En las pruebas, CALIOPDF_TECLAS=mac enseña y atiende las teclas del Mac también en Linux.</summary>
    public static bool Mac { get; } = OperatingSystem.IsMacOS() || Environment.GetEnvironmentVariable("CALIOPDF_TECLAS") == "mac";

    /// <summary>De las teclas pulsadas de verdad a las que usa el programa, y al revés: es el mismo cambio.</summary>
    public static KeyModifiers Swap(KeyModifiers held) => !Mac ? held : held & ~(KeyModifiers.Control | KeyModifiers.Meta)
        | ((held & KeyModifiers.Meta) != 0 ? KeyModifiers.Control : 0) | ((held & KeyModifiers.Control) != 0 ? KeyModifiers.Meta : 0);

    public static KeyModifiers Held(this KeyEventArgs e) => Swap(e.KeyModifiers);
    public static KeyModifiers Held(this PointerEventArgs e) => Swap(e.KeyModifiers);

    /// <summary>La propia tecla: la de ⌘ hace de Ctrl.</summary>
    public static Key MainKey(this KeyEventArgs e) => Mac && e.Key is Key.LWin or Key.RWin ? Key.LeftCtrl : e.Key;

    /// <summary>La tecla de borrar: un Mac portátil solo tiene la de retroceso.</summary>
    public static bool Deletes(Key key) => key == Key.Delete || Mac && key == Key.Back;

    /// <summary>El botón derecho, o Control y clic, que en Mac es lo mismo.</summary>
    public static bool IsSecondary(this PointerPressedEventArgs e, Visual over) =>
        e.GetCurrentPoint(over).Properties is var p && (p.IsRightButtonPressed || Mac && p.IsLeftButtonPressed && (e.KeyModifiers & KeyModifiers.Control) != 0);

    /// <summary>Un atajo que en Mac es otro, porque el de siempre ya lo usa el sistema o porque allí se espera ese.</summary>
    public static string Native(string gesture) => !Mac ? gesture : gesture switch
    {
        "Ctrl+H" => "Ctrl+Alt+F",
        "Ctrl+Y" => "Ctrl+Shift+Z",
        "Ctrl+K" => "Ctrl+OemComma",
        "Ctrl+G" => "Ctrl+Alt+G",
        "F11" => "Meta+Ctrl+F",
        // ⌥ y una flecha mueven el cursor por palabras al escribir, y el menú se la quitaría al cuadro. Fuera de él sigue valiendo.
        "Alt+F4" or "Alt+Left" or "Alt+Right" => "",
        _ => gesture
    };

    /// <summary>El gesto para un menú, con las teclas de verdad.</summary>
    public static KeyGesture? Gesture(string gesture)
    {
        if (gesture is "Ctrl++" or "Ctrl+-") return Mac ? new KeyGesture(gesture == "Ctrl++" ? Key.OemPlus : Key.OemMinus, KeyModifiers.Meta) : null;
        // «Ctrl+1» se entendería como la tecla número 1 de la lista, no como la del 1.
        if (gesture.Length > 1 && char.IsDigit(gesture[^1]) && gesture[^2] == '+') gesture = gesture[..^1] + "D" + gesture[^1];
        try { return KeyGesture.Parse(gesture) is var made && Mac ? new KeyGesture(made.Key, Swap(made.KeyModifiers)) : made; }
        catch (Exception e) when (e is ArgumentException or FormatException) { return null; }
    }

    /// <summary>Las teclas, por su nombre en el idioma de la app: «Ctrl+Mayús+Supr» es «Strg+Umschalt+Entf» en alemán.</summary>
    private static readonly (string Name, string Local)[] Names = [.. ((string[])["Ctrl", "Mayús", "Supr", "Intro", "Espacio", "Inicio", "Fin", "Re Pág", "Av Pág"]).Select(n => (n, T(n))).Where(n => n.Item1 != n.Item2).OrderByDescending(n => n.Item2.Length)];

    /// <summary>De «Ctrl+Shift+Delete», como lo escribe Avalonia, a las teclas como se llaman aquí.</summary>
    public static string Local(string gesture) => gesture.Replace("Shift", T("Mayús")).Replace("Delete", T("Supr")).Replace("Ctrl", T("Ctrl"));

    /// <summary>Lo contrario, para pasarlas a los signos del Mac. Solo donde es una tecla seguro: tras un «+», delante de él, o entre dobles corchetes.</summary>
    private static string Canonical(string text)
    {
        foreach (var (name, local) in Names)
        {
            string key = Regex.Escape(local);
            text = Regex.Replace(text, $@"(?<=\+){key}(?!\w)|(?<!\w){key}(?=\+)|(?<=\[\[){key}(?=\]\])", name);
            if (name is "Ctrl" or "Mayús" or "Supr") text = Regex.Replace(text, $@"(?<!\w){key}(?!\w)", name);
        }
        return text;
    }

    [GeneratedRegex(@"(?<![\w+])(?<held>(?:(?:Ctrl|Mayús|Shift|Alt|Meta)\+)+)(?<key>[^\s,;.)\]«»“”„]+|[,;.])|\bCtrl\b|\bAlt\b|\bMayús\b|\bSupr\b|(?<!fn [⌃⌥⇧⌘]*)\bF(?<number>\d{1,2})\b")]
    private static partial Regex Chords();

    /// <summary>Un texto con sus atajos como los escribe un Mac: «Ctrl+Mayús+D» es «⇧⌘D», y «Ctrl+Clic», «⌘ clic». Pasarlo dos veces da lo mismo: hay textos que llegan ya cambiados.</summary>
    public static string Say(string text)
    {
        if (!Mac || text.Length == 0) return text;
        text = Canonical(text);
        // Los que en Mac son otros.
        text = text.Replace(T("; también Ctrl+W"), "").Replace("; también Ctrl+W", "").Replace("Ctrl+F4", "Ctrl+W").Replace("Ctrl+Y", "Ctrl+Mayús+Z").Replace("Ctrl+Re Pág", "fn Ctrl+↑").Replace("Ctrl+Av Pág", "fn Ctrl+↓").Replace("[[Inicio]]", "[[fn ←]]").Replace("[[Fin]]", "[[fn →]]").Replace("Ctrl+H", "Ctrl+Alt+F").Replace("Ctrl+K", "Ctrl+,").Replace("Ctrl+Tab", "Meta+Tab").Replace("Ctrl+G", "Ctrl+Alt+G").Replace("F11", "Meta+Ctrl+F")
            .Replace(T("desde el Explorador"), T("desde el Finder"));
        return Chords().Replace(text, m =>
        {
            if (m.Groups["number"].Success) return "fn F" + m.Groups["number"].Value;
            if (!m.Groups["held"].Success) return m.Value switch { "Ctrl" => "⌘", "Alt" => "⌥", "Mayús" => "⇧", _ => "⌫" };
            string held = m.Groups["held"].Value, key = m.Groups["key"].Value;
            string signs = (held.Contains("Meta+") ? "⌃" : "") + (held.Contains("Alt+") ? "⌥" : "") + (held.Contains("Mayús+") || held.Contains("Shift+") ? "⇧" : "") + (held.Contains("Ctrl+") ? "⌘" : "");
            key = key switch { "Intro" => "↩", "Tab" => "⇥", "Supr" or "Delete" => "⌫", "Left" => "←", "Right" => "→", "OemComma" => ",", _ => key };
            if (key.Length > 1 && key[0] == 'F' && char.IsDigit(key[1])) return $"fn {signs}{key}";
            return key.Length == 1 ? signs + key : $"{signs} {Inside(key)}";
        });
    }

    /// <summary>Las ayudas que salen al pasar el ratón se ponen en muchos sitios: se corrigen todas aquí.</summary>
    public static void FixTips()
    {
        if (Mac) ToolTip.TipProperty.Changed.AddClassHandler<Control>((control, e) => { if (e.NewValue is string tip && Say(tip) is var said && said != tip) ToolTip.SetTip(control, said); });
    }
}
