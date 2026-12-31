using System.Security.Cryptography;

namespace CalioPdf.Core.Ocr;

/// <summary>Los idiomas del reconocimiento de texto (modelos «tessdata_fast» 4.1.0 de Tesseract). Tres van con la app; los demás se bajan la primera vez que se piden.</summary>
public static class OcrLanguages
{
    public sealed record Language(string Code, string Name, int Size, string Hash);

    public static IReadOnlyList<Language> All { get; } =
    [
        new("spa", T("Español"), 2294433, "6f2e04d02774a18f01bed44b1111f2cd7f3ba7ac9dc4373cd3f898a40ea6b464"),
        new("cat", T("Valenciano y catalán"), 1146012, "250db73cd5b380d2798581295dc12f20d0828cdb335a65d833d12dfdbf57117d"),
        new("eng", T("Inglés"), 4113088, "7d4322bd2a7749724879683fc3912cb542f19906c83bcc1a52132556427170b2"),
        new("fra", T("Francés"), 1130365, "ced037562e8c80c13122dece28dd477d399af80911a28791a66a63ac1e3445ca"),
        new("deu", T("Alemán"), 1525436, "19d219bbb6672c869d20a9636c6816a81eb9a71796cb93ebe0cb1530e2cdb22d"),
        new("ita", T("Italiano"), 2701314, "b8f89e1e785118dac4d51ae042c029a64edb5c3ee42ef73027a6d412748d8827"),
        new("por", T("Portugués"), 1982756, "c4932b937207a9514b7514d518b931a99938c02a28a5a5a553f8599ed58b7deb"),
        new("glg", T("Gallego"), 2554555, "7947619c5544d86849f563bd737ad90dbea9f5319fbd838c4747a7a1cd40b260"),
        new("eus", T("Euskera"), 5175921, "40e7418296c355d9fd9ca843d115c51e740089e576e887443e61704823cd6624"),
        new("nld", T("Neerlandés"), 6050296, "ced0e5e046a84c908a6aa7accbef9a232c4a5d9a8276691b81c6ee64d02963f6"),
        new("ron", T("Rumano"), 2376323, "9adfde6b51ba4b97efd10ea37c3070fd3fc2bad7815e81f5c3c198cd96216cc9"),
        new("pol", T("Polaco"), 4765518, "c4476cdbc0e33d898d32345122b7be1cbf85ace15f920f06c7714756e1ef79b2"),
        new("rus", T("Ruso"), 3861738, "e16e5e036cce1d9ec2b00063cf8b54472625b9e14d893a169e2b0dedeb4df225"),
        new("ukr", T("Ucraniano"), 3825102, "d59e53e2bded32f4445f124b4b00240fcac7e8044c003ab822ccb94f0b3db59b"),
        new("ara", T("Árabe"), 1432056, "e3206d3dc87fd50c24a0fb9f01838615911d25168f4e64415244b67d2bb3e729"),
        new("chi_sim", T("Chino simplificado"), 2469156, "a5fcb6f0db1e1d6d8522f39db4e848f05984669172e584e8d76b6b3141e1f730"),
        new("jpn", T("Japonés"), 2471260, "1f5de9236d2e85f5fdf4b3c500f2d4926f8d9449f28f5394472d9e8d83b91b4d"),
    ];

    /// <summary>El del idioma de la app.</summary>
    public static string Usual => Texts.Language switch { "en" => "eng", "fr" => "fra", "de" => "deu", "it" => "ita", "pt" => "por", _ => "spa" };

    // En la app de Mac los datos van aparte del programa: dentro de Contents/MacOS romperían su firma.
    private static string Own { get; } = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsMacOS() && Directory.Exists(Path.Combine(AppContext.BaseDirectory, "../Resources/idiomas")) ? "../Resources/idiomas" : "idiomas"));
    private static string Downloaded => Path.Combine(Brand.DataFolder, "idiomas");

    public static bool Installed(string code) => File.Exists(Path.Combine(Own, code + ".traineddata")) || File.Exists(Path.Combine(Downloaded, code + ".traineddata"));

    /// <summary>El modelo de un idioma. Si no está, se baja del repositorio de Tesseract y se comprueba su huella antes de usarlo.</summary>
    public static byte[] Load(string code, Action<string>? progress, CancellationToken cancel)
    {
        Language language = All.First(l => l.Code == code);
        foreach (string folder in (string[])[Own, Downloaded])
        {
            string file = Path.Combine(folder, code + ".traineddata");
            if (File.Exists(file) && File.ReadAllBytes(file) is var known && Good(known, language)) return known;
        }
        progress?.Invoke(T($"Descargando el idioma: {InsideName(language.Name)} ({language.Size / 1e6:0.0} MB)"));
        byte[] data;
        try
        {
            using var web = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
            data = web.GetByteArrayAsync($"https://github.com/tesseract-ocr/tessdata_fast/raw/4.1.0/{code}.traineddata", cancel).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancel.IsCancellationRequested)
        {
            throw new Tools.ToolError(T($"no se ha podido descargar el idioma «{language.Name}». Comprueba la conexión a internet."));
        }
        if (!Good(data, language)) throw new Tools.ToolError(T($"el idioma «{language.Name}» ha llegado incompleto. Vuelve a intentarlo."));
        Directory.CreateDirectory(Downloaded);
        string part = Path.Combine(Downloaded, code + ".parte");
        File.WriteAllBytes(part, data);
        File.Move(part, Path.Combine(Downloaded, code + ".traineddata"), true);
        return data;
    }

    private static bool Good(byte[] data, Language language) => data.Length == language.Size && Convert.ToHexStringLower(SHA256.HashData(data)) == language.Hash;
}
