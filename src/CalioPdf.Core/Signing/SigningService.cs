using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using CalioPdf.Core.Editing;
using CalioPdf.Core.Forms;
using CalioPdf.Core.Overlay;
using CalioPdf.Core.Pdf;
using CalioPdf.Core.Rendering;
using KillerPdf.Engine.Authoring;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Objects;
using KillerPdf.Engine.Signing;
using KillerPdf.Engine.Writing;
using static CalioPdf.Core.Pdf.PdfAccess;

namespace CalioPdf.Core.Signing;

/// <summary>Un certificado con el que se puede firmar.</summary>
/// <param name="Key">La clave de un .p12, que solo está en memoria: Windows no la encuentra partiendo del certificado. Con uno
/// instalado es null y la busca el sistema, que es quien pide el PIN del DNIe.</param>
public sealed record SigningCertificate(X509Certificate2 Certificate, AsymmetricAlgorithm? Key = null)
{
    public string Name => Certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
    public string Issuer => Certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: true);
    public DateTime Expires => Certificate.NotAfter;
    /// <summary>El de firma del DNIe lleva «no repudio»; el de autenticación, no.</summary>
    public bool ForSigning => Certificate.Extensions.OfType<X509KeyUsageExtension>().FirstOrDefault() is not { } usage
        || (usage.KeyUsages & X509KeyUsageFlags.NonRepudiation) != 0;
    public string Label => T($"{Name} · {Issuer} · caduca el {Expires:dd/MM/yyyy}");
}

/// <summary>Dónde va el sello visible (espacio de usuario PDF) y, si se quiere, la firma manuscrita que lo acompaña.</summary>
public sealed record SealOptions(int PageIndex, int Rotation, PdfContentBounds Box, OverlaySpec? Handwritten = null, PdfImage? HandwrittenImage = null);

/// <summary>Qué se deja hacer con el documento después de firmarlo.</summary>
public enum AfterSigning { Anything, Nothing, FillAndSign, FillSignAndComment }

/// <summary>Los servidores que dan la hora oficial. Reciben solo un resumen de la firma, nunca el documento.</summary>
public static class TimeServers
{
    public const string Automatic = "auto";
    public static string NoTimeServer => T("ningún servidor de la hora responde");
    public static readonly IReadOnlyList<(string Url, string Name)> All =
    [
        (Automatic, T("El primero que responda")), ("http://tss.accv.es:8318/tsa", T("ACCV (Generalitat Valenciana)")), ("http://timestamp.digicert.com", T("DigiCert")),
        ("http://timestamp.sectigo.com", T("Sectigo")), ("http://timestamp.globalsign.com/tsa/r6advanced1", T("GlobalSign"))
    ];

    internal static Func<ReadOnlyMemory<byte>, byte[]> Transport(string server)
    {
        string[] places = server == Automatic ? [.. All.Skip(1).Select(a => a.Url)] : [server];
        return request =>
        {
            Exception? last = null;
            foreach (string place in places)
                try { return PdfTimestampAuthority.HttpTransport(new Uri(place), timeout: TimeSpan.FromSeconds(12))(request); }
                catch (Exception e) when (e is CryptographicException or System.Net.Http.HttpRequestException or OperationCanceledException or IOException) { last = e; }
            throw new PdfTimestampException(NoTimeServer, last!);
        };
    }
}

/// <summary>Cómo se firma.</summary>
public sealed record SignRequest(string Reason = "", string Location = "")
{
    /// <summary>Una casilla de firma del documento, o null para ponerla donde se diga.</summary>
    public FormField? Field { get; init; }
    public AfterSigning After { get; init; }
    /// <summary>El servidor que da la hora oficial, o vacío.</summary>
    public string TimeServer { get; init; } = "";
    /// <summary>Mete dentro lo necesario para comprobar la firma cuando el certificado haya caducado.</summary>
    public bool LongTerm { get; init; }
    /// <summary>Solo para las pruebas: sin red.</summary>
    public Func<ReadOnlyMemory<byte>, byte[]>? TimeTransport { get; init; }
    public Func<Uri, byte[]?>? Fetch { get; init; }
}

