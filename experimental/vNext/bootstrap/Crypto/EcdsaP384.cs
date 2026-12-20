using System.Security.Cryptography;
using Puck.Formats;

namespace Puck.Crypto;

/// <summary>ECDSA P-384 with SHA-384 (FIPS 186-5) through .NET's platform provider.
/// Private files contain one 48-byte big-endian scalar. Public bytes follow spec/release.md.</summary>
public static class EcdsaP384 {
    const DSASignatureFormat Format = DSASignatureFormat.IeeeP1363FixedFieldConcatenation;

    public static byte[] NewSecretKey() {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        return key.ExportParameters(true).D!;
    }

    /// <summary>The public test root (spec/release.md, Vectors): its secret is SHA-384(tag("puck.test.root.ecdsa")).</summary>
    public static byte[] TestRoot { get; } = PublicKey(SHA384.HashData(Hash.Tag("puck.test.root.ecdsa")));

    public static byte[] PublicKey(ReadOnlySpan<byte> secret) {
        using var key = Import(secret);
        var q = key.ExportParameters(false).Q;
        return [0x04, .. q.X!, .. q.Y!];
    }

    public static byte[] Sign(ReadOnlySpan<byte> secret, ReadOnlySpan<byte> message) {
        using var key = Import(secret);
        var signature = key.SignData(message, HashAlgorithmName.SHA384, Format);
        P384Signature.Normalize(signature);
        return signature;
    }

    /// <summary>Checks encoding before invoking the provider. Use the input record's refusal family for §4 and §6.</summary>
    public static bool Verify(ReadOnlySpan<byte> point, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature, bool inputRecord = false) {
        if (inputRecord) {
            P384Signature.CheckInput(signature);
        } else {
            P384Signature.CheckRelease(signature);
        }
        using var key = P384Signature.OpenKey(point);
        return key != null && key.VerifyData(message, signature, HashAlgorithmName.SHA384, Format);
    }

    static ECDsa Import(ReadOnlySpan<byte> secret) {
        if (secret.Length != P384Signature.ScalarSize) {
            throw new ArgumentException("a P-384 secret is 48 bytes");
        }
        return ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP384, D = secret.ToArray() });
    }
}
