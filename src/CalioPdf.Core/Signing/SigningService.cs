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
    public string Label => $"{Name} · {Issuer} · caduca el {Expires:dd/MM/yyyy}";
}

/// <summary>Dónde va el sello visible (espacio de usuario PDF) y, si se quiere, la firma manuscrita que lo acompaña.</summary>
public sealed record SealOptions(int PageIndex, int Rotation, PdfContentBounds Box, OverlaySpec? Handwritten = null, PdfImage? HandwrittenImage = null);

/// <summary>Qué se deja hacer con el documento después de firmarlo.</summary>
public enum AfterSigning { Anything, Nothing, FillAndSign, FillSignAndComment }

/// <summary>Los servidores que dan la hora oficial. Reciben solo un resumen de la firma, nunca el documento.</summary>
public static class TimeServers
{
    public const string Automatic = "auto";
    public static readonly IReadOnlyList<(string Url, string Name)> All =
    [
        (Automatic, "El primero que responda"), ("http://tss.accv.es:8318/tsa", "ACCV (Generalitat Valenciana)"), ("http://timestamp.digicert.com", "DigiCert"),
        ("http://timestamp.sectigo.com", "Sectigo"), ("http://timestamp.globalsign.com/tsa/r6advanced1", "GlobalSign")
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
            throw new PdfTimestampException("ningún servidor de la hora responde", last!);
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
    /// <summary>La hora que da un servidor de sellos de tiempo, y quién.</summary>
    public DateTimeOffset? OfficialTime { get; init; }
    public string TimeAuthority { get; init; } = "";
    /// <summary>Es solo un sello de tiempo del documento, sin firmante.</summary>
    public bool IsTimeOnly { get; init; }
    public AfterSigning? Certifies { get; init; }
    public bool LongTerm { get; init; }
    public DateTimeOffset? ValidFrom { get; init; }
    public DateTimeOffset? ValidTo { get; init; }

    /// <summary>Quiénes firmaron después, y en qué páginas se ve algo distinto de lo que se firmó.</summary>
    public IReadOnlyList<string> LaterSigners { get; init; } = [];
    public IReadOnlyList<int> LaterPages { get; init; } = [];

    public bool Good => Intact && !Revoked;

    private string After => CoversAll ? "Íntegra: nada ha cambiado desde que se firmó."
        : LaterPages.Count > 0 ? $"Íntegra, pero después se cambió algo en {(LaterPages.Count == 1 ? $"la página {LaterPages[0] + 1}" : $"las páginas {string.Join(", ", LaterPages.Take(8).Select(p => p + 1))}{(LaterPages.Count > 8 ? "…" : "")}")}."
        : LaterSigners.Count > 0 ? $"Íntegra: después solo se añadió la firma de {string.Join(" y la de ", LaterSigners)}." : "Íntegra: lo que se ve es lo que se firmó.";

    public string Summary => !Intact ? "NO VÁLIDA: el documento ha cambiado después de firmarse o la firma está dañada."
        : Revoked ? "NO VÁLIDA: quien emitió el certificado lo ha anulado."
        : After
          + (Trusted ? " El certificado es de confianza en este equipo." : " Este equipo no reconoce a quien emitió el certificado, así que la identidad está sin comprobar.")
          + (Expired ? " El certificado está caducado hoy." : "");

    /// <summary>Todo lo que se sabe de ella, en filas.</summary>
    public IReadOnlyList<(string Name, string Value)> Details
    {
        get
        {
            var rows = new List<(string, string)> { (Good ? "Resultado" : "Problema", Summary) };
            if (Issuer.Length > 0) rows.Add(("Emitido por", Issuer + (ValidFrom is { } from && ValidTo is { } to ? $", válido del {from:dd/MM/yyyy} al {to:dd/MM/yyyy}" : "")));
            if (OfficialTime is { } official) rows.Add(("Fecha", $"{official.ToLocalTime():dd/MM/yyyy HH:mm:ss}, con sello de tiempo de {TimeAuthority}"));
            else if (When is { } when) rows.Add(("Fecha", $"{when.ToLocalTime():dd/MM/yyyy HH:mm:ss}, según el reloj de quien firmó"));
            if (Reason.Length > 0) rows.Add(("Motivo", Reason));
            if (Location.Length > 0) rows.Add(("Lugar", Location));
            if (Certifies is { } after) rows.Add(("Documento certificado", after switch
            {
                AfterSigning.Nothing => "Su autor no permite ningún cambio.", AfterSigning.FillAndSign => "Su autor permite rellenar y firmar.", _ => "Su autor permite rellenar, firmar y comentar."
            }));
            if (LongTerm) rows.Add(("A largo plazo", "Lleva dentro lo necesario para comprobarla cuando el certificado caduque."));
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
        X509Certificate2Collection all = X509CertificateLoader.LoadPkcs12CollectionFromFile(path, password, X509KeyStorageFlags.EphemeralKeySet);
        X509Certificate2 own = all.FirstOrDefault(c => c.HasPrivateKey) ?? throw new CryptographicException("El fichero no trae clave privada.");
        return new SigningCertificate(own, (AsymmetricAlgorithm?)own.GetRSAPrivateKey() ?? own.GetECDsaPrivateKey());
    }

    public static string SealText(SigningCertificate certificate, DateTimeOffset when, string reason) =>
        $"Firmado digitalmente por\n{certificate.Name}\nFecha: {when:dd/MM/yyyy HH:mm:ss zzz}" + (reason.Length > 0 ? $"\nMotivo: {reason}" : "");

    /// <summary>Firma. El segundo valor avisa de lo que no se ha podido añadir a una firma que por lo demás vale.</summary>
    public (byte[] Document, string? Warning) Sign(byte[] source, SigningCertificate certificate, SignRequest request, SealOptions? seal)
    {
        DateTimeOffset now = DateTimeOffset.Now;
        PdfDocument document = TextEditService.OpenDocument(source);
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
        return request.LongTerm ? ValidationData.Embed(signed, request.Fetch) : (signed, null);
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
            var trust = new PdfSignatureTrustOptions { UrlRetrievalTimeout = TimeSpan.FromSeconds(5), UseTrustedSignatureTimestamp = !s.IsDocumentTimestamp };
            PdfSignatureVerificationResult r = PdfSignatureVerifier.VerifyTrust(document, s, trust);
            bool trusted = r.IsCertificateTrusted;
            bool revoked = online && trusted && PdfSignatureVerifier.VerifyTrust(document, s, trust with { RevocationMode = X509RevocationMode.Online }).RevocationStatus == PdfCertificateRevocationStatus.Revoked;
            (DateTimeOffset? official, string authority) = OfficialTime(s);
            reports.Add(new SignatureReport(CommonName(r.SignerSubject) ?? s.SignerName ?? s.FieldName, CommonName(r.SignerIssuer) ?? "", s.SigningTime, s.Reason ?? "",
                r.IsStructurallyValid && r.IsCryptographicallyValid, s.CoversWholeDocument, trusted, r.CertificateNotAfter < DateTimeOffset.Now, r.Error ?? "")
            {
                Field = s.FieldName, Location = s.Location ?? "", Revoked = revoked, OfficialTime = official, TimeAuthority = authority, IsTimeOnly = s.IsDocumentTimestamp,
                Certifies = s.IsCertificationSignature && s.CertificationPermission is { } p && (int)p is >= 1 and <= 3 ? (AfterSigning)(int)p : null,
                LongTerm = HasEvidence(document, s), ValidFrom = r.CertificateNotBefore, ValidTo = r.CertificateNotAfter, SignedLength = s.ByteRange is { Count: 4 } range ? range[2] + range[3] : 0
            });
        }
        for (int n = 0; n < reports.Count; n++)
        {
            SignatureReport r = reports[n];
            if (!r.Intact || r.CoversAll || r.SignedLength <= 0 || r.SignedLength >= source.Length) continue;
            SignatureReport[] later = [.. reports.Where(o => o.SignedLength > r.SignedLength)];
            reports[n] = r with { LaterSigners = [.. later.Select(o => o.Name).Distinct()], LaterPages = Changed(source, (int)r.SignedLength, [.. later.Select(o => o.Field)]) };
        }
        return reports;
    }

    /// <summary>Las páginas que hoy se ven distintas de como se firmaron, sin contar los sellos de las firmas posteriores.</summary>
    private static List<int> Changed(byte[] source, int signedLength, HashSet<string> laterFields)
    {
        var changed = new List<int>();
        try
        {
            using PdfiumDocument then = PdfiumDocument.Open(source[..signedLength]), now = PdfiumDocument.Open(source);
            FormField[] seals = [.. FormService.Read(source).Where(f => laterFields.Contains(f.Name))];
            for (int p = 0; p < Math.Max(then.PageCount, now.PageCount) && p < 80; p++)
            {
                if (p >= then.PageCount || p >= now.PageCount) { changed.Add(p); continue; }
                PageGeometry g = now.GetGeometry(p);
                var a = then.Render(p, 0.6);
                var b = now.Render(p, 0.6);
                if (a.Width != b.Width || a.Height != b.Height) { changed.Add(p); continue; }
                int far = 0;
                var skip = seals.Where(f => f.Page == p).Select(f => (A: g.ToDevice(f.Bounds.Left, f.Bounds.Bottom, 0.6), B: g.ToDevice(f.Bounds.Right, f.Bounds.Top, 0.6))).ToList();
                for (int y = 0; y < a.Height; y++)
                    for (int x = 0; x < a.Width; x++)
                    {
                        int at = (y * a.Width + x) * 4;
                        if (Math.Abs(a.Bgra[at] - b.Bgra[at]) + Math.Abs(a.Bgra[at + 1] - b.Bgra[at + 1]) + Math.Abs(a.Bgra[at + 2] - b.Bgra[at + 2]) < 60) continue;
                        if (skip.Any(s => x >= Math.Min(s.A.X, s.B.X) - 2 && x <= Math.Max(s.A.X, s.B.X) + 2 && y >= Math.Min(s.A.Y, s.B.Y) - 2 && y <= Math.Max(s.A.Y, s.B.Y) + 2)) continue;
                        far++;
                    }
                if (far > 3) changed.Add(p);
            }
        }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e) || e is InvalidDataException) { }
        return changed;
    }

    private static bool HasEvidence(PdfDocument document, PdfSignatureInfo signature)
    {
        try { return PdfPadesValidationDataReader.Read(document, signature) is { CertificateRevocationLists.Count: > 0 } or { OcspResponses.Count: > 0 }; }
        catch (Exception e) when (TextEditService.IsEngineRefusal(e)) { return false; }
    }

    /// <summary>La hora del sello de tiempo que acompaña a la firma, si es de esta firma y está bien hecho.</summary>
    private static (DateTimeOffset? Time, string Authority) OfficialTime(PdfSignatureInfo s)
    {
        try
        {
            var cms = new SignedCms();
            cms.Decode(s.Cms.Span);
            foreach (CryptographicAttributeObject attribute in cms.SignerInfos[0].UnsignedAttributes)
                if (attribute.Oid.Value == PdfTimestampAuthority.SignatureTimestampTokenOid && attribute.Values.Count > 0
                    && Rfc3161TimestampToken.TryDecode(attribute.Values[0].RawData, out Rfc3161TimestampToken? token, out _) && token.VerifySignatureForSignerInfo(cms.SignerInfos[0], out X509Certificate2? by))
                    return (token.TokenInfo.Timestamp, by.GetNameInfo(X509NameType.SimpleName, false));
        }
        catch (CryptographicException) { }
        return (null, "");
    }

    private static string? CommonName(string? subject)
    {
        if (string.IsNullOrEmpty(subject)) return null;
        foreach (X500RelativeDistinguishedName part in new X500DistinguishedName(subject).EnumerateRelativeDistinguishedNames())
            if (!part.HasMultipleElements && part.GetSingleElementType().Value == "2.5.4.3") return part.GetSingleElementValue();
        return subject;
    }
}
