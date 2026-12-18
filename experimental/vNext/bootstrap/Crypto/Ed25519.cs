using System.Numerics;
using System.Security.Cryptography;

namespace Puck.Crypto;

/// <summary>
/// Ed25519 (RFC 8032 §5.1, PureEdDSA): the public key (§5.1.5), signing (§5.1.6) and verification (§5.1.7), written
/// from the RFC's own illustration (§6): its field, constants, extended coordinates, point encoding and checks, with
/// <see cref="BigInteger"/> for the field and the group order and the platform's SHA-512 (FIPS 180-4) for H.
/// Verification refuses a non-canonical A or R (y not below p, or x = 0 with the sign bit set) and S ≥ L, then checks
/// the cofactorless equation [S]B = R + [k]A, as §6 does and §5.1.7 allows; the stub's Ed25519 makes the same checks,
/// so the publisher and every node agree on every signature. Not constant-time: the publisher signs on its owner's
/// machine, where no other party can time it, and verification handles only public data.
/// </summary>
public static class Ed25519 {
    public const int SecretSize = 32;
    public const int PublicSize = 32;
    public const int SignatureSize = 64;

    static readonly BigInteger P = (BigInteger.One << 255) - 19;
    static readonly BigInteger L = (BigInteger.One << 252) + BigInteger.Parse("27742317777372353535851937790883648493", System.Globalization.CultureInfo.InvariantCulture);
    static readonly BigInteger D = Mod(-121665 * Inverse(121666));
    static readonly BigInteger SqrtMinusOne = BigInteger.ModPow(2, (P - 1) / 4, P);
    static readonly Point Base = MakeBase();

    /// <summary>A point in extended coordinates: x = X/Z, y = Y/Z, xy = T/Z.</summary>
    readonly record struct Point(BigInteger X, BigInteger Y, BigInteger Z, BigInteger T);

    public static byte[] PublicKey(ReadOnlySpan<byte> secret) => Encode(Multiply(Expand(secret).A, Base));

    public static byte[] Sign(ReadOnlySpan<byte> secret, ReadOnlySpan<byte> message) {
        var (a, prefix) = Expand(secret);
        var publicKey = Encode(Multiply(a, Base));
        var r = HashModL(prefix, [], message);
        var encodedR = Encode(Multiply(r, Base));
        var k = HashModL(encodedR, publicKey, message);
        var s = (r + k * a) % L;
        var signature = new byte[SignatureSize];
        encodedR.CopyTo(signature, 0);
        Little(s).CopyTo(signature, 32);
        return signature;
    }

    public static bool Verify(ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature) {
        if (publicKey.Length != PublicSize || signature.Length != SignatureSize) {
            return false;
        }
        if (Decode(publicKey) is not { } a || Decode(signature[..32]) is not { } r) {
            return false;
        }
        var s = Number(signature[32..]);
        if (s >= L) {
            return false;
        }
        var k = HashModL(signature[..32], publicKey, message);
        return Same(Multiply(s, Base), Add(r, Multiply(k, a)));
    }

    /// <summary>§5.1.5: H(secret) gives the clamped scalar a and the prefix that seeds r.</summary>
    static (BigInteger A, byte[] Prefix) Expand(ReadOnlySpan<byte> secret) {
        if (secret.Length != SecretSize) {
            throw new ArgumentException($"an Ed25519 secret is {SecretSize} bytes, not {secret.Length}");
        }
        var h = SHA512.HashData(secret);
        var a = Number(h.AsSpan(0, 32));
        a &= (BigInteger.One << 254) - 8;
        a |= BigInteger.One << 254;
        return (a, h[32..]);
    }

    static BigInteger HashModL(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, ReadOnlySpan<byte> c) {
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        h.AppendData(a);
        h.AppendData(b);
        h.AppendData(c);
        return Number(h.GetHashAndReset()) % L;
    }

    static Point Add(Point p, Point q) {
        var a = Mod((p.Y - p.X) * (q.Y - q.X));
        var b = Mod((p.Y + p.X) * (q.Y + q.X));
        var c = Mod(2 * p.T * q.T * D);
        var d = Mod(2 * p.Z * q.Z);
        var (e, f, g, h) = (b - a, d - c, d + c, b + a);
        return new Point(Mod(e * f), Mod(g * h), Mod(f * g), Mod(e * h));
    }

    static Point Multiply(BigInteger s, Point p) {
        var q = new Point(0, 1, 1, 0);
        while (s > 0) {
            if (!s.IsEven) {
                q = Add(q, p);
            }
            p = Add(p, p);
            s >>= 1;
        }
        return q;
    }

    static bool Same(Point p, Point q) => Mod(p.X * q.Z - q.X * p.Z).IsZero && Mod(p.Y * q.Z - q.Y * p.Z).IsZero;

    /// <summary>The x with the given sign for y, or none: y not below p, x = 0 with the sign set, or no square root.</summary>
    static BigInteger? RecoverX(BigInteger y, bool sign) {
        if (y >= P) {
            return null;
        }
        var x2 = Mod((y * y - 1) * Inverse(D * y * y + 1));
        if (x2.IsZero) {
            return sign ? null : BigInteger.Zero;
        }
        var x = BigInteger.ModPow(x2, (P + 3) / 8, P);
        if (!Mod(x * x - x2).IsZero) {
            x = Mod(x * SqrtMinusOne);
        }
        if (!Mod(x * x - x2).IsZero) {
            return null;
        }
        return x.IsEven == sign ? P - x : x;
    }

    static Point MakeBase() {
        var y = Mod(4 * Inverse(5));
        var x = RecoverX(y, false)!.Value;
        return new Point(x, y, 1, Mod(x * y));
    }

    static byte[] Encode(Point p) {
        var zInverse = Inverse(p.Z);
        var x = Mod(p.X * zInverse);
        var y = Mod(p.Y * zInverse);
        return Little(x.IsEven ? y : y | (BigInteger.One << 255));
    }

    static Point? Decode(ReadOnlySpan<byte> bytes) {
        var y = Number(bytes);
        var sign = !(y >> 255).IsZero;
        y &= (BigInteger.One << 255) - 1;
        return RecoverX(y, sign) is { } x ? new Point(x, y, 1, Mod(x * y)) : null;
    }

    static BigInteger Mod(BigInteger v) {
        var m = v % P;
        return m.Sign < 0 ? m + P : m;
    }

    static BigInteger Inverse(BigInteger v) => BigInteger.ModPow(Mod(v), P - 2, P);

    static BigInteger Number(ReadOnlySpan<byte> little) => new(little, isUnsigned: true, isBigEndian: false);

    static byte[] Little(BigInteger v) {
        var bytes = new byte[32];
        Require(v.TryWriteBytes(bytes, out _, isUnsigned: true, isBigEndian: false));
        return bytes;
    }

    static void Require(bool ok) {
        if (!ok) {
            throw new InvalidOperationException("an Ed25519 field element or scalar did not fit in 32 bytes");
        }
    }
}