/// <summary>Una firma que ya trae el documento y lo que se ha podido comprobar de ella.</summary>
public sealed record SignatureReport(string Name, string Issuer, DateTimeOffset? When, string Reason, bool Intact, bool CoversAll, bool Trusted, bool Expired, string Error)
{
    public string Field { get; init; } = "";
    public string Location { get; init; } = "";
    /// <summary>Cuántos bytes del fichero son el documento tal como se firmó.</summary>
    public long SignedLength { get; init; }
    public bool Revoked { get; init; }
    /// <summary>Se ha preguntado si está anulado y nadie ha sabido contestar.</summary>
    public bool RevocationUnknown { get; init; }
    /// <summary>La hora que da un servidor de sellos de tiempo, y quién.</summary>
    public DateTimeOffset? OfficialTime { get; init; }
    public string TimeAuthority { get; init; } = "";
    /// <summary>Quien da la hora es de confianza en este equipo. Si no, cualquiera ha podido escribirla.</summary>
    public bool TimeTrusted { get; init; }
    /// <summary>Es solo un sello de tiempo del documento, sin firmante.</summary>
    public bool IsTimeOnly { get; init; }
    public AfterSigning? Certifies { get; init; }
    public bool LongTerm { get; init; }
    public DateTimeOffset? ValidFrom { get; init; }
    public DateTimeOffset? ValidTo { get; init; }

    /// <summary>Quiénes firmaron después, y en qué páginas se ve algo distinto de lo que se firmó.</summary>
    public IReadOnlyList<string> LaterSigners { get; init; } = [];
    public IReadOnlyList<int> LaterPages { get; init; } = [];

    /// <summary>Se ha podido comparar entero lo de ahora con lo que se firmó.</summary>
    public bool Compared { get; init; } = true;

    public bool Good => Intact && !Revoked;
    /// <summary>Vale, y además lo que se ve es lo que se firmó: solo esto se enseña en verde.</summary>
    public bool Clean => Good && !RevocationUnknown && !BreaksCertification && (CoversAll || Compared && LaterPages.Count == 0 && !LaterUnseen);

    /// <summary>Después de firmar se cambió algo que no se ve en las páginas: adónde va un enlace, un adjunto, una acción o lo que solo sale al imprimir.</summary>
    public bool LaterUnseen { get; init; }
    /// <summary>Después hay otra firma con certificado (un sello de tiempo no cuenta: no cambia nada de lo que se dice).</summary>
    public bool LaterSigned { get; init; }
    /// <summary>Su autor cerró el documento y aun así se le ha añadido algo.</summary>
    public bool BreaksCertification => Certifies == AfterSigning.Nothing && !CoversAll && (LaterSigned || LaterUnseen || LaterPages.Count > 0);

    private string After => CoversAll ? T("Íntegra: nada ha cambiado desde que se firmó.")
        : LaterPages.Count > 0 ? T($"Íntegra, pero después {(LaterSigners.Count > 0 ? T($"se añadió la firma de {string.Join(T(" y la de "), LaterSigners)} y ") : "")}se cambió algo en {(LaterPages.Count == 1 ? T($"la página {LaterPages[0] + 1}") : T($"las páginas {string.Join(", ", LaterPages.Take(8).Select(p => p + 1))}{(LaterPages.Count > 8 ? "…" : "")}"))}.")
        : !Compared ? T("La firma es buena, pero después se añadió algo al documento y no se ha podido comparar todo. Mira «Ver el documento tal como se firmó».")
        : LaterUnseen ? T("Íntegra, y las páginas se ven como se firmaron, pero después se cambió algo que no se ve en ellas: un enlace, un adjunto, una acción o algo que solo sale al imprimir.")
        : LaterSigners.Count > 0 ? T($"Íntegra: después solo se añadió la firma de {string.Join(T(" y la de "), LaterSigners)}.") : T("Íntegra: lo que se ve es lo que se firmó.");

    /// <summary>La firma usa un sistema que no sabemos comprobar: no es lo mismo que estar mal.</summary>
    public bool Unknown => !Intact && (Error.StartsWith("Unknown algorithm", StringComparison.Ordinal) || Error.Contains("is not valid for signature algorithm", StringComparison.Ordinal));
    /// <summary>No hay una firma que se pueda leer entera: falta el certificado, está cortada o no dice qué parte del fichero firma.</summary>
    private bool Unreadable => !Intact && (Error.Contains("byte range and CMS", StringComparison.Ordinal) || Error.StartsWith("ASN1", StringComparison.Ordinal) || Error.Contains("original signer", StringComparison.Ordinal));

