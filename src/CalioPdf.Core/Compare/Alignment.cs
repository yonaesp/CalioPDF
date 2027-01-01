using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;

namespace CalioPdf.Core.Compare;

public enum AlignResult
{
    /// <summary>Ya coincidían.</summary>
    Same,
    /// <summary>Estaba corrida, o a otro tamaño, y se ha encajado.</summary>
    Moved,
    /// <summary>No se parecen lo bastante: se dejan como están, esquina con esquina.</summary>
    Unsure
}

/// <summary>Encaja una hoja encima de otra. Todo en puntos y «como se ve», con el origen abajo a la izquierda, y siempre de la antigua a la nueva.</summary>
public static class Alignment
{
    /// <summary>Con dos puntos en cada hoja: salen el desplazamiento, el giro y la escala. Null si los de alguna están casi en el mismo sitio.</summary>
    public static Affine? ByPoints((double X, double Y) from1, (double X, double Y) from2, (double X, double Y) to1, (double X, double Y) to2)
    {
        double fx = from2.X - from1.X, fy = from2.Y - from1.Y, tx = to2.X - to1.X, ty = to2.Y - to1.Y, size = fx * fx + fy * fy;
        if (size < 25 || tx * tx + ty * ty < 25) return null;
        double a = (fx * tx + fy * ty) / size, b = (fx * ty - fy * tx) / size;
        return new(a, b, -b, a, to1.X - a * from1.X + b * from1.Y, to1.Y - b * from1.X - a * from1.Y);
    }

    /// <summary>Los bordes de una hoja, de 0 a 255: lo que cambia de un punto al de al lado. Ni el tono del papel de un escaneo ni una zona rellena o una foto cuentan, solo sus contornos.</summary>
    private sealed class Edges
    {
        public readonly int Width, Height;
        public readonly byte[] Strong;
        public readonly double Energy;

        public Edges((int Width, int Height, byte[] Gray) map)
        {
            (Width, Height) = (map.Width, map.Height);
            var raw = new ushort[Width * Height];
            var count = new int[512];
            for (int y = 1; y < Height - 1; y++)
                for (int x = 1, at = y * Width + 1; x < Width - 1; x++, at++)
                    count[raw[at] = (ushort)(Math.Abs(map.Gray[at + 1] - map.Gray[at - 1]) + Math.Abs(map.Gray[at + Width] - map.Gray[at - Width]))]++;
            // En una hoja grande vista en pequeño las rayas finas son casi blancas: se mide contra lo más marcado de esta hoja.
            int top = 511, drawn = count.Skip(4).Sum();
            for (int left = drawn / 50; top > 24 && (left -= count[top]) > 0; top--) { }
            Strong = new byte[raw.Length];
            for (int n = 0; n < raw.Length; n++) Strong[n] = (byte)Math.Min(255, raw[n] * 255 / top);
            Energy = Math.Sqrt(Strong.Sum(v => (double)v * v));
        }

        /// <summary>Los puntos marcados, como mucho unos <paramref name="most"/>, repartidos por toda la hoja, y por cuánto hay que multiplicar su suma para que valga por la de todos.</summary>
        public ((int X, int Y, int Value)[] List, double Share) Points(int most)
        {
            int count = Strong.Count(d => d > 40), skip = Math.Max(1, count / most);
            var points = new List<(int, int, int)>(Math.Min(count, most) + 1);
            double energy = 0;
            // Con un paso fijo se cogerían siempre los mismos puntos de una raya recta.
            uint dice = 2463534242;
            for (int i = 0; i < Strong.Length; i++)
            {
                if (Strong[i] <= 40) continue;
                dice ^= dice << 13; dice ^= dice >> 17; dice ^= dice << 5;
                if (skip > 1 && dice % (uint)skip != 0) continue;
                points.Add((i % Width, i / Width, Strong[i]));
                energy += (double)Strong[i] * Strong[i];
            }
            return ([.. points], energy > 0 ? Energy / energy : 0);
        }
    }

