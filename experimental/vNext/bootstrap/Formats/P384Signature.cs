using System.Numerics;
using System.Security.Cryptography;

namespace Puck.Formats;

/// <summary>Imports uncompressed SEC1 P-384 keys and checks or normalizes IEEE P1363 signatures.</summary>
public static class P384Signature {
    public const string Scheme = "ecdsa-p384-sha384";
    public const int ScalarSize = 48, Size = 2 * ScalarSize, PublicKeySize = 1 + 2 * ScalarSize;

    // P-384 subgroup order n (RFC 5903 §3.2), distinct from the field prime.
    static readonly BigInteger Order = new(Convert.FromHexString(
        "FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFC7634D81F4372DDF581A0DB248B0A77AECEC196ACCC52973"),
        isUnsigned: true, isBigEndian: true);
    static readonly BigInteger HalfOrder = Order / 2;

    // Dummy r = s = 1 used before signing so unsigned structures pass format validation.
    public static byte[] Placeholder() {
        var bytes = new byte[Size];
        bytes[ScalarSize - 1] = bytes[^1] = 1;
        return bytes;
    }

    public static string PlaceholderHex => Convert.ToHexStringLower(Placeholder());

    static BigInteger Scalar(ReadOnlySpan<byte> bytes) => new(bytes, isUnsigned: true, isBigEndian: true);

    /// <summary>Replaces <c>s</c> with <c>n - s</c> when <c>s &gt; n / 2</c> (low-S form), preserving leading zeros. Call only when signing.</summary>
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
        Require.That(bytes.Length == Size, length, $"Expected a {Size}-byte P-384 signature, found {bytes.Length} {(bytes.Length == 1 ? "byte" : "bytes")}. Provide a raw IEEE P1363 signature.");
        var r = Scalar(bytes[..ScalarSize]);
        var s = Scalar(bytes[ScalarSize..]);
        Require.That(r > 0 && r < Order && s > 0 && s < Order, range, "P-384 signature scalars `r` and `s` must lie in `1..=(n - 1)`. Re-sign with a valid signature.");
        Require.That(s <= HalfOrder, high, "P-384 signature uses high-S form (`s > n / 2`). Fetch the canonical low-S signed bytes.");
    }

    /// <summary>Imports an uncompressed SEC1 point. The provider checks curve membership. Returns <see langword="null"/> on bad encoding or import failure.</summary>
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
        Require.That(key != null, "REL21", "Cannot import the P-384 key. Check provider support and the uncompressed SEC1 point (97 bytes starting with `0x04`).");
    }
}