    public string Summary => Unknown ? T("SIN COMPROBAR: está hecha con un sistema que este programa no conoce. No quiere decir que el documento haya cambiado: compruébala en Adobe Reader.")
        : Unreadable ? T("NO VÁLIDA: la firma está incompleta o mal escrita, y no se puede saber si el documento ha cambiado.")
        : !Intact ? T("NO VÁLIDA: el documento ha cambiado después de firmarse o la firma está dañada.")
        : Revoked ? T("NO VÁLIDA: quien emitió el certificado lo ha anulado.")
        : After
          + (BreaksCertification ? T(" Su autor no permitía ningún cambio, y se ha hecho después.") : "")
          + (Trusted ? T(" El certificado es de confianza en este equipo.") : T(" Este equipo no reconoce a quien emitió el certificado, así que la identidad está sin comprobar."))
          + (RevocationUnknown ? T(" No se ha podido preguntar si lo han anulado.") : "")
          + (Expired ? T(" El certificado está caducado hoy.") : "");

    /// <summary>Todo lo que se sabe de ella, en filas.</summary>
    public IReadOnlyList<(string Name, string Value)> Details
    {
        get
        {
            var rows = new List<(string, string)> { (Good ? T("Resultado") : T("Problema"), Summary) };
            if (Issuer.Length > 0) rows.Add((T("Emitido por"), Issuer + (ValidFrom is { } from && ValidTo is { } to ? T($", válido del {from:dd/MM/yyyy} al {to:dd/MM/yyyy}") : "")));
            if (OfficialTime is { } official) rows.Add((T("Fecha"), T($"{official.ToLocalTime():dd/MM/yyyy HH:mm:ss}, con sello de tiempo de {TimeAuthority}{(TimeTrusted ? "" : T(", que este equipo no reconoce: la hora está sin comprobar"))}")));
            else if (When is { } when) rows.Add((T("Fecha"), T($"{when.ToLocalTime():dd/MM/yyyy HH:mm:ss}, según el reloj de quien firmó")));
            if (Reason.Length > 0) rows.Add((T("Motivo"), Reason));
            if (Location.Length > 0) rows.Add((T("Lugar"), Location));
            if (Certifies is { } after) rows.Add((T("Documento certificado"), after switch
            {
                AfterSigning.Nothing => T("Su autor no permite ningún cambio."), AfterSigning.FillAndSign => T("Su autor permite rellenar y firmar."), _ => T("Su autor permite rellenar, firmar y comentar.")
            }));
            if (LongTerm) rows.Add((T("A largo plazo"), T("Lleva dentro lo necesario para comprobarla cuando el certificado caduque.")));
            return rows;
        }
    }
}

