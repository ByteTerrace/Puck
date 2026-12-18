using System.Security.Cryptography;
using System.Text;
using Puck.Formats;

namespace Puck.Crypto;

public enum SignatureStatus { Invalid, NonCanonical, Valid }

/// <summary>
/// The signer and node key (spec/release.md §2, spec/input.md §1): draft-ietf-lamps-pq-composite-sigs-15's
/// id-MLDSA87-ECDSA-P384-SHA512, valid only if both its ML-DSA-87 (FIPS 204) and its ECDSA P-384 halves verify. It is
/// .NET's CompositeMLDsa (MLDsa87WithECDsaP384; [Experimental] SYSLIB5006 in .NET 11), which verifies the draft's own
/// test vector (spec/vectors/composite). Keys and signatures are the draft's §4 encodings: the secret is the ML-DSA seed
/// then the ECPrivateKey (96 bytes), the public key the ML-DSA key then the point (2,689 bytes), a signature the ML-DSA
/// signature (4,627 bytes) then the DER ECDSA one.
/// </summary>
#pragma warning disable SYSLIB5006
public static class MlDsa87EcdsaP384 {
    public const int PublicKeySize = 2592 + EcdsaP384.PublicKeySize;
    public const int SecretKeySize = 32 + EcdsaP384.SecretKeySize;
    public const int MlDsaSignatureSize = 4627;
    static CompositeMLDsaAlgorithm Algorithm => CompositeMLDsaAlgorithm.MLDsa87WithECDsaP384;

    public static bool IsSupported => CompositeMLDsa.IsAlgorithmSupported(Algorithm);

    /// <summary>The secret of an ML-DSA seed and a P-384 scalar.</summary>
    public static byte[] SecretKey(ReadOnlySpan<byte> mlDsaSeed, ReadOnlySpan<byte> scalar) =>
        mlDsaSeed.Length == 32 ? [.. mlDsaSeed, .. EcdsaP384.SecretKey(scalar)] : throw new ArgumentException("an ML-DSA seed is 32 bytes");

    public static byte[] NewSecretKey() => [.. RandomNumberGenerator.GetBytes(32), .. EcdsaP384.NewSecretKey()];

    public static byte[] PublicKey(ReadOnlySpan<byte> secretKey) {
        using var key = CompositeMLDsa.ImportCompositeMLDsaPrivateKey(Algorithm, secretKey);
        return key.ExportCompositeMLDsaPublicKey();
    }

    /// <summary>Composite-ML-DSA.Sign (§3.2), with an empty application context.</summary>
    public static byte[] Sign(ReadOnlySpan<byte> secretKey, ReadOnlySpan<byte> message) {
        using var key = CompositeMLDsa.ImportCompositeMLDsaPrivateKey(Algorithm, secretKey);
        var signature = new byte[MlDsaSignatureSize + P384Signature.ProviderMax];
        int length = key.SignData(message, signature, []);
        int der = P384Signature.Normalize(signature.AsSpan(MlDsaSignatureSize, length - MlDsaSignatureSize));
        return signature[..(MlDsaSignatureSize + der)];
    }

    /// <summary>Puck accepts only canonical encodings and the empty application context.</summary>
    public static SignatureStatus Verify(ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature, ReadOnlySpan<byte> context = default) {
        if (!Schemes.IsSignature(Schemes.Signer, signature)) {
            return SignatureStatus.NonCanonical;
        }
        if (publicKey.Length != PublicKeySize || !context.IsEmpty) {
            return SignatureStatus.Invalid;
        }
        try {
            using var key = CompositeMLDsa.ImportCompositeMLDsaPublicKey(Algorithm, publicKey);
            return key.VerifyData(message, signature, []) ? SignatureStatus.Valid : SignatureStatus.Invalid;
        } catch (CryptographicException) {
            return SignatureStatus.Invalid;
        }
    }
}
#pragma warning restore SYSLIB5006