    /// <summary>La hoja en grises. Se pinta una sola vez, a la escala mayor: un plano cargado tarda un segundo, y las pequeñas salen de esta.</summary>
    private static (int Width, int Height, byte[] Gray) Read(PdfiumDocument document, int page, double scale)
    {
        PageBitmap map = document.Render(page, scale, annotations: false);
        var gray = new byte[map.Width * map.Height];
        for (int y = 0; y < map.Height; y++)
            for (int x = 0, at = y * map.Stride, to = y * map.Width; x < map.Width; x++, at += 4, to++) gray[to] = (byte)((map.Bgra[at] * 29 + map.Bgra[at + 1] * 150 + map.Bgra[at + 2] * 77) >> 8);
        return (map.Width, map.Height, gray);
    }

    private static (int Width, int Height, byte[] Gray) Smaller((int Width, int Height, byte[] Gray) map, int times)
    {
        if (times <= 1) return map;
        int w = Math.Max(1, map.Width / times), h = Math.Max(1, map.Height / times);
        var gray = new byte[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int sum = 0, seen = 0;
                for (int v = y * times; v < Math.Min(map.Height, (y + 1) * times); v++)
                    for (int u = x * times; u < Math.Min(map.Width, (x + 1) * times); u++) { sum += map.Gray[v * map.Width + u]; seen++; }
                gray[y * w + x] = (byte)(sum / Math.Max(1, seen));
            }
        return (w, h, gray);
    }

    /// <summary>Cuánto coinciden dos hojas con la primera corrida, de 0 a 1.</summary>
    private static double Score(((int X, int Y, int Value)[] List, double Share) points, Edges on, int dx, int dy)
    {
        long sum = 0;
        foreach (var (px, py, value) in points.List)
        {
            int x = px + dx, y = py + dy;
            if ((uint)x < (uint)on.Width && (uint)y < (uint)on.Height) sum += value * on.Strong[y * on.Width + x];
        }
        return on.Energy <= 0 ? 0 : sum * points.Share / on.Energy;
    }

