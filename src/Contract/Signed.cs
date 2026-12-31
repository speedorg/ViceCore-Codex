using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Vice;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1720",
    Justification = "Public API for signed documents. Signed describes a signature, not a numeric type.")]
public static class Signed
{
    const int MaxLength = 1_400_000;
    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };

    public static ECDsa Public(string? spki)
    {
        if (spki is not { Length: 124 }) throw new FormatException("bad-key");
        var key = ECDsa.Create();
        try
        {
            var bytes = Convert.FromBase64String(spki);
            key.ImportSubjectPublicKeyInfo(bytes, out var used);
            if (used != 91 || used != bytes.Length || !IsP256(key) ||
                Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()) != spki)
                throw new FormatException("bad-key");
            return key;
        }
        catch (Exception e) when (e is CryptographicException or ArgumentException or FormatException)
        {
            key.Dispose();
            throw new FormatException("bad-key", e);
        }
    }

    static bool IsP256(ECDsa key) =>
        key.ExportParameters(false).Curve.Oid.Value == ECCurve.NamedCurves.nistP256.Oid.Value;

    static string Header(string kind) =>
        Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(new { alg = "ES256", typ = kind }));

    public static string Sign<T>(ECDsa key, string kind, T data)
    {
        if (!IsP256(key)) throw new ArgumentException("bad-key");
        var body = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(data, Json));
        var input = Header(kind) + "." + body;
        var signature = key.SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var token = input + "." + Base64Url.EncodeToString(signature);
        return token.Length <= MaxLength ? token : throw new FormatException("too-large");
    }

    static byte[] Decode(ReadOnlySpan<char> part)
    {
        var bytes = Base64Url.DecodeFromChars(part);
        if (!part.SequenceEqual(Base64Url.EncodeToString(bytes))) throw new FormatException("broken-text");
        return bytes;
    }

    public static T Read<T>(ECDsa key, string kind, string token)
    {
        if (token is null || token.Length > MaxLength) throw new FormatException("broken-text");
        var header = Header(kind) + ".";
        var end = token.Length - 87; // ES256 has an 86-character unpadded signature.
        if (end <= header.Length || token[end] != '.' || !token.StartsWith(header, StringComparison.Ordinal))
            throw new FormatException("broken-text");
        try
        {
            var body = Decode(token.AsSpan(header.Length, end - header.Length));
            var signature = Decode(token.AsSpan(end + 1));
            if (!IsP256(key) || !key.VerifyData(Encoding.ASCII.GetBytes(token[..end]), signature,
                HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                throw new FormatException("wrong-key");
            using var doc = JsonDocument.Parse(body, new JsonDocumentOptions { AllowDuplicateProperties = false });
            return doc.Deserialize<T>(Json) ?? throw new FormatException("broken-text");
        }
        catch (Exception e) when (e is JsonException or CryptographicException or ArgumentException)
        {
            throw new FormatException("broken-text", e);
        }
    }
}
