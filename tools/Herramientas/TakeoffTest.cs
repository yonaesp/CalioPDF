using System.IO.Compression;
using System.Text;
using CalioPdf.Core;
using CalioPdf.Core.Conversion;
using CalioPdf.Core.Overlay;
using KillerPdf.Engine.Documents;

/// <summary>«obra»: las cuentas de las medidas (huecos, altura, pendiente, partidas), contra números hechos a mano.</summary>
internal static class TakeoffTest
{
    private static int _bad, _seen;

    private static void Is(string what, object? got, object? want)
    {
        _seen++;
        if (Equals(got, want) || got is double a && want is double b && Math.Abs(a - b) < 1e-9 * Math.Max(1, Math.Abs(b))) return;
        _bad++;
        Console.WriteLine($"FALLO {what}: sale «{got}» y tiene que ser «{want}»");
    }

    private static (double, double)[] Box(double x, double y, double w, double h) => [(x, y), (x + w, y), (x + w, y + h), (x, y + h)];
    /// <summary>1 punto = 1 m: los números se siguen a ojo.</summary>
    private static readonly MeasureScale Metres = new(1, "m", 2);
    private static OverlaySpec Area(double? height = null, double? slope = null) => new() { Kind = OverlayKind.Area, Scale = Metres, Height = height, Slope = slope };

