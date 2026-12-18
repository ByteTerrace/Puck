using System.Formats.Asn1;
using System.Numerics;

namespace Puck.Formats;

/// <summary>RFC 3279 §2.2.3 in DER, with the low-S rule of spec/release.md for both composites.</summary>
public static class P384Signature {
    // P-384 subgroup order (RFC 5903 §3.2), distinct from the prime of the field.
    static readonly BigInteger Order = new(Convert.FromHexString(
        "FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFC7634D81F4372DDF581A0DB248B0A77AECEC196ACCC52973"),
        isUnsigned: true, isBigEndian: true);
    public const int ProviderMax = 104; // two INTEGERs of up to 49 bytes plus tags and lengths
    public const string RefusalText = "the ECDSA half must be one minimal DER P-384 signature with low S. Fetch the canonical signed bytes";

    public static bool IsCanonical(ReadOnlySpan<byte> der) =>
        Read(der, out _, out var s) && s <= Order / 2;

    /// <summary>Only for signing. Replacing a high s with n - s never lengthens the DER.</summary>
    public static int Normalize(Span<byte> der) {
        if (!Read(der, out var r, out var s)) {
            throw new ArgumentException("the signing provider returned an invalid P-384 signature");
        }
        if (s <= Order / 2) {
            return der.Length;
        }
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence()) {
            writer.WriteInteger(r);
            writer.WriteInteger(Order - s);
        }
        return writer.Encode(der);
    }

    static bool Read(ReadOnlySpan<byte> der, out BigInteger r, out BigInteger s) {
        r = s = default;
        if (der.Length is < 8 or > ProviderMax) {
            return false;
        }
        const AsnEncodingRules rules = AsnEncodingRules.DER;
        try {
            AsnDecoder.ReadSequence(der, rules, out int offset, out int length, out int used);
            var pair = der.Slice(offset, length);
            r = AsnDecoder.ReadInteger(pair, rules, out int first);
            s = AsnDecoder.ReadInteger(pair[first..], rules, out int second);
            return used == der.Length && first + second == length && r > 0 && r < Order && s > 0 && s < Order;
        } catch (AsnContentException) {
            return false;
        }
    }
}
