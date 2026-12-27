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

    /// <summary>Añade las pruebas de la última firma. Devuelve el motivo si no se han podido reunir; entonces el documento no cambia.</summary>
    public static (byte[] Document, string? Problem) Embed(byte[] signed, Func<Uri, byte[]?>? fetch = null)
    {
        fetch ??= Download;
        PdfDocument document = TextEditService.OpenDocument(signed);
        if (PdfSignatureReader.Read(document).LastOrDefault(s => s.IsSigned) is not { } signature) return (signed, "no se ha encontrado la firma");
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
                if ((list = fetch(place)) is not null && IsList(ref list)) { lists[place] = list; break; } else list = null;
            if (list is null) missing.Add(c.GetNameInfo(X509NameType.SimpleName, false));
        }
        if (lists.Count == 0) return (signed, "no se ha podido bajar ninguna lista de certificados anulados");
        return (PdfPadesValidationDataWriter.Embed(document, signature, new PdfPadesValidationData
        {
            Certificates = [.. certificates.Values.Select(c => (ReadOnlyMemory<byte>)c.RawData)],
            CertificateRevocationLists = [.. lists.Values.Select(l => (ReadOnlyMemory<byte>)l)],
            ValidationTime = DateTimeOffset.Now
        }), missing.Count == 0 ? null : $"falta la lista de anulados de {string.Join(", ", missing)}");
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
                    else if (tag.TagValue != 6) names.ReadEncodedValue();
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

    private static byte[]? Download(Uri place)
    {
        try
        {
            using HttpResponseMessage answer = Client.Send(new HttpRequestMessage(HttpMethod.Get, place), HttpCompletionOption.ResponseHeadersRead);
            if (!answer.IsSuccessStatusCode || answer.Content.Headers.ContentLength > MaxList) return null;
            using Stream body = answer.Content.ReadAsStream();
            using var copy = new MemoryStream();
            byte[] part = new byte[81920];
            for (int n; (n = body.Read(part)) > 0;) { copy.Write(part, 0, n); if (copy.Length > MaxList) return null; }
            return copy.ToArray();
        }
        catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException or InvalidOperationException) { return null; }
    }
}
