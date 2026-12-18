using System.Security.Cryptography;
using System.Text;
using Puck.Formats;

namespace Puck.Crypto;

/// <summary>
/// The signed texts of spec/release.md and spec/channel.md §5. The owner's root, an SLH-DSA-SHA2-128s key (its 64-byte
/// secret key, <see cref="SlhDsaSha2128s"/>), signs certificates; each publishing machine's ML-DSA-87 key (its 32-byte
/// seed, <see cref="MlDsa87"/>) signs manifests and build associations. Both sign the pure variant with an empty
/// context, hedged with fresh randomness. Verification makes release.md §3 step 2's checks. SHA-256, which names every
/// product, is the platform's (<see cref="Digest.Of"/>): FIPS 180-4 as Windows CNG and OpenSSL implement it.
/// </summary>
public static class Signatures {
    /// <summary>The root's public key, PK.seed ‖ PK.root: the last 32 bytes of its secret key (FIPS 205 Algorithm 18).</summary>
    public static Digest RootKey(ReadOnlySpan<byte> rootSecret) =>
        rootSecret.Length == SlhDsaSha2128s.SecretKeySize ? new Digest(rootSecret[(SlhDsaSha2128s.SecretKeySize - SlhDsaSha2128s.PublicKeySize)..]) : throw new ArgumentException($"a root secret is {SlhDsaSha2128s.SecretKeySize} bytes, not {rootSecret.Length}");

    /// <summary>A signer's public key, as the certificate's key line holds it.</summary>
    public static string SignerKey(ReadOnlySpan<byte> seed) => Convert.ToHexStringLower(MlDsa87.PublicKey(seed));

    public static Certificate Sign(Certificate certificate, ReadOnlySpan<byte> rootSecret) {
        Check(certificate.Root == RootKey(rootSecret), "the root secret's public key is not the certificate's root");
        var signature = SlhDsaSha2128s.Sign(rootSecret, Ascii(certificate.SigningInput), [], RandomNumberGenerator.GetBytes(SlhDsaSha2128s.SeedSize));
        return certificate with { Signature = Convert.ToHexStringLower(signature) };
    }

    public static Manifest Sign(Manifest manifest, Certificate signer, ReadOnlySpan<byte> seed) {
        Check(manifest.Signer == signer.Name && signer.Key == SignerKey(seed), "the manifest's signer line must name this certificate, whose key is the seed's");
        return manifest with { Signature = Convert.ToHexStringLower(MlDsa87.Sign(seed, Ascii(manifest.SigningInput))) };
    }

    public static BuildAssociation Sign(BuildAssociation build, Certificate signer, ReadOnlySpan<byte> seed) {
        Check(build.Signer == signer.Name && signer.Key == SignerKey(seed), "the build association's signer line must name this certificate, whose key is the seed's");
        return build with { Signature = Convert.ToHexStringLower(MlDsa87.Sign(seed, Ascii(build.SigningInput))) };
    }

    /// <summary>spec/release.md §3 step 2: the certificate is allowed (REL11-REL13) and signed by the root, and the manifest
    /// is signed by the certificate's key (REL14). <paramref name="signer"/> is the certificate the manifest's signer line names.</summary>
    public static void Verify(Manifest manifest, Certificate signer, Digest root, ulong now) {
        Check(manifest.Signer == signer.Name, "pass the certificate the manifest's signer line names");
        Verify(signer, root, manifest.Channel, now);
        Signed("manifest", MlDsa87.Verify(Convert.FromHexString(signer.Key), Ascii(manifest.SigningInput), Convert.FromHexString(manifest.Signature)), $"{Schemes.Signer} key {signer.Key[..16]}...");
    }

    /// <summary>spec/channel.md §5: a build association is accepted only from a certificate the root allows for its channel.</summary>
    public static void Verify(BuildAssociation build, Certificate signer, Digest root, ulong now) {
        Check(build.Signer == signer.Name, "pass the certificate the build association's signer line names");
        Verify(signer, root, build.Channel, now);
        Signed("build association", MlDsa87.Verify(Convert.FromHexString(signer.Key), Ascii(build.SigningInput), Convert.FromHexString(build.Signature)), $"{Schemes.Signer} key {signer.Key[..16]}...");
    }

    public static void Verify(Certificate certificate, Digest root, string channel, ulong now) {
        certificate.Allows(root, channel, now);
        Signed("certificate", SlhDsaSha2128s.Verify(root.Bytes, Ascii(certificate.SigningInput), [], Convert.FromHexString(certificate.Signature)), $"{Schemes.Root} root {root}");
    }

    /// <summary>A node's name (spec/input.md §1): the SHA-256 of its ML-DSA-87 public key, which is a product of that name.</summary>
    public static Digest NodeId(ReadOnlySpan<byte> publicKey) => Digest.Of(publicKey);

    /// <summary>Signs a binary record's body (a lease, a prepare) with a node's ML-DSA-87 seed.</summary>
    public static TaggedSignature SignAsNode(ReadOnlySpan<byte> body, ReadOnlySpan<byte> seed) => new(Schemes.Signer, MlDsa87.Sign(seed, body));

    /// <summary>Signs a binary record's body with the owner's root: a lease the owner holds or hands over.</summary>
    public static TaggedSignature SignAsRoot(ReadOnlySpan<byte> body, ReadOnlySpan<byte> rootSecret) =>
        new(Schemes.Root, SlhDsaSha2128s.Sign(rootSecret, body, [], RandomNumberGenerator.GetBytes(SlhDsaSha2128s.SeedSize)));

    /// <summary>Checks the key's node id and signature over a lease or prepare body (spec/input.md §4, §6).</summary>
    public static void VerifyRecord(ReadOnlySpan<byte> body, TaggedSignature signature, Digest signer, ReadOnlySpan<byte> publicKey) =>
        InputSigned(Digest.Of(publicKey) == signer && signature.Scheme switch {
            Schemes.Signer => MlDsa87.Verify(publicKey, body, signature.Bytes),
            Schemes.Root => SlhDsaSha2128s.Verify(publicKey, body, [], signature.Bytes),
            _ => false,
        });

    /// <summary>A report with its node's ML-DSA-87 signature over its signing input (spec/input.md §6).</summary>
    public static string Sign(Report report, ReadOnlySpan<byte> seed) => report.Text(MlDsa87.Sign(seed, Ascii(report.SigningInput())));

    /// <summary>Checks the report under the public key its node line names.</summary>
    public static void Verify(Report report, ReadOnlySpan<byte> signature, ReadOnlySpan<byte> publicKey) =>
        InputSigned(Digest.Of(publicKey) == report.Node && MlDsa87.Verify(publicKey, Ascii(report.SigningInput()), signature));

    static void InputSigned(bool verified) =>
        Require.That(verified, "INP18", "the signature does not verify under the named key. Check the signer and fetch the record again");

    static void Signed(string kind, bool verified, string key) =>
        Require.That(verified, "REL14", $"the {kind}'s signature does not verify under the {key}; it was altered or signed by another key, so fetch it again");

    static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

    static void Check(bool ok, string what) {
        if (!ok) {
            throw new ArgumentException(what);
        }
    }
}