    public static int Run()
    {
        (double, double)[] ell = [(0, 0), (10, 0), (10, 4), (4, 4), (4, 10), (0, 10)]; // 64
        Is("área de una L", Takeoff.Of(Area(), ell)!.Label, "64,00 m²");
        Is("área de una L al revés", Takeoff.Of(Area(), [.. ell.Reverse()])!.Label, "64,00 m²");
        Is("L con un hueco", Takeoff.Of(Area(), ell, [Box(1, 1, 2, 2)])!.Label, "60,00 m²");
        Is("L con un hueco, desglose", Takeoff.Of(Area(), ell, [Box(1, 1, 2, 2)])!.Steps()[0], "64,00 − 4,00 m² de huecos");
        Is("dos huecos que se pisan", Takeoff.Of(Area(), ell, [Box(1, 1, 2, 2), Box(2, 1, 2, 2)])!.Label, "58,00 m²");
        Is("el mismo hueco dos veces", Takeoff.Of(Area(), ell, [Box(1, 1, 2, 2), Box(1, 1, 2, 2)])!.Label, "60,00 m²");
        Is("el mismo hueco, uno al revés", Takeoff.Of(Area(), ell, [Box(1, 1, 2, 2), [.. Box(1, 1, 2, 2).Reverse()]])!.Label, "60,00 m²");
        Is("hueco que se sale a medias", Takeoff.Of(Area(), ell, [Box(3, 5, 4, 2)])!.Label, "62,00 m²");
        Is("hueco fuera del todo", Takeoff.Covered(ell, [Box(6, 6, 2, 2)]), 0.0);
        Is("hueco más grande que el área", Takeoff.Of(Area(), ell, [Box(-5, -5, 30, 30)])!.Label, "0,00 m²");
        Is("hueco en triángulo", Takeoff.Covered(Box(0, 0, 10, 10), [[(5, 5), (15, 5), (5, 15)]]), 25.0);
        Is("hueco que se cruza consigo mismo", Takeoff.Covered(Box(0, 0, 10, 10), [[(0, 0), (4, 4), (4, 0), (0, 4)]]), 8.0);
        Is("volumen", Takeoff.Of(Area(0.2), ell, [Box(1, 1, 2, 2)])!.Label, "12,00 m³");
        Is("pendiente del 100 %", Takeoff.Of(Area(slope: 100), Box(0, 0, 10, 10))!.Label, "141,42 m²");
        Is("pendiente y hueco", Takeoff.Of(Area(slope: 75), Box(0, 0, 10, 10), [Box(1, 1, 4, 5)])!.Label, "100,00 m²");
        Is("losa con pendiente", Takeoff.Of(Area(0.2, 75), Box(0, 0, 10, 10))!.Label, "25,00 m³");
        (double, double)[] path = [(0, 0), (3, 4), (3, 10)];
        OverlaySpec run = new() { Kind = OverlayKind.Perimeter, Scale = Metres };
        Is("perímetro", Takeoff.Of(run, path)!.Label, "11,00 m");
        Is("pared", Takeoff.Of(run with { Height = 2.5 }, path)!.Label, "27,50 m²");
        Is("pared, desglose", Takeoff.Of(run with { Height = 2.5 }, path)!.Steps()[0], "11,00 m × 2,50 m de altura");
        Is("rampa", Takeoff.Of(run with { Slope = 75 }, path)!.Label, "13,75 m");
        // Una pared sobre una rampa sigue levantándose en vertical: su superficie es la de la planta.
        Is("pared en rampa", Takeoff.Of(run with { Slope = 75, Height = 2 }, path)!.Label, "22,00 m²");
        Is("distancia con altura", Takeoff.Of(run with { Kind = OverlayKind.Distance, Height = 3 }, [(0, 0), (0, 5)])!.Label, "15,00 m²");
        Takeoff circle = Takeoff.Of(run with { Kind = OverlayKind.Circle }, [(5, 5), (5, 7)])!;
        Is("círculo", circle.Label, "12,57 m²");
        Is("círculo, desglose", circle.Steps()[0], "Radio 2,00 m · diámetro 4,00 m · contorno 12,57 m");
        Is("pilar", Takeoff.Of(run with { Kind = OverlayKind.Circle, Height = 3 }, [(5, 5), (5, 7)])!.Label, "37,70 m³");
        Is("ángulo", Takeoff.Of(run with { Kind = OverlayKind.Angle }, [(5, 0), (0, 0), (0, 5)])!.Label, "90,0°");
        Is("recuento", Takeoff.Of(run with { Kind = OverlayKind.Count }, path)!.Label, "3 ud");
        Is("a 1:100", Takeoff.Of(new OverlaySpec { Kind = OverlayKind.Distance, Scale = new(2.54 / 72, "m") }, [(0, 0), (200, 0)])!.Label, "7,06 m");

        // El rótulo que ya hay manda si solo le separa el redondeo de los puntos; si no, se vuelve a contar.
        OverlaySpec big = Area() with { Text = "10.000,12 m²" };
        Is("rótulo casi igual", Takeoff.Of(big, Box(0, 0, 100, 100))!.Label, "10.000,12 m²");
        Is("rótulo de otra cosa", Takeoff.Of(big with { Text = "9.500,00 m²" }, Box(0, 0, 100, 100))!.Label, "10.000,00 m²");
        Is("rótulo con altura puesta después", Takeoff.Of(big with { Height = 0.5 }, Box(0, 0, 100, 100))!.Label, "5.000,00 m³");
        Is("traída sin su escala", Takeoff.Of(big with { Scale = null }, Box(0, 0, 100, 100)), null);

        // Lo escrito para bloquear el programa: se dice que no, y pronto.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        (double, double)[] comb = [.. Enumerable.Range(0, 900).Select(i => (i % 2 * 1000.0, i * 0.7))], other = [.. Enumerable.Range(0, 900).Select(i => (i * 0.9, i % 2 * 1000.0))];
        Is("miles de cruces", Takeoff.Covered(comb, [other]), null);
        Is("demasiados puntos", Takeoff.Covered([.. comb, .. comb, .. comb], [Box(0, 0, 1, 1)]), null);
        Is("en menos de 2 s", clock.Elapsed.TotalSeconds < 2, true);

        // Dónde va el rótulo.
        bool Inside((double X, double Y) p, (double, double)[] of) => Takeoff.Covered(of, [Box(p.X - 0.05, p.Y - 0.05, 0.1, 0.1)]) is > 0.0099;
        (double, double)[] thin = [(0, 0), (10, 0), (10, 1), (1, 1), (1, 10), (0, 10)];
        Is("rótulo dentro de una L estrecha", Inside(Takeoff.Middle(thin, null, 0.4), thin), true);
        Is("rótulo en el centro si cabe", Takeoff.Middle(Box(0, 0, 10, 10), null, 1), (5.0, 5.0));
        var beside = Takeoff.Middle(Box(0, 0, 10, 10), [Box(3, 3, 4, 4)], 1);
        Is("rótulo fuera del hueco", Takeoff.Covered(Box(3, 3, 4, 4), [Box(beside.X - 0.1, beside.Y - 0.1, 0.2, 0.2)]), 0.0);

        Specs();
        Lists();
        Console.WriteLine(_bad == 0 ? $"bien    {_seen} cuentas" : $"{_bad} FALLOS de {_seen}");
        return _bad == 0 ? 0 : 1;
    }