    /// <summary>Busca cómo encaja la hoja antigua sobre la nueva: primero en pequeño, hasta un cuarto de hoja, y después afinando hasta menos de una décima de punto. Si son del mismo
    /// plano a otro tamaño (A1 y su copia en A3), también la escala.</summary>
    public static (Affine Fit, AlignResult How) Find(PdfiumDocument old, int p, PdfiumDocument now, int q, CancellationToken cancel)
    {
        var (ow, oh) = old.GetGeometry(p).Displayed;
        var (nw, nh) = now.GetGeometry(q).Displayed;
        if (Math.Min(Math.Min(ow, oh), Math.Min(nw, nh)) < 10) return (Affine.Identity, AlignResult.Unsure);
        double ratio = nw / ow;
        (Affine Fit, double Score, double Plain) best = Try(1);
        // A otro tamaño, pero de la misma forma: puede ser la misma hoja reducida.
        if (Math.Abs(ratio - 1) > 0.02 && Math.Abs(nh / oh / ratio - 1) < 0.03 && Try(ratio) is var scaled && scaled.Score > best.Score + 0.03) best = (scaled.Fit, scaled.Score, best.Plain);
        // Nada en común: mover por mover solo confunde.
        if (best.Score < 0.2) return (Affine.Identity, AlignResult.Unsure);
        bool still = best.Fit.A == 1 && Math.Abs(best.Fit.E) < 0.1 && Math.Abs(best.Fit.F) < 0.1;
        if (still || best.Score < best.Plain + 0.04) return (Affine.Identity, best.Plain < 0.2 ? AlignResult.Unsure : AlignResult.Same);
        return (best.Fit, AlignResult.Moved);

        // Con la hoja antigua ampliada tantas veces.
        (Affine Fit, double Score, double Plain) Try(double times)
        {
            double longest = Math.Max(Math.Max(ow, oh) * times, Math.Max(nw, nh)), area = Math.Max(ow * oh * times * times, nw * nh);
            double fine = Math.Min(4, Math.Sqrt(12_000_000 / area));
            cancel.ThrowIfCancellationRequested();
            var a = Read(old, p, fine * times);
            cancel.ThrowIfCancellationRequested();
            var b = Read(now, q, fine);
            int middle = Math.Max(1, (int)Math.Round(fine * longest / 1024)), small = middle * 4;
            // Se mide desde arriba, como los píxeles; al final se pasa a desde abajo.
            List<(double X, double Y, double Score)> tries = Coarse(new Edges(Smaller(a, small)), new Edges(Smaller(b, small)), fine / small);
            if (middle > 1) tries = [.. Refine(new Edges(Smaller(a, middle)), new Edges(Smaller(b, middle)), fine / middle, tries, fine / small).OrderByDescending(t => t.Score).Take(2)];
            // «Sin moverla» es esquina de abajo con esquina de abajo, que es desde donde mide un PDF.
            Edges ea = new(a), eb = new(b);
            double plain = Score(ea.Points(40_000), eb, 0, (int)Math.Round((nh - oh * times) * fine));
            (double X, double Y, double Score) found = (0, 0, -1);
            foreach (var t in Refine(ea, eb, fine, [(0, nh - oh * times, 0), .. tries], fine / (middle > 1 ? middle : small))) if (t.Score > found.Score) found = t;
            return (new Affine(times, 0, 0, times, found.X, nh - oh * times - found.Y), found.Score, plain);
        }

        List<(double X, double Y, double Score)> Coarse(Edges a, Edges b, double scale)
        {
            var points = a.Points(6000);
            // La hoja antigua puede haberse puesto desde arriba o desde abajo: se busca alrededor de las dos.
            int reach = Math.Max(4, Math.Max(b.Width, b.Height) / 4), low = Math.Min(0, b.Height - a.Height) - reach, high = Math.Max(0, b.Height - a.Height) + reach, left = Math.Min(0, b.Width - a.Width) - reach, right = Math.Max(0, b.Width - a.Width) + reach;
            var all = new List<(double X, double Y, double Score)>();
            for (int dy = low; dy <= high; dy++)
            {
                cancel.ThrowIfCancellationRequested();
                for (int dx = left; dx <= right; dx++) all.Add((dx, dy, Score(points, b, dx, dy)));
            }
            var kept = new List<(double X, double Y, double Score)>();
            foreach (var c in all.OrderByDescending(c => c.Score))
            {
                if (kept.Count == 6) break;
                if (kept.All(k => Math.Abs(k.X - c.X) > 2 || Math.Abs(k.Y - c.Y) > 2)) kept.Add(c);
            }
            return [.. kept.Select(k => (k.X / scale, k.Y / scale, k.Score))];
        }

        // Cada candidato, mejor colocado a esta escala.
        List<(double X, double Y, double Score)> Refine(Edges a, Edges b, double scale, List<(double X, double Y, double Score)> from, double before)
        {
            var points = a.Points(40_000);
            int around = (int)Math.Ceiling(scale / before) + 1;
            var made = new List<(double, double, double)>();
            foreach (var (fx, fy, _) in from)
            {
                int cx = (int)Math.Round(fx * scale), cy = (int)Math.Round(fy * scale), bx = cx, by = cy;
                double top = -1;
                for (int dy = cy - around; dy <= cy + around; dy++)
                {
                    cancel.ThrowIfCancellationRequested();
                    for (int dx = cx - around; dx <= cx + around; dx++)
                        if (Score(points, b, dx, dy) is var s && s > top) (top, bx, by) = (s, dx, dy);
                }
                // Entre dos píxeles: la cima de la parábola que pasa por el mejor y los de al lado.
                double Peak(double l, double r) => l + r - 2 * top is < -1e-9 and var bend ? Math.Clamp((l - r) / (2 * bend), -0.5, 0.5) : 0;
                double x = bx + Peak(Score(points, b, bx - 1, by), Score(points, b, bx + 1, by)), y = by + Peak(Score(points, b, bx, by - 1), Score(points, b, bx, by + 1));
                made.Add((x / scale, y / scale, top));
            }
            return made;
        }
    }
}