/// <summary>
/// The owner's root key (spec/release.md §2): SLH-DSA-SHA2-256s (FIPS 205, hash-based) with ECDSA P-384, valid only if
/// both halves verify. No IETF composite pairs SLH-DSA with ECDSA, so this one applies draft-ietf-lamps-pq-composite-sigs-15's
/// construction (§2.2, §3.2, §3.3, §4) with Puck's own label: M' = Prefix ‖ Label ‖ len(ctx) ‖ ctx ‖ SHA-512(M); the
/// SLH-DSA half signs M' with Label as its FIPS 205 context (pure, hedged); the ECDSA half signs M' with SHA-384; the
/// signature is the SLH-DSA signature (29,792 bytes) then the DER ECDSA one. The secret is the SLH-DSA secret key then the
/// ECPrivateKey (192 bytes), the public key the SLH-DSA public key then the point (161 bytes).
/// </summary>
public static class SlhDsa256sEcdsaP384 {
    public const int PublicKeySize = SlhDsaSha2256s.PublicKeySize + EcdsaP384.PublicKeySize;
    public const int SecretKeySize = SlhDsaSha2256s.SecretKeySize + EcdsaP384.SecretKeySize;
    public const int SlhDsaSignatureSize = SlhDsaSha2256s.SignatureSize;
    public static ReadOnlySpan<byte> Prefix => "CompositeAlgorithmSignatures2025"u8;
    public const string Label = "PUCK-COMPSIG-SLHDSA256S-ECDSA-P384-SHA512";

    public static byte[] SecretKey(ReadOnlySpan<byte> skSeed, ReadOnlySpan<byte> skPrf, ReadOnlySpan<byte> pkSeed, ReadOnlySpan<byte> scalar) =>
        [.. SlhDsaSha2256s.KeyGen(skSeed, skPrf, pkSeed).Secret, .. EcdsaP384.SecretKey(scalar)];

    public static byte[] NewSecretKey() => [.. SlhDsaSha2256s.GenerateKey().Secret, .. EcdsaP384.NewSecretKey()];

    public static byte[] PublicKey(ReadOnlySpan<byte> secretKey) {
        Check(secretKey);
        return [.. secretKey[(SlhDsaSha2256s.SecretKeySize - SlhDsaSha2256s.PublicKeySize)..SlhDsaSha2256s.SecretKeySize], .. EcdsaP384.PublicKey(secretKey[SlhDsaSha2256s.SecretKeySize..])];
    }

    /// <summary>M' = Prefix ‖ Label ‖ len(ctx) ‖ ctx ‖ SHA-512(M) (draft §2.2).</summary>
    public static byte[] Representative(ReadOnlySpan<byte> message, ReadOnlySpan<byte> context) =>
        context.Length <= 255 ? [.. Prefix, .. Encoding.ASCII.GetBytes(Label), (byte)context.Length, .. context, .. SHA512.HashData(message)] : throw new ArgumentException("a context is at most 255 bytes");

    public static byte[] Sign(ReadOnlySpan<byte> secretKey, ReadOnlySpan<byte> message) {
        Check(secretKey);
        var m = Representative(message, []);
        var slh = SlhDsaSha2256s.Sign(secretKey[..SlhDsaSha2256s.SecretKeySize], m, Encoding.ASCII.GetBytes(Label), RandomNumberGenerator.GetBytes(SlhDsaSha2256s.SeedSize));
        return [.. slh, .. EcdsaP384.Sign(secretKey[SlhDsaSha2256s.SecretKeySize..], m)];
    }

    public static SignatureStatus Verify(ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature, ReadOnlySpan<byte> context = default) {
        if (!Schemes.IsSignature(Schemes.Root, signature)) {
            return SignatureStatus.NonCanonical;
        }
        if (publicKey.Length != PublicKeySize || !context.IsEmpty) {
            return SignatureStatus.Invalid;
        }
        var m = Representative(message, []);
        return EcdsaP384.Verify(publicKey[SlhDsaSha2256s.PublicKeySize..], m, signature[SlhDsaSignatureSize..])
            && SlhDsaSha2256s.Verify(publicKey[..SlhDsaSha2256s.PublicKeySize], m, Encoding.ASCII.GetBytes(Label), signature[..SlhDsaSignatureSize])
            ? SignatureStatus.Valid : SignatureStatus.Invalid;
    }

    static void Check(ReadOnlySpan<byte> secretKey) {
        if (secretKey.Length != SecretKeySize) {
            throw new ArgumentException($"a root secret is {SecretKeySize} bytes, not {secretKey.Length}");
        }
    }
}
