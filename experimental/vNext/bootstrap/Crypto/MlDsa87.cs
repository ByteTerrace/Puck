using System.Security.Cryptography;

namespace Puck.Crypto;

/// <summary>
/// ML-DSA-87 (FIPS 204, security category 5): every publishing machine's signing key (spec/release.md §2). It is .NET's
/// MLDsa (Windows CNG; OpenSSL 3.5 or later on Linux), so Puck writes no ML-DSA of its own. A secret is the 32-byte seed
/// of ML-DSA.KeyGen_internal (FIPS 204 Algorithm 6), from which the provider derives both keys. Signing is ML-DSA.Sign
/// (Algorithm 2), hedged with fresh randomness, the pure variant with an empty context unless one is given.
/// </summary>
public static class MlDsa87 {
    public const int SeedSize = 32;
    public const int PublicKeySize = 2592;
    public const int SignatureSize = 4627;
    public static MLDsaAlgorithm Algorithm => MLDsaAlgorithm.MLDsa87;

    public static byte[] NewSeed() => RandomNumberGenerator.GetBytes(SeedSize);

    public static byte[] PublicKey(ReadOnlySpan<byte> seed) {
        using var key = FromSeed(seed);
        return key.ExportMLDsaPublicKey();
    }

    /// <summary>The expanded secret key FIPS 204 encodes (4896 bytes), for checking key generation.</summary>
    public static byte[] SecretKey(ReadOnlySpan<byte> seed) {
        using var key = FromSeed(seed);
        return key.ExportMLDsaPrivateKey();
    }

    public static byte[] Sign(ReadOnlySpan<byte> seed, ReadOnlySpan<byte> message, ReadOnlySpan<byte> context = default) {
        using var key = FromSeed(seed);
        return SignWith(key, message, context);
    }

    public static byte[] SignWithSecretKey(ReadOnlySpan<byte> secretKey, ReadOnlySpan<byte> message, ReadOnlySpan<byte> context) {
        using var key = MLDsa.ImportMLDsaPrivateKey(Algorithm, secretKey);
        return SignWith(key, message, context);
    }

    /// <summary>ML-DSA.Verify (Algorithm 3): false for a key, signature or context of the wrong size, never an exception.</summary>
    public static bool Verify(ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature, ReadOnlySpan<byte> context = default) {
        if (publicKey.Length != PublicKeySize || signature.Length != SignatureSize || context.Length > 255) {
            return false;
        }
        using var key = MLDsa.ImportMLDsaPublicKey(Algorithm, publicKey);
        return key.VerifyData(message, signature, context);
    }

    static MLDsa FromSeed(ReadOnlySpan<byte> seed) =>
        seed.Length == SeedSize ? MLDsa.ImportMLDsaPrivateSeed(Algorithm, seed) : throw new ArgumentException($"an ML-DSA-87 seed is {SeedSize} bytes, not {seed.Length}");

    static byte[] SignWith(MLDsa key, ReadOnlySpan<byte> message, ReadOnlySpan<byte> context) {
        var signature = new byte[SignatureSize];
        key.SignData(message, signature, context);
        return signature;
    }
}
