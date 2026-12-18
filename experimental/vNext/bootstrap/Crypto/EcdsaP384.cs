using System.Security.Cryptography;
using Puck.Formats;

namespace Puck.Crypto;

/// <summary>
/// ECDSA over P-384 with SHA-384 (FIPS 186-5, ecdsa-with-SHA384): the traditional half of both composites. It is .NET's
/// ECDsa (Windows CNG; OpenSSL on Linux). Encodings are draft-ietf-lamps-pq-composite-sigs-15 §4's: the public key an
/// uncompressed X9.62 point (97 bytes), the private key an RFC 5915 ECPrivateKey with the curve's OID and no publicKey
/// field (64 bytes), a signature a low-S DER Ecdsa-Sig-Value (RFC 3279 §2.2.3, 8 to 103 bytes).
/// </summary>
public static class EcdsaP384 {
    public const int PublicKeySize = 97;
    public const int SecretKeySize = 64;
    public const int ScalarSize = 48;

    /// <summary>The ECPrivateKey of a scalar: SEQUENCE { 1, OCTET STRING d, [0] secp384r1 }.</summary>
    public static byte[] SecretKey(ReadOnlySpan<byte> scalar) {
        if (scalar.Length != ScalarSize) {
            throw new ArgumentException($"a P-384 scalar is {ScalarSize} bytes, not {scalar.Length}");
        }
        byte[] key = [0x30, 0x3e, 0x02, 0x01, 0x01, 0x04, 0x30, .. scalar, 0xa0, 0x07, 0x06, 0x05, 0x2b, 0x81, 0x04, 0x00, 0x22];
        using var _ = Import(key);  // refuses a scalar outside [1, n - 1]
        return key;
    }

    public static byte[] NewSecretKey() {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        return SecretKey(key.ExportParameters(true).D!);
    }

    public static byte[] PublicKey(ReadOnlySpan<byte> secretKey) {
        using var key = Import(secretKey);
        var q = key.ExportParameters(false).Q;
        return [0x04, .. q.X!, .. q.Y!];
    }

    public static byte[] Sign(ReadOnlySpan<byte> secretKey, ReadOnlySpan<byte> message) {
        using var key = Import(secretKey);
        var der = key.SignData(message, HashAlgorithmName.SHA384, DSASignatureFormat.Rfc3279DerSequence);
        return der[..P384Signature.Normalize(der)];
    }

    // The composite checks the DER and low S before either half.
    internal static bool Verify(ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature) {
        if (publicKey.Length != PublicKeySize || publicKey[0] != 0x04) {
            return false;
        }
        try {
            using var key = ECDsa.Create(new ECParameters {
                Curve = ECCurve.NamedCurves.nistP384,
                Q = new ECPoint { X = publicKey.Slice(1, ScalarSize).ToArray(), Y = publicKey.Slice(1 + ScalarSize, ScalarSize).ToArray() },
            });
            return key.VerifyData(message, signature, HashAlgorithmName.SHA384, DSASignatureFormat.Rfc3279DerSequence);
        } catch (CryptographicException) {
            return false;  // a point not on the curve, or a signature that is not DER
        }
    }

    static ECDsa Import(ReadOnlySpan<byte> secretKey) {
        if (secretKey.Length != SecretKeySize) {
            throw new ArgumentException($"a P-384 ECPrivateKey here is {SecretKeySize} bytes, not {secretKey.Length}");
        }
        var key = ECDsa.Create();
        key.ImportECPrivateKey(secretKey, out _);
        return key;
    }
}