    /// <summary>La ficha va dentro del PDF y la puede haber escrito cualquiera.</summary>
    private static void Specs()
    {
        OverlaySpec good = Area(2, 30) with { Text = "x", Strokes = [[0, 0, 1, 0, 1, 1, 0, 1]], Holes = [[0.1, 0.1, 0.2, 0.1, 0.2, 0.2]], Item = "02.01 Solera", Price = 18.5, LabelAt = [0.5, 0.5] };
        OverlaySpec? back = OverlaySpec.FromJson(good.ToJson());
        Is("ficha de ida y vuelta", back?.ToJson(), good.ToJson());
        Is("ficha de la 1.4.2", OverlaySpec.FromJson("""{"Kind":"Area","Text":"4,00 m²","Strokes":[[0,0,1,0,1,1]],"Scale":{"PerPoint":1,"Unit":"m","Decimals":2},"Stroke":1}""")?.Kind, OverlayKind.Area);
        OverlaySpec count = new() { Kind = OverlayKind.Count, Strokes = [[0.5, 0.5]], Symbol = OverlayKind.Check };
        Is("recuento de uno", OverlaySpec.FromJson(count.ToJson())?.Symbol, OverlayKind.Check);
        foreach (var (what, bad) in new (string, OverlaySpec)[]
        {
            ("hueco de dos puntos", good with { Holes = [[0, 0, 1, 1]] }), ("hueco con puntos impares", good with { Holes = [[0, 0, 1, 1, 2, 2, 3]] }), ("hueco lejísimos", good with { Holes = [[0, 0, 1e9, 1, 2, 2]] }),
            ("miles de huecos", good with { Holes = [.. Enumerable.Repeat(new double[] { 0, 0, 1, 1, 0, 1 }, 501)] }), ("miles de puntos", good with { Holes = [new double[2 * Takeoff.MostPoints + 2]] }),
            ("altura negativa", good with { Height = -1 }), ("pendiente enorme", good with { Slope = 1e9 }), ("precio negativo", good with { Price = -1 }), ("partida larguísima", good with { Item = new string('x', 201) }),
            ("rótulo de tres números", good with { LabelAt = [1, 2, 3] }), ("rótulo lejísimos", good with { LabelAt = [1e9, 2] }), ("símbolo que no lo es", count with { Symbol = OverlayKind.Image }), ("recuento vacío", count with { Strokes = [] }),
            ("recuento enorme", count with { Strokes = [new double[2 * OverlaySpec.MostSymbols + 2]] }), ("círculo sin radio", count with { Kind = OverlayKind.Circle })
        }) Is("ficha mala: " + what, OverlaySpec.FromJson(bad.ToJson()), null);
        Is("ficha con NaN", OverlaySpec.FromJson(good.ToJson().Replace("\"Height\":2", "\"Height\":1e999")), null);
    }

    private static OverlayItem Item(int page, int index, OverlaySpec spec, double w = 10, double h = 10) => new(page, index, 100 + index, "Polygon", new PdfContentBounds(0, 0, w, h), spec, spec.Text, "Ana", null);

