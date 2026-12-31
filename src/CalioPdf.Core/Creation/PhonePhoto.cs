using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace CalioPdf.Core.Creation;

/// <summary>Las fotos HEIC de un móvil. No llevan un lector propio (el formato tiene patentes): las abre el del sistema, que en Mac viene de serie y en Windows se instala desde su tienda.</summary>
public static unsafe class PhonePhoto
{
    /// <summary>«ftyp» y una de sus marcas: lo dice el contenido, no la extensión.</summary>
    public static bool Is(ReadOnlySpan<byte> d) => d.Length > 12 && d[4..].StartsWith("ftyp"u8)
        && (d[8..].StartsWith("hei"u8) || d[8..].StartsWith("hev"u8) || d[8..].StartsWith("mif1"u8) || d[8..].StartsWith("msf1"u8));

    /// <summary>El mismo fichero o, si es una foto HEIC, su copia en JPG: para lo que abre las imágenes por su ruta.</summary>
    public static string Readable(string path)
    {
        var head = new byte[16];
        using (FileStream file = File.OpenRead(path)) if (file.ReadAtLeast(head, 16, throwOnEndOfStream: false) < 16 || !Is(head)) return path;
        try
        {
            using SKBitmap photo = Read(File.ReadAllBytes(path));
            using SKData made = photo.Encode(SKEncodedImageFormat.Jpeg, 95);
            string copy = Path.Combine(Brand.NewTempFolder(), "foto.jpg");
            File.WriteAllBytes(copy, made.ToArray());
            return copy;
        }
        // Quien añade una imagen espera este otro.
        catch (NotSupportedException e) { throw new InvalidDataException(e.Message, e); }
    }

    /// <summary>La foto, ya derecha, en RGBA.</summary>
    public static SKBitmap Read(byte[] data)
    {
        string? own = Brand.Linux ? new[] { "/usr/bin/heif-dec", "/usr/bin/heif-convert" }.FirstOrDefault(File.Exists) ?? throw new NotSupportedException(T("para las fotos HEIC falta el programa que las lee. Instala «libheif-examples» (en Fedora, «libheif-tools»).")) : null;
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS() && own is null) throw new NotSupportedException(T("las fotos HEIC solo se abren en Windows y en Mac."));
        string folder = Brand.NewTempFolder(), file = Path.Combine(folder, "foto.heic");
        try
        {
            File.WriteAllBytes(file, data);
            if (OperatingSystem.IsWindows()) return FromWindows(file);
            string made = Path.Combine(folder, "foto.png");
            return own is not null ? With(own, [file, made], made) : With("/usr/bin/sips", ["-s", "format", "png", file, "--out", made], made);
        }
        finally { try { Directory.Delete(folder, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    /// <summary>Con el programa del sistema que la pasa a PNG.</summary>
    private static SKBitmap With(string program, string[] args, string made)
    {
        var info = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string a in args) info.ArgumentList.Add(a);
        try
        {
            using Process run = Process.Start(info)!;
            run.OutputDataReceived += static (_, _) => { };
            run.ErrorDataReceived += static (_, _) => { };
            run.BeginOutputReadLine();
            run.BeginErrorReadLine();
            if (!run.WaitForExit(60_000)) { run.Kill(); throw new NotSupportedException(T("la foto ha tardado demasiado en abrirse.")); }
        }
        catch (Win32Exception) { throw new NotSupportedException(T($"{Brand.System} no ha podido abrir la foto.")); }
        // «sips» acaba bien también cuando no sabe leerla: lo que cuenta es que haya salido algo.
        using (SKCodec? codec = File.Exists(made) ? SKCodec.Create(made) : null) if (codec is not null && (long)codec.Info.Width * codec.Info.Height > Limits.Pixels * 2) throw new NotSupportedException(T("la foto es demasiado grande."));
        return File.Exists(made) && SKBitmap.Decode(made) is { } photo ? photo : throw new NotSupportedException(T("la foto está dañada."));
    }

    // ───────────────────────── Windows: su componente de imágenes (WIC) ─────────────────────────
    // Se llama a sus funciones por el sitio que ocupan en cada interfaz (wincodec.h), sin el COM de .NET, que va apagado.

    private const int NoReader = unchecked((int)0x88982F50), NoCodecPart = unchecked((int)0xC00D5212);
    private static readonly Guid Factory = new("cacaf262-9370-4615-a13b-9f5539da4c0a"), IFactory = new("ec5ec8a9-c395-4314-9c77-54d7a935ff70"), Rgba = new("f5c7ad2d-6a8d-43dd-a7a8-a29935261ae9");

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr reserved, uint how);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
    [DllImport("ole32.dll")] private static extern int CoCreateInstance(in Guid what, IntPtr outer, uint where, in Guid face, out IntPtr made);

    private static void* At(IntPtr it, int place) => (*(void***)it)[place];
    private static void Free(IntPtr it) { if (it != 0) ((delegate* unmanaged[Stdcall]<IntPtr, uint>)At(it, 2))(it); }

    private static void Check(int result)
    {
        if (result >= 0) return;
        // Sin el lector de HEIC, o con él pero sin el de HEVC, que es lo que lleva dentro.
        if (result is NoReader or NoCodecPart || (uint)result is 0x88982F8B or 0x88982F41 or 0x80040154) throw new NotSupportedException(T("a Windows le falta el lector de fotos HEIC. Instala desde Microsoft Store «Extensiones de imagen HEIF» y «Extensiones de vídeo HEVC», y prueba otra vez."));
        throw new NotSupportedException(T($"Windows no ha podido abrir la foto (código {(uint)result:X8})."));
    }

    private static SKBitmap FromWindows(string file)
    {
        // Si el hilo ya tenía COM de otra manera, vale igual; y entonces no hay que soltarlo.
        bool started = CoInitializeEx(0, 0) >= 0;
        IntPtr factory = 0, decoder = 0, frame = 0, converter = 0;
        try
        {
            Check(CoCreateInstance(Factory, 0, 1, IFactory, out factory));
            fixed (char* name = file) Check(((delegate* unmanaged[Stdcall]<IntPtr, char*, Guid*, uint, int, IntPtr*, int>)At(factory, 3))(factory, name, null, 0x80000000, 0, &decoder));
            Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)At(decoder, 13))(decoder, 0, &frame));
            uint w, h;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, uint*, uint*, int>)At(frame, 3))(frame, &w, &h));
            if ((long)w * h is 0 or > Limits.Pixels * 2) throw new NotSupportedException(T("la imagen es demasiado grande."));
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)At(factory, 10))(factory, &converter));
            fixed (Guid* format = &Rgba) Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, int, IntPtr, double, int, int>)At(converter, 8))(converter, frame, format, 0, 0, 0, 0));
            var photo = new SKBitmap(new SKImageInfo((int)w, (int)h, SKColorType.Rgba8888, SKAlphaType.Unpremul));
            int result = ((delegate* unmanaged[Stdcall]<IntPtr, void*, uint, uint, void*, int>)At(converter, 7))(converter, null, (uint)photo.RowBytes, (uint)photo.ByteCount, (void*)photo.GetPixels());
            if (result < 0) photo.Dispose();
            Check(result);
            return photo;
        }
        finally
        {
            foreach (IntPtr it in new[] { converter, frame, decoder, factory }) Free(it);
            if (started) CoUninitialize();
        }
    }
}
