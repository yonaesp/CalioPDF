using CalioPdf.Core.Rendering;
using CalioPdf.Core.Tools;
using SkiaSharp;

namespace CalioPdf.Core.Ocr;

/// <summary>Lo que se le hace a la imagen de un escaneo antes de leerla: ponerla derecha y limpiarla.</summary>
public static class ScanImage
{
    /// <summary>La página en gris, del todo opaca, un byte por píxel.</summary>
    public static unsafe byte[] Gray(SKBitmap map)
    {
        byte[] gray = new byte[map.Width * map.Height];
        byte* from = (byte*)map.GetPixels();
        for (int y = 0; y < map.Height; y++)
        {
            byte* p = from + (long)y * map.RowBytes;
            int at = y * map.Width;
            for (int x = 0; x < map.Width; x++, p += 4) gray[at + x] = (byte)((p[0] * 29 + p[1] * 150 + p[2] * 77 + 128) >> 8);
        }
        return gray;
    }

    /// <summary>Si la imagen tiene ruido (puntos sueltos que no son letra), lo quita con la mediana de cada punto y sus vecinos; si no, la deja igual.</summary>
    public static byte[] Clean(byte[] gray, int width, int height)
    {
        int looked = 0, lone = 0;
        for (int y = 3; y < height - 3; y += 5)
            for (int x = 3 + y % 3; x < width - 3; x += 5) { looked++; if (Lone(gray, width, x, y)) lone++; }
        if (looked == 0 || lone < looked * 0.004) return gray;
        byte[] clean = (byte[])gray.Clone();
        Parallel.For(1, height - 1, new ParallelOptions { MaxDegreeOfParallelism = 2 }, y =>
        {
            Span<byte> near = stackalloc byte[9];
            for (int x = 1; x < width - 1; x++)
            {
                int n = 0;
                for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++) near[n++] = gray[(y + dy) * width + x + dx];
                near.Sort();
                clean[y * width + x] = near[4];
            }
        });
        // Las motas que ocupan más de un punto (al ampliar la imagen crecen) aguantan lo anterior.
        byte[] last = (byte[])clean.Clone();
        Parallel.For(2, height - 2, new ParallelOptions { MaxDegreeOfParallelism = 2 }, y => { for (int x = 2; x < width - 2; x++) if (Lone(clean, width, x, y)) last[y * width + x] = clean[(y - 2) * width + x]; });
        return last;
    }

    /// <summary>¿Un punto suelto, distinto de todo lo que lo rodea a dos puntos de distancia?</summary>
    private static bool Lone(byte[] gray, int width, int x, int y)
    {
        int low = 255, high = 0, v = gray[y * width + x];
        for (int d = -2; d <= 2; d++)
            foreach (int near in (ReadOnlySpan<int>)[(y - 2) * width + x + d, (y + 2) * width + x + d, (y + d) * width + x - 2, (y + d) * width + x + 2])
            {
                int n = gray[near];
                if (n < low) low = n;
                if (n > high) high = n;
                if (high - low >= 60) return false;
            }
        return v < low - 25 || v > high + 25;
    }

    /// <summary>La página con todos los fondos en blanco y todas las letras en negro, también las blancas sobre un color. Null si ya tiene el fondo claro.</summary>
    public static byte[]? Even(byte[] gray, int width, int height)
    {
        const int Cell = 40;
        int w = (width + Cell - 1) / Cell, h = (height + Cell - 1) / Cell;
        var paper = new byte[w * h];
        Parallel.For(0, h, new ParallelOptions { MaxDegreeOfParallelism = 2 }, cy =>
        {
            var counts = new int[256];
            for (int cx = 0; cx < w; cx++)
            {
                Array.Clear(counts);
                int n = 0;
                for (int y = cy * Cell; y < Math.Min(height, (cy + 1) * Cell); y += 2) for (int x = cx * Cell; x < Math.Min(width, (cx + 1) * Cell); x += 2) { counts[gray[y * width + x]]++; n++; }
                int v = 0;
                for (int left = n / 2; v < 255 && (left -= counts[v]) >= 0; v++) { }
                paper[cy * w + cx] = (byte)v;
            }
        });
        if (paper.Count(p => p < 205) < Math.Max(3, paper.Length * 0.004)) return null;
        byte[] even = new byte[gray.Length];
        Parallel.For(0, height, new ParallelOptions { MaxDegreeOfParallelism = 2 }, y =>
        {
            int cy = y / Cell;
            for (int x = 0; x < width; x++)
            {
                // El fondo de este punto es el del trozo de alrededor que más se le parece: en el borde de una franja no se mezclan los dos.
                int cx = x / Cell, v = gray[y * width + x], back = paper[cy * w + cx], best = Math.Abs(v - back);
                for (int j = Math.Max(0, cy - 1); j <= Math.Min(h - 1, cy + 1); j++)
                    for (int i = Math.Max(0, cx - 1); i <= Math.Min(w - 1, cx + 1); i++)
                        if (Math.Abs(paper[j * w + i] - v) is var d && d < best && d < 12) (best, back) = (d, paper[j * w + i]);
                even[y * width + x] = (byte)Math.Clamp(255 - best * 255 / Math.Max(back, 90), 0, 255);
            }
        });
        return even;
    }

    /// <summary>La imagen girada: <paramref name="turn"/> cuartos de vuelta a la derecha y, además, <paramref name="skew"/> grados. Las esquinas quedan en blanco.</summary>
    public static SKBitmap Turn(SKBitmap source, int turn, double skew)
    {
        bool side = turn % 2 != 0;
        var map = new SKBitmap(new SKImageInfo(side ? source.Height : source.Width, side ? source.Width : source.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(map);
        canvas.Clear(SKColors.White);
        canvas.Translate(map.Width / 2f, map.Height / 2f);
        canvas.RotateDegrees((float)(turn * 90 + skew));
        canvas.Translate(-source.Width / 2f, -source.Height / 2f);
        using SKImage image = SKImage.FromBitmap(source);
        canvas.DrawImage(image, 0, 0, skew == 0 ? new SKSamplingOptions(SKFilterMode.Nearest) : new SKSamplingOptions(SKCubicResampler.Mitchell));
        return map;
    }

    /// <summary>Cuántos grados hay que girarla para que las líneas queden derechas (a la derecha, positivos). Hasta 10; 0 si ya lo está o no se ve claro.</summary>
    public static double Skew(byte[] gray, int width, int height)
    {
        // Las líneas de texto dan filas muy oscuras y filas vacías: se busca el giro que más las separa. Primero a saltos de medio grado y después, fino.
        int step = Math.Max(1, (int)Math.Sqrt(width * (double)height / 700_000));
        // Los bordes de un escaneo (la sombra del cristal) son rectas que no dicen cómo está la hoja.
        int mx = width / 20, my = height / 20;
        var points = new List<(float X, float Y)>();
        for (int y = my; y < height - my; y += step)
            for (int x = mx; x < width - mx; x += step)
                if (gray[y * width + x] < 140) points.Add(((x - width / 2f) / step, (y - height / 2f) / step));
        if (points.Count < 300 || points.Count > width / step * (height / step) * 0.45) return 0;
        while (points.Count > 120_000) points = [.. points.Where((_, i) => i % 2 == 0)];
        var rows = new int[(int)((height + width * 0.4) / step) + 8];
        double Score(double angle)
        {
            Array.Clear(rows);
            double tan = Math.Tan(angle * Math.PI / 180);
            int middle = rows.Length / 2;
            foreach ((float x, float y) in points)
            {
                int row = (int)Math.Round(y + x * tan) + middle;
                if ((uint)row < (uint)rows.Length) rows[row]++;
            }
            // Cuánto cambia de una fila a la siguiente: el borde de una línea de texto es más fino que la línea.
            double sum = 0;
            for (int i = 1; i < rows.Length; i++) { double d = rows[i] - rows[i - 1]; sum += d * d; }
            return sum;
        }
        double flat = Score(0), best = 0, top = flat;
        for (double a = -10; a <= 10; a += 0.5) if (Score(a) is var s && s > top) (best, top) = (a, s);
        double from = best;
        for (double a = from - 0.45; a <= from + 0.46; a += 0.05) if (Score(a) is var s && s > top) (best, top) = (a, s);
        return Math.Abs(best) < 0.15 || top < flat * 1.08 ? 0 : best;
    }

    /// <summary>Deja blanco el papel: quita la sombra, el tono amarillento y lo que se transparenta de la otra cara, sin tocar la tinta ni las fotos oscuras.</summary>
    public static unsafe void Whiten(SKBitmap map)
    {
        // El color del papel alrededor de cada punto: lo más claro de cada trozo, suavizado.
        const int Cell = 48;
        int w = (map.Width + Cell - 1) / Cell, h = (map.Height + Cell - 1) / Cell;
        var paper = new float[3][];
        // Papel liso: casi todo el trozo es del mismo tono. En una foto no.
        var flat = new bool[w * h];
        Array.Fill(flat, true);
        byte* pixels = (byte*)map.GetPixels();
        for (int c = 0; c < 3; c++)
        {
            var light = new float[w * h];
            var counts = new int[256];
            for (int cy = 0; cy < h; cy++)
                for (int cx = 0; cx < w; cx++)
                {
                    Array.Clear(counts);
                    int n = 0;
                    for (int y = cy * Cell; y < Math.Min(map.Height, (cy + 1) * Cell); y += 2)
                        for (int x = cx * Cell; x < Math.Min(map.Width, (cx + 1) * Cell); x += 2) { counts[pixels[(long)y * map.RowBytes + x * 4 + c]]++; n++; }
                    int v = 255;
                    for (int left = n / 5; v > 0 && (left -= counts[v]) > 0; v--) { }
                    light[cy * w + cx] = v;
                    int alike = 0;
                    for (int t = Math.Max(0, (int)(v * 0.9)); t <= Math.Min(255, (int)(v * 1.08) + 2); t++) alike += counts[t];
                    if (alike < n * 0.55) flat[cy * w + cx] = false;
                }
            paper[c] = light;
        }
        // Un trozo oscuro (una foto, una franja de color) no es papel: toma el tono del papel de alrededor.
        var whole = new float[3];
        for (int c = 0; c < 3; c++) whole[c] = paper[c].Order().ElementAt(paper[c].Length * 3 / 4);
        // Se sigue de un trozo al de al lado: una sombra oscurece poco a poco, y una foto empieza de golpe.
        var known = new bool[w * h];
        var next = new Queue<int>();
        for (int i = 0; i < w * h; i++) if (Enumerable.Range(0, 3).All(c => paper[c][i] >= whole[c] * 0.86f)) { known[i] = true; next.Enqueue(i); }
        void Spread(Func<int, int, bool> same)
        {
            while (next.Count > 0)
            {
                int at = next.Dequeue(), x = at % w, y = at / w;
                foreach (var (nx, ny) in (ReadOnlySpan<(int, int)>)[(x - 1, y), (x + 1, y), (x, y - 1), (x, y + 1)])
                {
                    if ((uint)nx >= (uint)w || (uint)ny >= (uint)h || known[ny * w + nx] || !same(at, ny * w + nx)) continue;
                    known[ny * w + nx] = true;
                    next.Enqueue(ny * w + nx);
                }
            }
        }
        Spread((from, to) => flat[to] && Enumerable.Range(0, 3).All(c => paper[c][to] > 45 && Math.Abs(paper[c][to] - paper[c][from]) < Math.Max(8, paper[c][from] * 0.12f)));
        // Lo demás no es papel: toma el tono del que tiene más cerca.
        for (int i = 0; i < w * h; i++) if (known[i]) next.Enqueue(i);
        if (next.Count == 0) for (int c = 0; c < 3; c++) Array.Fill(paper[c], whole[c]);
        else Spread((from, to) => { for (int c = 0; c < 3; c++) paper[c][to] = paper[c][from]; return true; });
        for (int c = 0; c < 3; c++)
        {
            var smooth = new float[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float sum = 0; int n = 0;
                    for (int j = Math.Max(0, y - 1); j <= Math.Min(h - 1, y + 1); j++) for (int i = Math.Max(0, x - 1); i <= Math.Min(w - 1, x + 1); i++) { sum += paper[c][j * w + i]; n++; }
                    smooth[y * w + x] = sum / n;
                }
            paper[c] = smooth;
        }
        for (int y = 0; y < map.Height; y++)
        {
            byte* p = pixels + (long)y * map.RowBytes;
            float fy = Math.Clamp((y - Cell / 2f) / Cell, 0, h - 1);
            int y0 = (int)fy, y1 = Math.Min(h - 1, y0 + 1);
            float ty = fy - y0;
            for (int x = 0; x < map.Width; x++, p += 4)
            {
                float fx = Math.Clamp((x - Cell / 2f) / Cell, 0, w - 1);
                int x0 = (int)fx, x1 = Math.Min(w - 1, x0 + 1);
                float tx = fx - x0;
                for (int c = 0; c < 3; c++)
                {
                    float[] l = paper[c];
                    float white = (l[y0 * w + x0] * (1 - tx) + l[y0 * w + x1] * tx) * (1 - ty) + (l[y1 * w + x0] * (1 - tx) + l[y1 * w + x1] * tx) * ty;
                    // Lo que está cerca del papel pasa a blanco; de ahí hacia lo oscuro, se conserva.
                    float v = p[c] / Math.Max(40, white * 0.94f) * 255;
                    p[c] = (byte)Math.Clamp(v, 0, 255);
                }
            }
        }
    }

    /// <summary>Quita las motas: puntos oscuros sueltos de muy pocos píxeles.</summary>
    public static unsafe int Despeckle(SKBitmap map, int dpi)
    {
        int width = map.Width, height = map.Height, limit = Math.Max(3, dpi * dpi / 9000), removed = 0;
        byte[] gray = Gray(map);
        var seen = new bool[gray.Length];
        var spot = new List<int>();
        var queue = new Queue<int>();
        byte* pixels = (byte*)map.GetPixels();
        for (int start = 0; start < gray.Length; start++)
        {
            if (seen[start] || gray[start] >= 170) continue;
            spot.Clear(); queue.Enqueue(start); seen[start] = true;
            while (queue.Count > 0)
            {
                int at = queue.Dequeue(), x = at % width, y = at / width;
                if (spot.Count <= limit) spot.Add(at);
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = x + dx, ny = y + dy;
                        if ((uint)nx >= (uint)width || (uint)ny >= (uint)height) continue;
                        int next = ny * width + nx;
                        if (!seen[next] && gray[next] < 170) { seen[next] = true; queue.Enqueue(next); }
                    }
            }
            if (spot.Count > limit) continue;
            // Un punto de «i», una coma o un punto final tienen letra al lado: esos se quedan.
            int cx = spot[0] % width, cy = spot[0] / width, near = dpi / 9, ink = 0;
            for (int y = Math.Max(0, cy - near); y <= Math.Min(height - 1, cy + near) && ink <= spot.Count + 6; y++)
                for (int x = Math.Max(0, cx - near); x <= Math.Min(width - 1, cx + near); x++) if (gray[y * width + x] < 170) ink++;
            if (ink > spot.Count + 6) continue;
            foreach (int at in spot)
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int x = at % width + dx, y = at / width + dy;
                        if ((uint)x < (uint)width && (uint)y < (uint)height) *(uint*)(pixels + (long)y * map.RowBytes + x * 4) = 0xFFFFFFFF;
                    }
            removed++;
        }
        return removed;
    }

    public static SKBitmap Page(PdfiumDocument render, int page, double dpi)
    {
        var (w, h) = render.GetGeometry(page).Displayed;
        return Raster.ToBitmap(render.Render(page, Math.Min(dpi / 72, 7000 / Math.Max(w, h)), false));
    }
}
