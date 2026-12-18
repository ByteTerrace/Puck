using System.Numerics;
using System.Security.Cryptography;

namespace Puck.Formats;

/// <summary>SEC1 uncompressed points and IEEE P1363 signatures, spec/release.md.</summary>
public static class P384Signature {
    public const string Scheme = "ecdsa-p384-sha384";
    public const int ScalarSize = 48, Size = 2 * ScalarSize, PublicKeySize = 1 + 2 * ScalarSize;

    // P-384 subgroup order (RFC 5903 §3.2), distinct from the prime of the field.
    static readonly BigInteger Order = new(Convert.FromHexString(
        "FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFC7634D81F4372DDF581A0DB248B0A77AECEC196ACCC52973"),
        isUnsigned: true, isBigEndian: true);
    static readonly BigInteger HalfOrder = Order / 2;

    // r = s = 1 for an unsigned model that goes through the format reader before signing.
    public static byte[] Placeholder() {
        var bytes = new byte[Size];
        bytes[ScalarSize - 1] = bytes[^1] = 1;
        return bytes;
    }

    public static string PlaceholderHex => Convert.ToHexStringLower(Placeholder());

    static BigInteger Scalar(ReadOnlySpan<byte> bytes) => new(bytes, isUnsigned: true, isBigEndian: true);

    /// <summary>Only for signing. Keep leading zeros in the fixed-width field.</summary>
    public static void Normalize(Span<byte> signature) {
        var field = signature[ScalarSize..];
        var s = Scalar(field);
        if (s > HalfOrder) {
            var low = Order - s;
            int start = ScalarSize - low.GetByteCount(isUnsigned: true);
            field[..start].Clear();
            low.TryWriteBytes(field[start..], out _, isUnsigned: true, isBigEndian: true);
        }
    }

    public static void CheckRelease(ReadOnlySpan<byte> bytes) => Check(bytes, "REL03", "REL20", "REL19");
    public static void CheckInput(ReadOnlySpan<byte> bytes) => Check(bytes, "INP17", "INP20", "INP19");

    static void Check(ReadOnlySpan<byte> bytes, string length, string range, string high) {
        Require.That(bytes.Length == Size, length, "a P-384 signature must be 96 bytes");
        var r = Scalar(bytes[..ScalarSize]);
        var s = Scalar(bytes[ScalarSize..]);
        Require.That(r > 0 && r < Order && s > 0 && s < Order, range, "the P-384 signature needs r and s in [1, n - 1]");
        Require.That(s <= HalfOrder, high, "the P-384 signature has high S. Fetch the canonical signed bytes");
    }

    /// <summary>The provider checks curve membership on import. Only uncompressed SEC1 is a Puck key.</summary>
    public static ECDsa? OpenKey(ReadOnlySpan<byte> point) {
        if (point.Length != PublicKeySize || point[0] != 4) {
            return null;
        }
        try {
            return ECDsa.Create(new ECParameters {
                Curve = ECCurve.NamedCurves.nistP384,
                Q = new ECPoint { X = point.Slice(1, ScalarSize).ToArray(), Y = point[(1 + ScalarSize)..].ToArray() }
            });
        } catch (Exception e) when (e is CryptographicException or PlatformNotSupportedException) {
            // CNG also reports invalid coordinates as unsupported curve parameters.
            return null;
        }
    }

    public static void CheckPoint(ReadOnlySpan<byte> point) {
        using var key = OpenKey(point);
        Require.That(key != null, "REL21", "the key must be an uncompressed point on P-384");
    }
}
