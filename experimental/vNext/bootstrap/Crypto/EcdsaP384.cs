using System.Security.Cryptography;
using Puck.Formats;

namespace Puck.Crypto;

/// <summary>
/// Implements ECDSA P-384 with SHA-384 (FIPS 186-5) using .NET's platform cryptographic provider.
/// </summary>
/// <remarks>Private keys are 48-byte big-endian scalars; public keys use uncompressed SEC1 encoding (97 bytes).</remarks>
public static class EcdsaP384 {
    const DSASignatureFormat Format = DSASignatureFormat.IeeeP1363FixedFieldConcatenation;

    public static byte[] NewSecretKey() {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        return key.ExportParameters(true).D!;
    }

    /// <summary>Gets the public test root key derived from <c>SHA-384(tag("puck.test.root.ecdsa"))</c>.</summary>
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

    /// <summary>Validates signature encoding before calling the provider, using <c>INP*</c> codes when <paramref name="inputRecord"/> is <see langword="true"/>.</summary>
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
            throw new ArgumentException("Expected a 48-byte P-384 private key");
        }
        return ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP384, D = secret.ToArray() });
    }
}
