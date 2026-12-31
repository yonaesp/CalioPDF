using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CalioPdf.Core.Compare;
using CalioPdf.Core.Documents;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Forms;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using CalioPdf.Core.Signing;
using CalioPdf.Core.Tools;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Writing;

namespace CalioPdf.Tools;

/// <summary>Lo que salió en la auditoría de la 1.4.0 (docs/seguridad-1.4.0.md).</summary>
internal static partial class SafetyTest
{
    private static readonly string Secret = string.Concat(Enumerable.Repeat("SECRETO-IMAGEN", 22))[..300];
    private static string Photo => Stream(Secret, "/Type/XObject/Subtype/Image/Width 10/Height 10/BitsPerComponent 8/ColorSpace/DeviceRGB");

    private static IEnumerable<(string, Func<string?>)> Third()
    {
        yield return ("formularios-no-recuerdan-claves", () =>
        {
            FormField F(string name, string tip = "", string value = "") => new() { Kind = FormKind.Text, Name = name, Tooltip = tip, Value = value };
            foreach (string label in new[] { "PIN", "Contraseña:", "Clave de acceso", "claveAcceso", "CVV", "cvc2", "Password", "user_password", "Número de tarjeta", "IBAN", "Nº de cuenta", "Código secreto", "Mot de passe", "Kennwort", "Palavra-passe", "pin1", "Security code" })
            {
                if (WrittenRules.Keeps(F(label), "4821")) return $"recuerda lo de «{label}»";
                if (WrittenRules.Keeps(F("Texto1", label), "4821")) return $"recuerda lo de la ayuda «{label}»";
            }
            foreach (string label in new[] { "Nombre", "Opinión", "Código postal", "Compañía", "Teléfono", "Ciudad", "Pasaporte", "Discard", "Descuento" })
                if (!WrittenRules.Keeps(F(label), "Burgos")) return $"ya no recuerda «{label}»";
            return Yes(!WrittenRules.Keeps(F("Nombre", "", "Banco Malo"), "Banco Malo "), "recuerda lo que ya traía el PDF");
        });
        yield return ("tachar-a-mano-también-fuera", () =>
        {
            byte[] pdf = Page(Say("Contrato de Juan Garrido"), root: "/Outlines 6 0 R", trailer: "/Info 8 0 R", more:
                ["<</Type/Outlines/First 7 0 R/Last 7 0 R/Count 1>>", "<</Title(Ficha de Juan Garrido)/Parent 6 0 R/Dest[3 0 R/Fit]>>", "<</Title(Contrato, JUAN  GARRIDO)/Author(Otra persona)>>"]);
            byte[] made = ProtectTools.RedactZones(pdf, [(0, new PdfContentBounds(40, 290, 380, 320))], ["Juan Garrido"], "", default, out string note);
            return No(Inside(made), "Garrido") ?? Yes(Inside(made).Contains("Otra persona") && note.Length > 0, $"se pasa o no lo dice: «{note}»");
        });
        yield return ("imagen-borrada-con-recursos-heredados", () =>
        {
            byte[] pdf = Pdf(["<</Type/Catalog/Pages 2 0 R>>", "<</Type/Pages/Kids[3 0 R 4 0 R]/Count 2/MediaBox[0 0 400 400]/Resources<</XObject<</I1 7 0 R>>>>>>", "<</Type/Page/Parent 2 0 R/Contents 5 0 R>>", "<</Type/Page/Parent 2 0 R/Contents 6 0 R>>",
                Stream("q 100 0 0 100 50 50 cm /I1 Do Q"), Stream("0 0 10 10 re f"), Photo]);
            return Gone(pdf);
        });
        yield return ("imagen-borrada-con-un-grupo-sin-recursos", () => Gone(Page(Say("Hola") + "q 100 0 0 100 50 50 cm /I1 Do Q /G1 Do", resources: "/XObject<</I1 6 0 R/G1 7 0 R>>", more: [Photo, Stream("0 0 10 10 re f", "/Type/XObject/Subtype/Form/BBox[0 0 100 100]")])));
        yield return ("firma-falsa-en-la-casilla", () =>
        {
            byte[] pdf = Page(Say("Hola"), page: "/Annots[6 0 R 7 0 R]", root: "/AcroForm<</NeedAppearances true/DA(/Helv 10 Tf 0 g)/Fields[6 0 R 7 0 R]>>", more:
                ["<</Type/Annot/Subtype/Widget/FT/Sig/T(f)/Rect[0 0 0 0]/F 132/V<</X 1>>>>", "<</Type/Annot/Subtype/Widget/FT/Tx/T(importe)/V(1500)/DA(/Helv 10 Tf 0 g)/Rect[50 200 150 220]/F 4>>"]);
            return Yes(!Inside(FormService.Drawn(pdf)).EndsWith("true") && !Asking(FormService.Drawn(pdf)), "se firmaría sin fijar las casillas");
        });
        yield return ("dos-casillas-del-mismo-campo", () =>
        {
            byte[] pdf = Page(Say("Hola"), page: "/Annots[7 0 R 8 0 R]", root: "/AcroForm<</NeedAppearances true/DA(/Helv 10 Tf 0 g)/Fields[6 0 R]>>", more:
                ["<</FT/Tx/T(importe)/V(1500)/DA(/Helv 10 Tf 0 g)/Kids[7 0 R 8 0 R]>>", "<</Type/Annot/Subtype/Widget/Parent 6 0 R/Rect[50 200 150 220]/F 4/AP<</N 9 0 R>>>>", "<</Type/Annot/Subtype/Widget/Parent 6 0 R/Rect[50 100 150 120]/F 4>>", Stream("", "/Type/XObject/Subtype/Form/BBox[0 0 100 20]")]);
            byte[] drawn = FormService.Drawn(pdf);
            if (Asking(drawn)) return "sigue pidiendo que se dibujen";
            var d = TextEditService.OpenDocument(drawn);
            return Yes(PdfAccess.Get(d, (PdfDictionary)PdfAccess.Resolve(d, new PdfIndirectReference(8, 0)), "AP") is PdfDictionary, "la segunda se queda sin dibujo");
        });
        yield return ("documento-nuevo-sin-historial", () =>
        {
            byte[] pdf = Page(Say("SECRETO VIEJO"));
            byte[] edited = PdfAccess.SetPageContent(TextEditService.OpenDocument(pdf), 0, Encoding.Latin1.GetBytes(Say("Nuevo")));
            using DocumentSession s = DocumentSession.Unsaved(edited, "x.pdf");
            return No(Inside(s.BuildSaveBytes().Bytes), "SECRETO VIEJO");
        });
        yield return ("firma-de-certificado-de-web", WebCertificate);
        yield return ("cambios-pequeños-tras-la-firma", LateChanges);
        yield return ("comparar-otro-tamaño", () =>
        {
            using PdfiumDocument a = PdfiumDocument.Open(Page(Say("Hola a todos") + "0 0 1 rg 60 60 80 80 re f")), b = PdfiumDocument.Open(Page(Say("Hola a todos") + "1 0 0 rg 60 60 80 80 re f", box: "/MediaBox[0 0 400 404]"));
            int n = DocumentComparer.Compare(a, b, false, true, default).Changes.Count;
            return Yes(n >= 2, $"{n} cambios: no dice que el cuadrado es otro");
        });
        yield return ("comparar-una-coma-dibujada", () =>
        {
            const string Lines = "0 g 60 60 3 12 re f 70 60 3 12 re f ";
            using PdfiumDocument a = PdfiumDocument.Open(Page(Say("Hola a todos") + Lines)), b = PdfiumDocument.Open(Page(Say("Hola a todos") + Lines + "66 58 2 4 re f"));
            return Yes(DocumentComparer.Compare(a, b, false, true, default).Changes.Count > 0, "dice que son iguales");
        });
        yield return ("comparar-importes-cambiados-de-sitio", () =>
        {
            using PdfiumDocument a = PdfiumDocument.Open(Page(Say("100", 50, 300) + Say("900", 50, 200))), b = PdfiumDocument.Open(Page(Say("100", 50, 200) + Say("900", 50, 300)));
            using PdfiumDocument c = PdfiumDocument.Open(Page("BT /F1 14 Tf 50 300 Td (10\\262) Tj ET")), d = PdfiumDocument.Open(Page(Say("102")));
            if (DocumentComparer.Compare(a, b, false, true, default).Changes.Count == 0) return "los importes se cambian de renglón y dice que son iguales";
            return Yes(DocumentComparer.Compare(c, d, false, true, default).Changes.Count > 0, "«10²» y «102» le parecen iguales");
        });

        static string? Gone(byte[] pdf)
        {
            PageObject image;
            using (DocumentSession s = DocumentSession.FromBytes(pdf)) image = s.GetImages(0).First(i => i.Bounds.Width > 50);
            using var other = new SkiaSharp.SKBitmap(8, 8);
            other.Erase(SkiaSharp.SKColors.Green);
            return No(Inside(Saved(pdf, PageSurgeon.Delete(pdf, image))), "SECRETO-IMAGEN") ?? (No(Inside(Saved(pdf, ImageSwap.Replace(pdf, image, other))), "SECRETO-IMAGEN") is { } left ? "al cambiarla, " + left : null);
        }
        static bool Asking(byte[] pdf)
        {
            var d = TextEditService.OpenDocument(pdf);
            return PdfAccess.Get(d, (PdfDictionary)PdfAccess.Get(d, (PdfDictionary)PdfAccess.Get(d, d.Trailer, "Root")!, "AcroForm")!, "NeedAppearances") is PdfBoolean { Value: true };
        }
    }