    private static void Lists()
    {
        double[][] square = [[0, 0, 1, 0, 1, 1, 0, 1]];
        OverlayItem[] items =
        [
            Item(0, 0, Area() with { Strokes = square, Item = "12.10", Price = 18.555 }), Item(0, 1, Area() with { Strokes = square, Item = "12.10", Price = 18.555 }, 10, 5), Item(1, 2, Area() with { Strokes = square, Item = "12.9 Solado", Price = 0.125 }),
            Item(1, 3, new() { Kind = OverlayKind.Perimeter, Scale = Metres, Strokes = [[0, 0, 1, 0]], Item = "12.10", Price = 18.555 }), Item(2, 4, Area() with { Strokes = square }),
            Item(2, 5, new() { Kind = OverlayKind.Angle, Strokes = [[0, 0, 1, 0, 1, 1]] }), new(2, 6, 200, "Polygon", new(0, 0, 5, 5), null, "1.250,50 m²", "Otro", null), new(2, 7, 201, "Polygon", new(0, 0, 5, 5), null, "3.5 sq m", "Otro", null),
            new(2, 8, 202, "Polygon", new(0, 0, 5, 5), null, "24 metros de valla", "Otro", null), new(2, 9, 203, "Square", new(0, 0, 5, 5), null, "24 m²", "Otro", null)
        ];
        IReadOnlyList<Measured> all = TakeoffList.Read(items, _ => 0);
        Is("cuántas medidas", all.Count, 8);
        Is("las de otro programa", string.Join(" | ", all.Where(m => m.Takeoff is null).Select(m => m.Main.ToString())), "1.250,50 m² | 3,5 m²");
        IReadOnlyList<MeasuredGroup> groups = TakeoffList.Groups(all);
        Is("partidas, por su código", string.Join(" | ", groups.Select(g => $"{g.Name} {g.Total} {g.Amount:0.00}".Trim())), "12.9 Solado 100,00 m² 12.50 | 12.10 150,00 m² 2783.25 | 12.10 10,00 m 185.55 | Área 100,00 m² | Polígono 1.254,00 m²");
        Is("suma de lo elegido", TakeoffList.SumText(all.Take(4)), "250,00 m² · 10,00 m");
        // Girada, el ancho y el alto se cambian.
        Is("en una página girada", TakeoffList.Of(Item(0, 0, new() { Kind = OverlayKind.Distance, Scale = Metres, Strokes = [[0, 0, 1, 0]] }, 10, 4), 1)?.Main.ToString(), "4,00 m");
        var sheets = TakeoffList.Sheets(all);
        Is("hojas", string.Join(",", sheets.Select(s => s.Name)), "Resumen,Medidas");
        Is("total", string.Join("|", sheets[0].Blocks[0].Rows[^1].Select(c => c!.Text)), "Total, sin 3 medidas que no tienen precio|||||2.981,30");
        Is("sin partidas, una hoja", TakeoffList.Sheets([.. all.Where(m => m.Part.Length == 0)]).Count, 1);
        using var zip = new ZipArchive(new MemoryStream(SheetWriter.Excel(sheets)));
        string Part(string name) { using var r = new StreamReader(zip.GetEntry(name)!.Open()); return r.ReadToEnd(); }
        string first = Part("xl/worksheets/sheet1.xml");
        Is("el código de la partida es texto", first.Contains(">12.10</t>"), true);
        Is("el importe es un número", first.Contains("<v>2783.25</v>"), true);
        Texts.Use("en");
        Is("en inglés, mil es mil", Encoding.UTF8.GetString(SheetWriter.Csv(TakeoffList.Detail(TakeoffList.Read([Item(0, 0, new() { Kind = OverlayKind.Count, Strokes = [new double[2500]] })], _ => 0), false), ',')).Contains("\"1,250\""), true);
        using var english = new ZipArchive(new MemoryStream(SheetWriter.Excel(TakeoffList.Sheets(TakeoffList.Read([Item(0, 0, new() { Kind = OverlayKind.Count, Strokes = [new double[2500]] })], _ => 0)))));
        using (var r = new StreamReader(english.GetEntry("xl/worksheets/sheet1.xml")!.Open())) Is("en inglés, mil es mil en Excel", r.ReadToEnd().Contains("<v>1250</v>"), true);
        Texts.Use("es");
    }
}
