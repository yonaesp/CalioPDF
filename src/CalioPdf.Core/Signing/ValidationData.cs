using System.Formats.Asn1;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using CalioPdf.Core.Editing;
using KillerPdf.Engine.Documents;
using KillerPdf.Engine.Signing;

namespace CalioPdf.Core.Signing;

/// <summary>Mete en el PDF lo que hará falta para comprobar la firma cuando el certificado haya caducado: la cadena de certificados y
/// las listas de revocados que publica cada emisor. Es lo que Acrobat llama LTV.</summary>
public static class ValidationData
{
    private const string TimestampToken = "1.2.840.113549.1.9.16.2.14", CrlPoints = "2.5.29.31";
    private const int MaxList = 12 * 1024 * 1024;
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(20) };

    /// <summary>Añade las pruebas de la firma de esa casilla. Devuelve el motivo si no se han podido reunir; entonces el documento no cambia.</summary>
    public static (byte[] Document, string? Problem) Embed(byte[] signed, string? field = null, Func<Uri, byte[]?>? fetch = null)
    {
        fetch ??= Download;
        PdfDocument document = TextEditService.OpenDocument(signed);
        if (PdfSignatureReader.Read(document).LastOrDefault(s => s.IsSigned && (field is null || s.FieldName == field)) is not { } signature) return (signed, T("no se ha encontrado la firma"));
        var cms = new SignedCms();
        cms.Decode(signature.Cms.Span);
        var certificates = new Dictionary<string, X509Certificate2>();
        Collect(cms, certificates);
        foreach (CryptographicAttributeObject attribute in cms.SignerInfos[0].UnsignedAttributes)
            if (attribute.Oid.Value == TimestampToken && attribute.Values.Count > 0) { var stamp = new SignedCms(); stamp.Decode(attribute.Values[0].RawData); Collect(stamp, certificates); }

        var lists = new Dictionary<Uri, byte[]>();
        var missing = new List<string>();
        foreach (X509Certificate2 c in certificates.Values.Where(c => c.SubjectName.Name != c.IssuerName.Name))
        {
            List<Uri> places = [.. Places(c)];
            if (places.Any(lists.ContainsKey)) continue;
            byte[]? list = null;
            foreach (Uri place in places)
                if ((list = fetch(place)) is not null && IsList(ref list) && IsFrom(list, c, certificates.Values)) { lists[place] = list; break; } else list = null;
            if (list is null) missing.Add(c.GetNameInfo(X509NameType.SimpleName, false));
        }
        if (lists.Count == 0) return (signed, T("no se ha podido bajar ninguna lista de certificados anulados"));
        return (PdfPadesValidationDataWriter.Embed(document, signature, new PdfPadesValidationData
        {
            Certificates = [.. certificates.Values.Select(c => (ReadOnlyMemory<byte>)c.RawData)],
            CertificateRevocationLists = [.. lists.Values.Select(l => (ReadOnlyMemory<byte>)l)],
            ValidationTime = DateTimeOffset.Now
        }), missing.Count == 0 ? null : T($"falta la lista de anulados de {string.Join(", ", missing)}"));
    }

    /// <summary>Los certificados de la firma y los de quienes los emitieron, hasta la raíz.</summary>
    private static void Collect(SignedCms cms, Dictionary<string, X509Certificate2> found)
    {
        foreach (X509Certificate2 own in cms.Certificates)
        {
            found[own.Thumbprint] = own;
            using var chain = new X509Chain { ChainPolicy = { RevocationMode = X509RevocationMode.NoCheck, UrlRetrievalTimeout = TimeSpan.FromSeconds(8), VerificationFlags = X509VerificationFlags.AllFlags } };
            chain.ChainPolicy.ExtraStore.AddRange(cms.Certificates);
            chain.Build(own);
            foreach (X509ChainElement link in chain.ChainElements) found.TryAdd(link.Certificate.Thumbprint, X509CertificateLoader.LoadCertificate(link.Certificate.RawData));
        }
    }

    /// <summary>Dónde publica su emisor la lista de anulados. Solo las de http: las de LDAP son internas de cada organismo.</summary>
    private static IEnumerable<Uri> Places(X509Certificate2 certificate)
    {
        if (certificate.Extensions.FirstOrDefault(e => e.Oid?.Value == CrlPoints) is not { } extension) yield break;
        var found = new List<Uri>();
        try
        {
            var name = new Asn1Tag(TagClass.ContextSpecific, 0, true);
            AsnReader points = new AsnReader(extension.RawData, AsnEncodingRules.DER).ReadSequence();
            while (points.HasData)
            {
                AsnReader point = points.ReadSequence();
                if (!point.HasData || !point.PeekTag().HasSameClassAndValue(name)) continue;
                AsnReader which = point.ReadSequence(name);
                if (!which.HasData || !which.PeekTag().HasSameClassAndValue(name)) continue;
                AsnReader names = which.ReadSequence(name);
                while (names.HasData)
                {
                    Asn1Tag tag = names.PeekTag();
                    if (tag.TagClass == TagClass.ContextSpecific && tag.TagValue == 6 && Uri.TryCreate(names.ReadCharacterString(UniversalTagNumber.IA5String, tag), UriKind.Absolute, out Uri? place)) { if (place.Scheme is "http" or "https") found.Add(place); }
                    // Lo que no sea una dirección se salta siempre: si no, no se acabaría nunca.
                    else if (tag.TagClass != TagClass.ContextSpecific || tag.TagValue != 6) names.ReadEncodedValue();
                }
            }
        }
        catch (AsnContentException) { }
        foreach (Uri place in found) yield return place;
    }

    /// <summary>Que lo bajado sea una lista de verdad, y no una página de error. Algunos la dan en texto (PEM).</summary>
    private static bool IsList(ref byte[] data)
    {
        try
        {
            if (data.AsSpan().StartsWith("-----BEGIN"u8))
            {
                string text = System.Text.Encoding.ASCII.GetString(data);
                data = Convert.FromBase64String(text[PemEncoding.Find(text).Base64Data]);
            }
            var reader = new AsnReader(data, AsnEncodingRules.DER);
            AsnReader list = reader.ReadSequence();
            list.ReadSequence(); list.ReadSequence(); list.ReadBitString(out _);
            return !reader.HasData;
        }
        catch (Exception e) when (e is AsnContentException or ArgumentException or FormatException) { return false; }
    }

    /// <summary>Que la lista sea de quien emitió el certificado, esté firmada por él y siga en vigor: llega por http, y por el camino la puede cambiar cualquiera.</summary>
    private static bool IsFrom(byte[] data, X509Certificate2 certificate, IEnumerable<X509Certificate2> known)
    {
        try
        {
            AsnReader list = new AsnReader(data, AsnEncodingRules.DER).ReadSequence();
            ReadOnlyMemory<byte> body = list.PeekEncodedValue();
            AsnReader inside = list.ReadSequence();
            string how = list.ReadSequence().ReadObjectIdentifier();
            byte[] signature = list.ReadBitString(out _);
            if (inside.PeekTag() == Asn1Tag.Integer) inside.ReadInteger();
            inside.ReadSequence();
            if (!inside.ReadEncodedValue().Span.SequenceEqual(certificate.IssuerName.RawData)) return false;
            DateTimeOffset Time() => inside.PeekTag() == Asn1Tag.UtcTime ? inside.ReadUtcTime() : inside.ReadGeneralizedTime();
            if (Time() > DateTimeOffset.Now.AddDays(1)) return false;
            if (inside.HasData && (inside.PeekTag() == Asn1Tag.UtcTime || inside.PeekTag() == Asn1Tag.GeneralizedTime) && Time() < DateTimeOffset.Now.AddDays(-1)) return false;
            foreach (X509Certificate2 issuer in known.Where(k => k.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData)))
                if (Signed(issuer, how, body.Span, signature)) return true;
            return false;
        }
        catch (Exception e) when (e is AsnContentException or CryptographicException) { return false; }
    }

    private static bool Signed(X509Certificate2 issuer, string how, ReadOnlySpan<byte> body, byte[] signature)
    {
        HashAlgorithmName? hash = how switch
        {
            "1.2.840.113549.1.1.5" or "1.2.840.10045.4.1" => HashAlgorithmName.SHA1,
            "1.2.840.113549.1.1.11" or "1.2.840.10045.4.3.2" => HashAlgorithmName.SHA256,
            "1.2.840.113549.1.1.12" or "1.2.840.10045.4.3.3" => HashAlgorithmName.SHA384,
            "1.2.840.113549.1.1.13" or "1.2.840.10045.4.3.4" => HashAlgorithmName.SHA512, _ => null
        };
        using RSA? rsa = issuer.GetRSAPublicKey();
        if (rsa is not null && how == "1.2.840.113549.1.1.10")
        {
            foreach (HashAlgorithmName h in new[] { HashAlgorithmName.SHA256, HashAlgorithmName.SHA384, HashAlgorithmName.SHA512 })
                if (rsa.VerifyData(body, signature, h, RSASignaturePadding.Pss)) return true;
            return false;
        }
        if (hash is not { } one) return false;
        if (rsa is not null) return rsa.VerifyData(body, signature, one, RSASignaturePadding.Pkcs1);
        using ECDsa? curve = issuer.GetECDsaPublicKey();
        return curve is not null && curve.VerifyData(body, signature, one, DSASignatureFormat.Rfc3279DerSequence);
    }

    private static byte[]? Download(Uri place)
    {
        try
        {
            // El plazo es para todo: el del cliente solo cuenta hasta las cabeceras, y un servidor puede no acabar nunca.
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using HttpResponseMessage answer = Client.Send(new HttpRequestMessage(HttpMethod.Get, place), HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (!answer.IsSuccessStatusCode || answer.Content.Headers.ContentLength > MaxList) return null;
            using Stream body = answer.Content.ReadAsStream();
            using var copy = new MemoryStream();
            byte[] part = new byte[81920];
            for (int n; (n = body.ReadAsync(part, limit.Token).AsTask().GetAwaiter().GetResult()) > 0;) { copy.Write(part, 0, n); if (copy.Length > MaxList) return null; }
            return copy.ToArray();
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or InvalidOperationException) { return null; }
    }
}
