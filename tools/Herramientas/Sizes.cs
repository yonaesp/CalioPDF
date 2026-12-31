using System.Diagnostics;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;

namespace CalioPdf.Tools;

/// <summary><c>Herramientas medidas /corpus</c>: lo que mide cada página, leído del fichero, tiene que ser lo mismo que dice PDFium.</summary>
internal static class Sizes
{
    public static int Run(string folder)
    {
        int files = 0, pages = 0, read = 0, wrong = 0;
        var (slow, fast) = (new Stopwatch(), new Stopwatch());
        foreach (string file in Directory.EnumerateFiles(folder, "*.pdf").Order(StringComparer.Ordinal))
        {
            try
            {
                byte[] bytes = File.ReadAllBytes(file);
                using PdfiumDocument one = PdfiumDocument.Open(bytes), other = PdfiumDocument.Open(bytes);
                fast.Start();
                IReadOnlyList<PageGeometry?> known;
                try { known = PageBoxes.Read(TextEditService.OpenDocument(bytes)); } catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { continue; } finally { fast.Stop(); }
                fast.Start(); other.Measure(known); fast.Stop();
                files++;
                for (int i = 0; i < one.PageCount; i++)
                {
                    slow.Start(); PageGeometry a = one.GetGeometry(i); slow.Stop();
                    PageGeometry b = other.GetGeometry(i);
                    pages++;
                    if (i < known.Count && known[i] == b) read++;
                    if (Math.Abs(a.CropLeft - b.CropLeft) + Math.Abs(a.CropBottom - b.CropBottom) + Math.Abs(a.CropRight - b.CropRight) + Math.Abs(a.CropTop - b.CropTop) <= 0.01 && a.Rotation == b.Rotation) continue;
                    wrong++;
                    Console.WriteLine($"MAL {Path.GetFileName(file)} pág. {i + 1}: {b}, y es {a}");
                }
            }
            catch (Exception e) when (TextEditService.IsEngineRefusal(e) || e is InvalidDataException or UnauthorizedAccessException) { }
        }
        Console.WriteLine($"{files} ficheros, {pages} páginas, {read} leídas del fichero, {wrong} mal. PDFium {slow.ElapsedMilliseconds} ms, del fichero {fast.ElapsedMilliseconds} ms.");
        return wrong > 0 || files == 0 ? 1 : 0;
    }
}