/// <summary>Firma con certificado (PAdES básico, el que comprueba Acrobat) y comprobación de firmas.</summary>
public sealed class SigningService(OverlayService overlays)
{
    /// <summary>Los certificados con clave privada del usuario: FNMT instalado, DNIe en el lector, el de empresa…</summary>
    public static IReadOnlyList<SigningCertificate> Installed()
    {
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        try { store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly); }
        catch (CryptographicException) { return []; }
        return [.. store.Certificates.Where(CanSign).Select(c => new SigningCertificate(c)).OrderByDescending(c => c.ForSigning).ThenBy(c => c.Name)];
    }

    private static bool CanSign(X509Certificate2 c)
    {
        if (!c.HasPrivateKey || c.NotAfter < DateTime.Now || c.NotBefore > DateTime.Now) return false;
        return c.Extensions.OfType<X509KeyUsageExtension>().FirstOrDefault() is not { } usage
            || (usage.KeyUsages & (X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation)) != 0;
    }

    public static SigningCertificate FromFile(string path, string password)
    {
        // Un Mac no sabe tener la clave solo en memoria: .NET usa allí un llavero de paso, que borra al acabar.
        X509Certificate2Collection all = X509CertificateLoader.LoadPkcs12CollectionFromFile(path, password, OperatingSystem.IsMacOS() ? X509KeyStorageFlags.DefaultKeySet : X509KeyStorageFlags.EphemeralKeySet);
        X509Certificate2 own = all.FirstOrDefault(c => c.HasPrivateKey) ?? throw new CryptographicException(T("El fichero no trae clave privada."));
        return new SigningCertificate(own, (AsymmetricAlgorithm?)own.GetRSAPrivateKey() ?? own.GetECDsaPrivateKey());
    }

    public static string SealText(SigningCertificate certificate, DateTimeOffset when, string reason) =>
        T($"Firmado digitalmente por\n{certificate.Name}\nFecha: {when:dd/MM/yyyy HH:mm:ss zzz}") + (reason.Length > 0 ? T($"\nMotivo: {reason}") : "");

    /// <summary>Firma. El segundo valor avisa de lo que no se ha podido añadir a una firma que por lo demás vale.</summary>
    public (byte[] Document, string? Warning) Sign(byte[] source, SigningCertificate certificate, SignRequest request, SealOptions? seal)
    {
        DateTimeOffset now = DateTimeOffset.Now;
        source = FormService.Drawn(source);
        PdfDocument document = TextEditService.OpenDocument(source);
        // La casilla se busca aquí otra vez: al preparar el fichero ha podido cambiar de número.
        if (request.Field is { } asked && FormService.Read(document).FirstOrDefault(f => f.Kind == FormKind.Signature && f.Name == asked.Name) is { } same) request = request with { Field = same };
        string field = request.Field?.Name ?? PdfDetachedSignatureWriter.FindAvailableSignatureFieldName(document, preferNewField: true);
        if (seal is not null) document = PdfDocument.Open(AddSeal(source, field, seal, SealText(certificate, now, request.Reason), request.Field));
        byte[] signed = PdfDetachedSignatureWriter.Sign(document, data => Cms(data, certificate), new PdfSignatureOptions
        {
            PageIndex = request.Field?.Page ?? seal?.PageIndex ?? 0,
            FieldName = field,
            SignerName = certificate.Name,
            Reason = request.Reason.Length > 0 ? request.Reason : null,
            Location = request.Location.Length > 0 ? request.Location : null,
            SigningTime = now,
            SignerCertificate = certificate.Certificate.RawData,
            CertificationPermission = request.After == AfterSigning.Anything ? null : (PdfSignatureCertificationPermission)(int)request.After,
            RequestTimestamp = request.TimeServer.Length > 0,
                        TimestampTransport = request.TimeServer.Length == 0 ? null : request.TimeTransport ?? TimeServers.Transport(request.TimeServer)
        });
        (byte[] made, string? warning) = request.LongTerm ? ValidationData.Embed(signed, field, request.Fetch) : (signed, null);
        if (warning is not null) warning = T($"No se ha podido asegurar a largo plazo: {warning}.");
        // La hora llega sin cifrar: si no la avala una autoridad que este equipo conozca, puede ser de cualquiera.
        if (request.TimeServer.Length > 0 && Check(made).LastOrDefault(s => s.Field == field) is { TimeTrusted: false }) warning = string.Join(' ', new[] { warning, T("La hora oficial la ha dado una autoridad que este equipo no conoce.") }.Where(w => !string.IsNullOrEmpty(w)));
        // Con una firma de antes no se puede fijar el dibujo de las casillas sin estropearla: al menos, que se sepa.
        if (FormService.AsksToDraw(source)) warning = string.Join(' ', new[] { warning, T("El documento pide a cada programa que dibuje sus casillas a su manera: en otro podrían verse distintas de como las has firmado.") }.Where(w => w is { Length: > 0 }));
        return (made, warning);
    }

    /// <summary>Deja en la página un campo de firma vacío con nuestro dibujo dentro. El motor lo firma después sin tocar el
    /// dibujo; el suyo propio solo sabe escribir texto.</summary>
    private byte[] AddSeal(byte[] source, string field, SealOptions seal, string text, FormField? existing)
    {
        OverlaySpec spec = (seal.Handwritten ?? new OverlaySpec()) with { Kind = OverlayKind.Seal, Text = text, Opacity = 1 };
        PdfDocument document = PdfDocument.Open(overlays.Add(source, seal.PageIndex, seal.Rotation, seal.Box, spec, seal.HandwrittenImage));
        PageNode page = Pages(document)[seal.PageIndex];
        var reference = (PdfIndirectReference)((PdfArray)Get(document, page.Dictionary, "Annots")!)[^1];
        var stamp = (PdfDictionary)Resolve(document, reference);
        var update = new PdfIncrementalUpdateBuilder(document);
        if (existing is not null)
        {
            // El dibujo pasa a la casilla que ya había, y el sello provisional desaparece.
            var widget = (PdfDictionary)Resolve(document, new PdfIndirectReference(existing.ObjectNumber, existing.Generation));
            update.ReplaceObject(existing.ObjectNumber, With(widget, ("AP", stamp[N("AP")]), ("F", new PdfInteger(((long)Number(Get(document, widget, "F")) | 4 | 128) & ~2L))));
            update.ReplaceObject(page.Reference.ObjectNumber, With(page.Dictionary, ("Annots", new PdfArray(((PdfArray)Get(document, page.Dictionary, "Annots")!).SkipLast(1)))));
            update.ReplaceObject(reference.ObjectNumber, Dict());
            return update.Build();
        }
        update.ReplaceObject(reference.ObjectNumber, Dict(("Type", N("Annot")), ("Subtype", N("Widget")), ("FT", N("Sig")), ("T", PdfAccess.Text(field)),
            ("Rect", stamp[N("Rect")]), ("F", new PdfInteger(4 | 128)), ("P", page.Reference), ("AP", stamp[N("AP")])));
        var rootReference = (PdfIndirectReference)document.Trailer[N("Root")];
        var root = (PdfDictionary)Resolve(document, rootReference);
        PdfDictionary form = Get(document, root, "AcroForm") as PdfDictionary ?? new PdfDictionary([]);
        PdfArray fields = Get(document, form, "Fields") as PdfArray ?? new PdfArray([]);
        PdfDictionary changed = With(form, ("Fields", new PdfArray(fields.Append(reference))),
            ("SigFlags", new PdfInteger((long)Number(Get(document, form, "SigFlags")) | 3)));
        if (root.TryGetValue(N("AcroForm"), out PdfObject? own) && own is PdfIndirectReference formReference) update.ReplaceObject(formReference.ObjectNumber, changed);
        else update.ReplaceObject(rootReference.ObjectNumber, With(root, ("AcroForm", changed)));
        return update.Build();
    }

    private static byte[] Cms(ReadOnlyMemory<byte> data, SigningCertificate certificate)
    {
        try { return Cms(data, certificate, X509IncludeOption.ExcludeRoot); }
        catch (CryptographicException e) when (e.Message.Contains("chain", StringComparison.OrdinalIgnoreCase))
        {
            return Cms(data, certificate, X509IncludeOption.EndCertOnly);
        }
    }

    private static byte[] Cms(ReadOnlyMemory<byte> data, SigningCertificate certificate, X509IncludeOption include)
    {
        var signer = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, certificate.Certificate, certificate.Key)
        {
            DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.1"), // SHA-256
            IncludeOption = include
        };
        // signing-certificate-v2: PAdES exige que la firma diga con qué certificado se hizo. La hora va en el PDF (/M), no aquí.
        var asn = new AsnWriter(AsnEncodingRules.DER);
        using (asn.PushSequence())
        using (asn.PushSequence())
        using (asn.PushSequence())
            asn.WriteOctetString(SHA256.HashData(certificate.Certificate.RawData));
        signer.SignedAttributes.Add(new AsnEncodedData(new Oid("1.2.840.113549.1.9.16.2.47"), asn.Encode()));
        var cms = new SignedCms(new ContentInfo(data.ToArray()), detached: true);
        cms.ComputeSignature(signer, silent: false); // el DNIe pide aquí su PIN
        return cms.Encode();
    }

    /// <param name="online">Pregunta además a quien emitió el certificado si lo ha anulado.</param>
    public static IReadOnlyList<SignatureReport> Check(byte[] source, bool online = false)
    {
        PdfDocument document = TextEditService.OpenDocument(source);
        var reports = new List<SignatureReport>();
        foreach (PdfSignatureInfo s in PdfSignatureReader.Read(document).Where(s => s.IsSigned))
        {
            var trust = new PdfSignatureTrustOptions { UrlRetrievalTimeout = TimeSpan.FromSeconds(5), UseTrustedSignatureTimestamp = !s.IsDocumentTimestamp, DisableCertificateDownloads = true };
            // Primero sin salir a internet: las direcciones de un certificado las pone quien lo hizo. Solo se pregunta por la anulación si ya es de confianza.
            PdfSignatureVerificationResult r = PdfSignatureVerifier.VerifyTrust(document, s, trust);
            bool trusted = r.IsCertificateTrusted && MadeForSigning(s);
            PdfCertificateRevocationStatus? state = !online || !trusted ? null : PdfSignatureVerifier.VerifyTrust(document, s, trust with { RevocationMode = X509RevocationMode.Online, DisableCertificateDownloads = false }).RevocationStatus;
            (DateTimeOffset? official, string authority, bool known) = OfficialTime(s);
            reports.Add(new SignatureReport(CommonName(r.SignerSubject) ?? T("Sin nombre en el certificado"), CommonName(r.SignerIssuer) ?? "", s.SigningTime, s.Reason ?? "",
                r.IsStructurallyValid && r.IsCryptographicallyValid, s.CoversWholeDocument, trusted, r.CertificateNotAfter < DateTimeOffset.Now, r.Error ?? "")
            {
                Field = s.FieldName, Location = s.Location ?? "", Revoked = state == PdfCertificateRevocationStatus.Revoked, RevocationUnknown = state is not null and not PdfCertificateRevocationStatus.Good and not PdfCertificateRevocationStatus.Revoked,
                OfficialTime = official, TimeAuthority = authority, TimeTrusted = known, IsTimeOnly = s.IsDocumentTimestamp,
                Certifies = s.IsCertificationSignature && s.CertificationPermission is { } p && (int)p is >= 1 and <= 3 ? (AfterSigning)(int)p : null,
                LongTerm = HasEvidence(document, s), ValidFrom = r.CertificateNotBefore, ValidTo = r.CertificateNotAfter, SignedLength = s.ByteRange is { Count: 4 } range ? range[2] + range[3] : 0
            });
        }
        int budget = ComparedPages;
        // De la última a la primera: el sello de una firma posterior solo se da por bueno si ella misma sigue intacta.
        foreach (int n in Enumerable.Range(0, reports.Count).OrderByDescending(n => reports[n].SignedLength))
        {
            SignatureReport r = reports[n];
            if (!r.Intact || r.CoversAll || r.SignedLength <= 0 || r.SignedLength >= source.Length) continue;
            SignatureReport[] later = [.. reports.Where(o => o.SignedLength > r.SignedLength)];
            (List<int> pages, bool unseen, bool all) = Changed(source, (int)r.SignedLength,
                // Un sello de tiempo lo consigue cualquiera, gratis y sin decir quién es: lo que dibuje cuenta como un cambio.
                [.. later.Where(o => o is { Clean: true, Trusted: true, IsTimeOnly: false }).Select(o => o.Field)], ref budget);
            reports[n] = r with { LaterSigners = [.. later.Select(o => o.Name).Distinct()], LaterPages = pages, LaterUnseen = unseen, LaterSigned = later.Any(o => !o.IsTimeOnly), Compared = all };
        }
        return reports;
    }

    /// <summary>Páginas que se comparan entre todas las firmas: con cientos de firmas en un documento largo no acabaría.</summary>
    private const int ComparedPages = 1000;

    /// <summary>El documento sin el dibujo de esas firmas, y dónde estaban. Se quita el sello en vez de no mirar lo que hay debajo: una casilla de
    /// firma puede ocupar la página entera.</summary>
    private static (byte[] Bytes, ILookup<int, PdfContentBounds> Seals) WithoutSeals(byte[] source, HashSet<string> fields)
    {
        FormField[] seals = fields.Count == 0 ? [] : [.. FormService.Read(source).Where(f => f.Kind == FormKind.Signature && fields.Contains(f.Name))];
        ILookup<int, PdfContentBounds> places = seals.ToLookup(f => f.Page, f => f.Bounds);
        if (seals.Length == 0) return (source, places);
        PdfDocument document = TextEditService.OpenDocument(source);
        IReadOnlyList<PageNode> pages = PdfAccess.Pages(document);
        var update = new PdfIncrementalUpdateBuilder(document);
        bool any = false;
        foreach (var group in seals.GroupBy(f => f.Page))
        {
            PageNode page = pages[group.Key];
            if (PdfAccess.Get(document, page.Dictionary, "Annots") is not PdfArray annots) continue;
            var numbers = group.Select(f => f.ObjectNumber).ToHashSet();
            update.ReplaceObject(page.Reference.ObjectNumber, PdfAccess.With(page.Dictionary, ("Annots", new PdfArray([.. annots.Where(a => a is not PdfIndirectReference r || !numbers.Contains(r.ObjectNumber))]))));
            any = true;
        }
        return (any ? update.Build() : source, places);
    }

    /// <summary>Si esos sellos tapan demasiado para ser solo una firma: buena parte de la página que se firmó, o un número, una fecha o una frase de las que tenía.</summary>
    private static bool Hides(PdfiumDocument signed, int page, IReadOnlyList<PdfContentBounds> seals)
    {
        if (seals.Count == 0) return false;
        PageGeometry g = signed.GetGeometry(page);
        if (seals.Sum(s => s.Width * s.Height) > 0.25 * g.Width * g.Height) return true;
        var under = signed.GetText(page).Letters.Where(l => l.HasBox && seals.Any(s => (l.Left + l.Right) / 2 is var x && (l.Bottom + l.Top) / 2 is var y && x > s.Left && x < s.Right && y > s.Bottom && y < s.Top)).ToList();
        return under.Count(l => !string.IsNullOrWhiteSpace(l.Text)) > 30 || under.Any(l => l.Text.Any(char.IsDigit)) || Ink(signed, page, g, seals);
    }

    /// <summary>Si debajo de esos sellos hay algo pintado que no es texto que se pueda leer: un importe escaneado, un dibujo, otra firma. Las rayas («Firma: ____», el marco de una casilla) no cuentan.</summary>
    private static bool Ink(PdfiumDocument signed, int page, PageGeometry g, IReadOnlyList<PdfContentBounds> seals)
    {
        var (w, h) = g.Displayed;
        double scale = Math.Min(2, 3000 / Math.Max(w, h));
        PageBitmap map = signed.Render(page, scale);
        (int L, int T, int R, int B) Place(double left, double bottom, double right, double top)
        {
            var (ax, ay) = Compare.DocumentComparer.Shown(g, left, bottom);
            var (bx, by) = Compare.DocumentComparer.Shown(g, right, top);
            return (Math.Max(0, (int)(Math.Min(ax, bx) * scale) - 1), Math.Max(0, (int)(Math.Min(ay, by) * scale) - 1), Math.Min(map.Width, (int)(Math.Max(ax, bx) * scale) + 2), Math.Min(map.Height, (int)(Math.Max(ay, by) * scale) + 2));
        }
        var read = signed.GetText(page).Letters.Where(l => l.HasBox && !string.IsNullOrWhiteSpace(l.Text)).Select(l => Place(l.Left, l.Bottom, l.Right, l.Top)).ToList();
        foreach (PdfContentBounds s in seals)
        {
            var (l, t, r, b) = Place(s.Left, s.Bottom, s.Right, s.Top);
            int wide = r - l, tall = b - t;
            if (wide < 3 || tall < 3) continue;
            var light = new int[wide * tall];
            var count = new int[256];
            for (int y = 0; y < tall; y++)
                for (int x = 0; x < wide; x++)
                {
                    int at = (y + t) * map.Stride + (x + l) * 4;
                    count[light[y * wide + x] = (map.Bgra[at] + map.Bgra[at + 1] * 2 + map.Bgra[at + 2]) / 4]++;
                }
            int paper = Array.IndexOf(count, count.Max());
            var ink = new bool[wide * tall];
            for (int i = 0; i < ink.Length; i++) ink[i] = Math.Abs(light[i] - paper) > 70;
            foreach (var (ll, lt, lr, lb) in read.Where(c => c.L < r && c.R > l && c.T < b && c.B > t))
                for (int y = Math.Max(lt, t); y < Math.Min(lb, b); y++) Array.Fill(ink, false, (y - t) * wide + Math.Max(ll, l) - l, Math.Min(lr, r) - Math.Max(ll, l));
            bool[] rows = [.. Enumerable.Range(0, tall).Select(y => ink.AsSpan(y * wide, wide).Count(true) > wide * 0.5)], cols = [.. Enumerable.Range(0, wide).Select(x => Enumerable.Range(0, tall).Count(y => ink[y * wide + x]) > tall * 0.6)];
            int left = 0;
            for (int y = 0; y < tall; y++) if (!rows[y]) for (int x = 0; x < wide; x++) if (!cols[x] && ink[y * wide + x]) left++;
            // Una cifra de letra pequeña son unos 25 puntos a esta escala.
            if (left > 20 * scale * scale / 4) return true;
        }
        return false;
    }

    // Para firmar documentos o correo, o para cualquier cosa. Los mismos usos que admite Acrobat.
    private static readonly string[] SigningUses = ["2.5.29.37.0", "1.3.6.1.5.5.7.3.4", "1.3.6.1.5.5.7.3.3", "1.3.6.1.5.5.7.3.36", "1.3.6.1.4.1.311.10.3.12", "1.2.840.113583.1.1.5"];

    /// <summary>El certificado es para firmar, y no el de una página web, que se consigue gratis y no dice quién es nadie.</summary>
    private static bool MadeForSigning(PdfSignatureInfo s)
    {
        try
        {
            var cms = new SignedCms();
            cms.Decode(s.Cms.Span);
            if (cms.SignerInfos is not [{ Certificate: { } own }, ..]) return false;
            if (own.Extensions.OfType<X509KeyUsageExtension>().FirstOrDefault() is { } key && (key.KeyUsages & (X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation)) == 0) return false;
            if (own.Extensions.OfType<X509EnhancedKeyUsageExtension>().FirstOrDefault() is not { } ext) return true;
            string?[] uses = [.. ext.EnhancedKeyUsages.Cast<Oid>().Select(o => o.Value)];
            if (s.IsDocumentTimestamp) return uses.Contains("1.3.6.1.5.5.7.3.8");
            // Algunos de persona solo llevan «identificarse»; los de web llevan además «servidor».
            return uses.Any(u => SigningUses.Contains(u)) || uses.Contains("1.3.6.1.5.5.7.3.2") && !uses.Contains("1.3.6.1.5.5.7.3.1");
        }
        catch (CryptographicException) { return false; }
    }

    /// <summary>Las páginas que hoy se ven distintas de como se firmaron, sin contar los sellos de las firmas posteriores que valen.</summary>
    private static (List<int> Pages, bool Unseen, bool All) Changed(byte[] source, int signedLength, HashSet<string> laterFields, ref int budget)
    {
        var changed = new List<int>();
        bool all = false, unseen = false;
        try
        {
            // Un campo que ya estaba con ese nombre y no era una firma no es el sello de nadie: lo que cambie en él se tiene que ver.
            laterFields.ExceptWith(FormService.Read(source[..signedLength]).Where(f => f.Kind != FormKind.Signature).Select(f => f.Name));
            (byte[] today, ILookup<int, PdfContentBounds> seals) = WithoutSeals(source, laterFields);
            using PdfiumDocument then = PdfiumDocument.Open(WithoutSeals(source[..signedLength], laterFields).Bytes), now = PdfiumDocument.Open(today);
            HashSet<string>? before = UnseenParts.Read(TextEditService.OpenDocument(source[..signedLength]), laterFields), after = UnseenParts.Read(TextEditService.OpenDocument(source), laterFields);
            unseen = before is not null && after is not null && !before.SetEquals(after);
            int pages = Math.Max(then.PageCount, now.PageCount), most = Math.Min(pages, budget);
            budget -= most;
            for (int p = 0; p < most; p++)
            {
                if (p >= then.PageCount || p >= now.PageCount || Hides(then, p, [.. seals[p]])) { changed.Add(p); continue; }
                var a = then.Render(p, 0.6);
                var b = now.Render(p, 0.6);
                if (a.Width != b.Width || a.Height != b.Height) { changed.Add(p); continue; }
                // Las dos salen del mismo programa: si no ha cambiado nada, son iguales punto por punto. Una coma de letra pequeña son dos o tres puntos grises.
                if (!a.Bgra.AsSpan().SequenceEqual(b.Bgra)) changed.Add(p);
            }
            all = most == pages && before is not null && after is not null;
        }
        // Si no se puede mirar, se dice: callarlo sería dar por bueno lo que no se ha visto.
        catch (Exception e) when (TextEditService.IsEngineRefusal(e) || e is InvalidDataException) { }
        return (changed, unseen, all);
    }

    private static bool HasEvidence(PdfDocument document, PdfSignatureInfo signature)
    {
        try { return PdfPadesValidationDataReader.Read(document, signature) is { CertificateRevocationLists.Count: > 0 } or { OcspResponses.Count: > 0 }; }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return false; }
    }

    /// <summary>La hora del sello de tiempo que acompaña a la firma, si es de esta firma y está bien hecho.</summary>
    private static (DateTimeOffset? Time, string Authority, bool Trusted) OfficialTime(PdfSignatureInfo s)
    {
        try
        {
            var cms = new SignedCms();
            cms.Decode(s.Cms.Span);
            foreach (CryptographicAttributeObject attribute in cms.SignerInfos[0].UnsignedAttributes)
                if (attribute.Oid.Value == PdfTimestampAuthority.SignatureTimestampTokenOid && attribute.Values.Count > 0
                    && Rfc3161TimestampToken.TryDecode(attribute.Values[0].RawData, out Rfc3161TimestampToken? token, out _) && token.VerifySignatureForSignerInfo(cms.SignerInfos[0], out X509Certificate2? by))
                {
                    using var chain = new X509Chain { ChainPolicy = { RevocationMode = X509RevocationMode.NoCheck, DisableCertificateDownloads = true, VerificationTimeIgnored = false, VerificationTime = token.TokenInfo.Timestamp.LocalDateTime } };
                    chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.8")); // sellar la hora
                    chain.ChainPolicy.ExtraStore.AddRange(token.AsSignedCms().Certificates);
                    return (token.TokenInfo.Timestamp, by.GetNameInfo(X509NameType.SimpleName, false), chain.Build(by));
                }
        }
        catch (CryptographicException) { }
        return (null, "", false);
    }

    private static string? CommonName(string? subject)
    {
        if (string.IsNullOrEmpty(subject)) return null;
        try
        {
            foreach (X500RelativeDistinguishedName part in new X500DistinguishedName(subject).EnumerateRelativeDistinguishedNames())
                if (!part.HasMultipleElements && part.GetSingleElementType().Value == "2.5.4.3") return part.GetSingleElementValue();
        }
        catch (CryptographicException) { } // un nombre con datos que Windows no conoce: se enseña entero, y la firma se comprueba igual
        return subject;
    }
}
