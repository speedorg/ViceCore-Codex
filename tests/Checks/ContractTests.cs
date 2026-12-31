using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CsCheck;
using Xunit;

namespace Vice.Checks;

public sealed class ContractTests
{
    [Fact]
    public void CityNumbersUseNetworkOrder()
    {
        var id = Guid.Parse("00112233-4455-6677-8899-aabbccddeeff");
        Assert.Equal("00112233445566778899aabbccddeeff", CityNumber.Bits(id).ToString("x32", CultureInfo.InvariantCulture));
        Gen.Guid.Sample(value =>
        {
            var bits = UInt128.Parse(value.ToString("N"), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            Assert.Equal(bits, CityNumber.Bits(value));
            Assert.Equal(value, CityNumber.Id(bits));
        }, iter: 1024, threads: 1);
    }

    sealed record Payload(int Id);

    [Fact]
    public void EnforcesDocumentKindAndCanonicalEncoding()
    {
        static string Public(ECDsa key) => Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        using var authority = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var pin = Signed.Public(Public(authority));
        using var foreign = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var otherCurve = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        foreach (var bad in new[] { Public(otherCurve), Public(authority) + " ", new string('X', 124), null })
            Assert.Throws<FormatException>(() => Signed.Public(bad));
        var text = Signed.Sign(authority, "news", new Payload(7));
        Payload Read(string token) => Signed.Read<Payload>(pin, "news", token);
        Assert.Equal(7, Read(text).Id);
        Assert.Throws<FormatException>(() => Signed.Read<Payload>(foreign, "news", text));
        Assert.Throws<FormatException>(() => Signed.Read<Payload>(pin, "pass", text));
        var changed = text[..^2] + (text[^2] == 'a' ? 'b' : 'a') + text[^1];
        foreach (var bad in new[] { text + "=", changed, "..", new string('X', 1_400_001), null })
            Assert.Throws<FormatException>(() => Read(bad!));

        string Raw(string json, string? header = null)
        {
            var bytes = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(json));
            var input = (header ?? text.Split('.')[0]) + "." + bytes;
            var signature = authority.SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256);
            return input + "." + Base64Url.EncodeToString(signature);
        }

        Assert.Throws<FormatException>(() => Read(Raw("""{"id":7,"id":8}""")));
        Assert.Throws<FormatException>(() => Read(Raw("""{"id":7,"x":1,"x":2}""")));
        Assert.Throws<FormatException>(() => Read(Raw("""{"Id":7}""")));
        var header = Base64Url.EncodeToString("""{"alg":"none","typ":"news"}"""u8);
        Assert.Throws<FormatException>(() => Read(Raw("""{"id":7}""", header)));
        Assert.Equal(7, Read(Raw("""{"id":7,"x":true}""")).Id);
    }
}