    /// <summary>Con la autoridad de mentira puesta como de confianza, solo mientras dura la prueba.</summary>
    private static string? Trusting(Func<SigningService, X509Certificate2, string?> test)
    {
        using var root = X509Certificate2.CreateFromPemFile("bench-out/firma/pki/raiz.pem", "bench-out/firma/pki/raiz.key");
        using var known = X509CertificateLoader.LoadCertificate(root.RawData);
        using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        store.Add(known);
        try { return test(new SigningService(new OverlayService(Fonts)), root); }
        finally { store.Remove(known); }
    }

    private static string? WebCertificate() => Trusting((service, root) =>
    {
        using RSA key = RSA.Create(2048);
        SigningCertificate Made(string subject, params string[] uses)
        {
            var ask = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            ask.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
            if (uses.Length > 0) ask.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([.. uses.Select(u => new Oid(u))], false));
            X509Certificate2 made = ask.Create(root, DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(20), [1, 2, 3, (byte)uses.Length]);
            return new SigningCertificate(made, key);
        }
        SignatureReport Signed(SigningCertificate who) => SigningService.Check(service.Sign(Page(Say("Hola")), who, new SignRequest("", ""), null).Document)[0];
        const string Web = "1.3.6.1.5.5.7.3.1", Client = "1.3.6.1.5.5.7.3.2", Mail = "1.3.6.1.5.5.7.3.4";
        foreach (string[] uses in new string[][] { [Web], [Web, Client] })
            if (Signed(Made("CN=notaria.example", uses)) is { Trusted: true }) return "un certificado de página web sale como de confianza";
        if (Signed(Made("CN=Ana", Client, Mail)) is not { Trusted: true, Clean: true } || Signed(Made("CN=Ana")) is not { Trusted: true, Clean: true }) return "el de una persona ya no sale como de confianza";
        SignatureReport nobody = Signed(Made("", Mail));
        return Yes(!nobody.Name.Contains("Signature", StringComparison.OrdinalIgnoreCase) && nobody.Name == "Sin nombre en el certificado", $"sin nombre, sale «{nobody.Name}»");
    });

    private static string? LateChanges() => Trusting((service, _) =>
    {
        var who = SigningService.FromFile("bench-out/firma/pki/firma.p12", "prueba");
        byte[] Sign(byte[] pdf, AfterSigning after = AfterSigning.Anything, SealOptions? seal = null) => service.Sign(pdf, who, new SignRequest("", "") { After = after }, seal).Document;
        byte[] Changed(byte[] pdf, Func<PdfDocument, PdfIncrementalUpdateBuilder, PageNode, PdfDictionary> page)
        {
            PdfDocument d = TextEditService.OpenDocument(pdf);
            var update = new PdfIncrementalUpdateBuilder(d);
            PageNode p = PdfAccess.Pages(d)[0];
            update.ReplaceObject(p.Reference.ObjectNumber, page(d, update, p));
            return update.Build();
        }
        // Una coma de letra pequeña.
        byte[] small = Sign(Page("BT /F1 7 Tf 50 300 Td (1.500) Tj ET"));
        if (SigningService.Check(PdfAccess.SetPageContent(TextEditService.OpenDocument(small), 0, "BT /F1 7 Tf 50 300 Td (1,500) Tj ET"u8.ToArray()))[0].Clean) return "«1.500» pasa a «1,500» y sale en verde";
        // Un enlace que va a otro sitio, y algo que solo sale en papel.
        byte[] linked = Sign(Page(Say("Paga"), page: "/Annots[6 0 R]", more: "<</Type/Annot/Subtype/Link/Rect[50 290 90 310]/Border[0 0 0]/A<</S/URI/URI(https://bueno.example)>>>>"));
        byte[] moved = Changed(linked, (d, u, p) => { u.ReplaceObject(6, PdfAccess.With((PdfDictionary)PdfAccess.Resolve(d, new PdfIndirectReference(6, 0)), ("A", PdfAccess.Dict(("S", PdfAccess.N("URI")), ("URI", PdfAccess.Text("https://malo.example")))))); return p.Dictionary; });
        if (!SigningService.Check(linked)[0].Clean) return "la firma con un enlace no sale limpia";
        if (SigningService.Check(moved)[0].Clean) return "el enlace va a otro sitio y sale en verde";
        byte[] paper = Changed(Sign(Page(Say("Hola"))), (d, u, p) => PdfAccess.With(p.Dictionary, ("Annots", new PdfArray([.. PdfAccess.Get(d, p.Dictionary, "Annots") as PdfArray ?? new PdfArray([]), u.AddObject(PdfAccess.Dict(("Type", PdfAccess.N("Annot")), ("Subtype", PdfAccess.N("Stamp")),
            ("F", new PdfInteger(4 | 32)), ("Rect", PdfAccess.Numbers(50, 50, 150, 150)), ("AP", PdfAccess.Dict(("N", u.AddObject(new PdfStream(PdfAccess.Dict(("Type", PdfAccess.N("XObject")), ("Subtype", PdfAccess.N("Form")), ("BBox", PdfAccess.Numbers(0, 0, 100, 100))), "0 0 100 100 re f"u8))))))) ]))));
        if (SigningService.Check(paper)[0].Clean) return "lo que solo sale al imprimir no se cuenta";
        // Un documento que su autor cerró, con otra firma detrás.
        byte[] closed = Sign(Page(Say("Hola")), AfterSigning.Nothing);
        if (!SigningService.Check(closed)[0].Clean) return "un documento cerrado sin tocar no sale limpio";
        if (new SignatureReport("", "", null, "", true, false, true, false, "") { Certifies = AfterSigning.Nothing, LaterSigned = true, Compared = true }.Clean) return "se firma encima de un documento cerrado y sale en verde";
        // Un sello encima de un importe escaneado.
        byte[] scan = Sign(Page("0 g 60 150 6 14 re f 70 150 10 3 re f 70 158 10 3 re f 84 150 4 14 re f 92 150 9 14 re f"));
        SignatureReport[] sealedOver = [.. SigningService.Check(Sign(scan, seal: new SealOptions(0, 0, new(50, 140, 210, 180))))];
        if (sealedOver[0].Clean) return "un sello tapa un importe dibujado y sale en verde";
        return Yes(SigningService.Check(Sign(scan, seal: new SealOptions(0, 0, new(50, 40, 210, 90)))) is [{ Clean: true }, { Clean: true }], "un sello en blanco ya no sale limpio");
    });
}
