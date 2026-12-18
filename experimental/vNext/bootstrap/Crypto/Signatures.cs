using System.Text;
using Puck.Formats;

namespace Puck.Crypto;

/// <summary>
/// The signed texts and records of spec/release.md, spec/channel.md §5 and spec/input.md. Every signature is a composite
/// valid only if both halves verify: the owner's root (<see cref="SlhDsa256sEcdsaP384"/>, its 192-byte secret) signs
/// certificates and the leases the owner holds; each publishing machine and node (<see cref="MlDsa87EcdsaP384"/>, its
/// 96-byte secret) signs manifests, build associations, leases, prepares and reports. Keys are written as hex in texts;
/// a key's name is the SHA-256 of its public key. Verification makes release.md §3 step 2's checks.
/// </summary>
public static class Signatures {
    /// <summary>The root's public key, as the certificate's root line and the stub hold it.</summary>
    public static string RootKey(ReadOnlySpan<byte> rootSecret) => Convert.ToHexStringLower(SlhDsa256sEcdsaP384.PublicKey(rootSecret));

    /// <summary>A signer's public key, as the certificate's key line holds it.</summary>
    public static string SignerKey(ReadOnlySpan<byte> secret) => Convert.ToHexStringLower(MlDsa87EcdsaP384.PublicKey(secret));

    public static Certificate Sign(Certificate certificate, ReadOnlySpan<byte> rootSecret) {
        Check(certificate.Root == RootKey(rootSecret), "the root secret's public key is not the certificate's root");
        return certificate with { Signature = Convert.ToHexStringLower(SlhDsa256sEcdsaP384.Sign(rootSecret, Ascii(certificate.SigningInput))) };
    }

    public static Manifest Sign(Manifest manifest, Certificate signer, ReadOnlySpan<byte> secret) {
        Check(manifest.Signer == signer.Name && signer.Key == SignerKey(secret), "the manifest's signer line must name this certificate, whose key is the secret's");
        return manifest with { Signature = Convert.ToHexStringLower(MlDsa87EcdsaP384.Sign(secret, Ascii(manifest.SigningInput))) };
    }

    public static BuildAssociation Sign(BuildAssociation build, Certificate signer, ReadOnlySpan<byte> secret) {
        Check(build.Signer == signer.Name && signer.Key == SignerKey(secret), "the build association's signer line must name this certificate, whose key is the secret's");
        return build with { Signature = Convert.ToHexStringLower(MlDsa87EcdsaP384.Sign(secret, Ascii(build.SigningInput))) };
    }

    /// <summary>spec/release.md §3 step 2: the certificate is allowed (REL11-REL13) and signed by the root, and the manifest
    /// is signed by the certificate's key (REL14). <paramref name="signer"/> is the certificate the manifest's signer line names.</summary>
    public static void Verify(Manifest manifest, Certificate signer, string root, ulong now) {
        Check(manifest.Signer == signer.Name, "pass the certificate the manifest's signer line names");
        Verify(signer, root, manifest.Channel, now);
        Signed("manifest", MlDsa87EcdsaP384.Verify(Convert.FromHexString(signer.Key), Ascii(manifest.SigningInput), Convert.FromHexString(manifest.Signature)), $"{Schemes.Signer} key {signer.Key[..16]}...");
    }

    /// <summary>spec/channel.md §5: a build association is accepted only from a certificate the root allows for its channel.</summary>
    public static void Verify(BuildAssociation build, Certificate signer, string root, ulong now) {
        Check(build.Signer == signer.Name, "pass the certificate the build association's signer line names");
        Verify(signer, root, build.Channel, now);
        Signed("build association", MlDsa87EcdsaP384.Verify(Convert.FromHexString(signer.Key), Ascii(build.SigningInput), Convert.FromHexString(build.Signature)), $"{Schemes.Signer} key {signer.Key[..16]}...");
    }

    public static void Verify(Certificate certificate, string root, string channel, ulong now) {
        certificate.Allows(root, channel, now);
        Signed("certificate", SlhDsa256sEcdsaP384.Verify(Convert.FromHexString(root), Ascii(certificate.SigningInput), Convert.FromHexString(certificate.Signature)), $"{Schemes.Root} root {root[..16]}...");
    }

    /// <summary>A key's name (spec/input.md §1): the SHA-256 of its public key, both halves; a node's public key is a product
    /// of that name, and the world's owner is its root's.</summary>
    public static Digest NodeId(ReadOnlySpan<byte> publicKey) => Digest.Of(publicKey);

    /// <summary>Signs a binary record's body (a lease, a prepare) with a node's key.</summary>
    public static TaggedSignature SignAsNode(ReadOnlySpan<byte> body, ReadOnlySpan<byte> secret) => new(Schemes.Signer, MlDsa87EcdsaP384.Sign(secret, body));

    /// <summary>Signs a binary record's body with the owner's root: a lease the owner holds or hands over.</summary>
    public static TaggedSignature SignAsRoot(ReadOnlySpan<byte> body, ReadOnlySpan<byte> rootSecret) => new(Schemes.Root, SlhDsa256sEcdsaP384.Sign(rootSecret, body));

    /// <summary>Checks the key's name and its signature over a lease or prepare body (spec/input.md §4, §6; INP18).</summary>
    public static void VerifyRecord(ReadOnlySpan<byte> body, TaggedSignature signature, Digest signer, ReadOnlySpan<byte> publicKey) =>
        InputSigned(Digest.Of(publicKey) != signer ? SignatureStatus.Invalid : signature.Scheme switch {
            Schemes.Signer => MlDsa87EcdsaP384.Verify(publicKey, body, signature.Bytes),
            Schemes.Root => SlhDsa256sEcdsaP384.Verify(publicKey, body, signature.Bytes),
            _ => SignatureStatus.Invalid,
        });

    /// <summary>A report with its node's signature over its signing input (spec/input.md §6).</summary>
    public static string Sign(Report report, ReadOnlySpan<byte> secret) => report.Text(MlDsa87EcdsaP384.Sign(secret, Ascii(report.SigningInput())));

    /// <summary>Checks the report under the public key its node line names.</summary>
    public static void Verify(Report report, ReadOnlySpan<byte> signature, ReadOnlySpan<byte> publicKey) =>
        InputSigned(Digest.Of(publicKey) != report.Node ? SignatureStatus.Invalid : MlDsa87EcdsaP384.Verify(publicKey, Ascii(report.SigningInput()), signature));

    static void InputSigned(SignatureStatus status) {
        Require.That(status != SignatureStatus.NonCanonical, "INP19", P384Signature.RefusalText);
        Require.That(status == SignatureStatus.Valid, "INP18", "the signature does not verify under the named key. Check the signer and fetch the record again");
    }

    static void Signed(string kind, SignatureStatus status, string key) {
        Require.That(status != SignatureStatus.NonCanonical, "REL19", P384Signature.RefusalText);
        Require.That(status == SignatureStatus.Valid, "REL14", $"the {kind}'s signature does not verify under the {key}; it was altered or signed by another key, so fetch it again");
    }

    static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

    static void Check(bool ok, string what) {
        if (!ok) {
            throw new ArgumentException(what);
        }
    }
}
