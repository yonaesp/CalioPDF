using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace CalioPdf.Core;

/// <summary>Una versión publicada más nueva que esta. Sin <paramref name="Installer"/> solo se puede enseñar su página.</summary>
public sealed record Update(Version Version, string Page, string? Installer, long Size, string Hash)
{
    public string Name => Version.ToString(3);
}

/// <summary>Las versiones nuevas, en la página de versiones de GitHub. No se envía nada: es la misma petición que hace un navegador al abrirla.
/// La versión de la Store no lo usa, porque a esa la actualiza Windows.</summary>
public static partial class Updates
{
    private static readonly string Latest = Brand.Source.Replace("https://github.com/", "https://api.github.com/repos/") + "/releases/latest";
    private const long Biggest = 200_000_000;

    /// <summary>Una versión particular, con piezas propias, no se cambia por la publicada: las perdería.</summary>
    static partial void Particular(ref bool own);
    public static bool Own { get; } = IsParticular();
    public static bool Available { get; } = !Store.Packaged && !Own;
    private static bool IsParticular() { bool own = false; Particular(ref own); return own; }

    /// <summary>De dónde se baja. Las pruebas ponen aquí un fichero.</summary>
    public static Func<string, CancellationToken, Task<Stream>> Source { get; set; } = OpenAsync;

    private static readonly Lazy<HttpClient> Web = new(() =>
    {
        // El tope es para que conteste. La descarga puede tardar más, y se corta con su propio aviso.
        var web = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        web.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(Brand.Id, typeof(Updates).Assembly.GetName().Version?.ToString(3)));
        return web;
    });

    private static async Task<Stream> OpenAsync(string address, CancellationToken cancel)
    {
        HttpResponseMessage answer = await Web.Value.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
        answer.EnsureSuccessStatusCode();
        return await answer.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
    }

    /// <summary>La versión nueva, o null si ya se tiene la última. Si no se ha podido mirar, lanza <see cref="Tools.ToolError"/>: «no hay» y «no lo sé» no son lo mismo.</summary>
    public static async Task<Update?> CheckAsync(Version current, CancellationToken cancel = default)
    {
        try
        {
            await using Stream answer = await Source(Latest, cancel).ConfigureAwait(false);
            using var reader = new StreamReader(answer);
            return Parse(await reader.ReadToEndAsync(cancel).ConfigureAwait(false), current);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException or TaskCanceledException && !cancel.IsCancellationRequested)
        {
            throw new Tools.ToolError(T("no se ha podido mirar si hay una versión nueva. Comprueba la conexión a internet."));
        }
    }

    /// <summary>Lo que contesta GitHub. El instalador solo vale si está en nuestro repositorio, se llama como debe y trae su huella.</summary>
    public static Update? Parse(string json, Version current)
    {
        using JsonDocument answer = JsonDocument.Parse(json);
        JsonElement release = answer.RootElement;
        if (!Version.TryParse(release.GetProperty("tag_name").GetString()?.TrimStart('v'), out Version? version) || version.Build < 0) throw new FormatException();
        version = new Version(version.Major, version.Minor, version.Build);
        if (version <= new Version(current.Major, current.Minor, Math.Max(0, current.Build))) return null;
        string name = $"{Brand.Id}-{version}-instalador.exe", page = $"{Brand.Source}/releases/tag/v{version}";
        foreach (JsonElement file in release.GetProperty("assets").EnumerateArray())
        {
            if (OperatingSystem.IsMacOS() || Brand.Linux || file.GetProperty("name").GetString() != name) continue;
            string address = file.GetProperty("browser_download_url").GetString() ?? "";
            string hash = file.TryGetProperty("digest", out JsonElement digest) && digest.GetString() is { } d && d.StartsWith("sha256:", StringComparison.Ordinal) ? d[7..].ToLowerInvariant() : "";
            long size = file.GetProperty("size").GetInt64();
            if (address == $"{Brand.Source}/releases/download/v{version}/{name}" && hash.Length == 64 && size is > 0 and < Biggest) return new(version, page, address, size, hash);
        }
        // En Mac y en Linux solo se avisa si esa versión también ha salido para ellos: si no, se ofrecería una que no pueden instalar.
        if ((OperatingSystem.IsMacOS() || Brand.Linux) && !release.GetProperty("assets").EnumerateArray().Any(f => f.GetProperty("name").GetString() is { } n && n.StartsWith($"{Brand.Id}-{version}-{(Brand.Linux ? "linux" : "mac")}", StringComparison.Ordinal))) return null;
        return new(version, page, null, 0, "");
    }

    /// <summary>Baja el instalador y lo comprueba. Devuelve dónde ha quedado.</summary>
    public static async Task<string> DownloadAsync(Update update, Action<double>? progress, CancellationToken cancel)
    {
        string file = Path.Combine(Brand.NewTempFolder(), $"{Brand.Id}-{update.Version}-instalador.exe");
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long done = 0;
            await using (Stream from = await Source(update.Installer!, cancel).ConfigureAwait(false))
            await using (FileStream to = File.Create(file))
            {
                var part = new byte[1 << 17];
                while (true)
                {
                    using var stuck = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                    stuck.CancelAfter(TimeSpan.FromSeconds(60));
                    int read = await from.ReadAsync(part, stuck.Token).ConfigureAwait(false);
                    if (read == 0 || (done += read) > update.Size) break;
                    hash.AppendData(part, 0, read);
                    await to.WriteAsync(part.AsMemory(0, read), cancel).ConfigureAwait(false);
                    progress?.Invoke((double)done / update.Size);
                }
            }
            if (done == update.Size && Convert.ToHexStringLower(hash.GetHashAndReset()) == update.Hash) return file;
            throw new Tools.ToolError(T("la versión nueva ha llegado incompleta o cambiada, y no se ha instalado. Vuelve a intentarlo."));
        }
        catch (Exception e)
        {
            try { Directory.Delete(Path.GetDirectoryName(file)!, true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            if (e is HttpRequestException or IOException || e is OperationCanceledException && !cancel.IsCancellationRequested) throw new Tools.ToolError(T("se ha cortado la descarga de la versión nueva. Comprueba la conexión a internet."));
            throw;
        }
    }
}
