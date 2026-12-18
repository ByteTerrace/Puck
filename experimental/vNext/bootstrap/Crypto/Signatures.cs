using System.Text;
using Puck.Formats;

namespace Puck.Crypto;

/// <summary>spec/release.md §2–§3, spec/channel.md §5 and spec/input.md §4 and §6.
/// All roles use the same signature format. Each record determines which key must verify it.</summary>
public static class Signatures {
    public static string PublicKey(ReadOnlySpan<byte> secret) => Convert.ToHexStringLower(EcdsaP384.PublicKey(secret));
    public static Digest NodeId(ReadOnlySpan<byte> publicKey) => Digest.Of(publicKey);

    public static Certificate Sign(Certificate certificate, ReadOnlySpan<byte> rootSecret) {
        Check(certificate.Root == PublicKey(rootSecret), "the root secret's public key is not the certificate's root");
        return certificate with { Signature = SignText(certificate.SigningInput, rootSecret) };
    }

    public static Manifest Sign(Manifest manifest, Certificate signer, ReadOnlySpan<byte> secret) {
        Check(manifest.Signer == signer.Name && signer.Key == PublicKey(secret), "the manifest must name this signing key's certificate");
        return manifest with { Signature = SignText(manifest.SigningInput, secret) };
    }

    public static BuildAssociation Sign(BuildAssociation build, Certificate signer, ReadOnlySpan<byte> secret) {
        Check(build.Signer == signer.Name && signer.Key == PublicKey(secret), "the build must name this signing key's certificate");
        return build with { Signature = SignText(build.SigningInput, secret) };
    }

    static string SignText(string text, ReadOnlySpan<byte> secret) =>
        Convert.ToHexStringLower(EcdsaP384.Sign(secret, Encoding.ASCII.GetBytes(text)));

    public static void Verify(Manifest manifest, Certificate signer, string root, ulong now) {
        Check(manifest.Signer == signer.Name, "pass the certificate the manifest's signer line names");
        Verify(signer, root, manifest.Channel, now);
        Signed("manifest", signer.Key, manifest.SigningInput, manifest.Signature);
    }

    public static void Verify(BuildAssociation build, Certificate signer, string root, ulong now) {
        Check(build.Signer == signer.Name, "pass the certificate the build association's signer line names");
        Verify(signer, root, build.Channel, now);
        Signed("build association", signer.Key, build.SigningInput, build.Signature);
    }

    public static void Verify(Certificate certificate, string root, string channel, ulong now) {
        certificate.Allows(root, channel, now);
        P384Signature.CheckPoint(Convert.FromHexString(certificate.Key));
        Signed("certificate", root, certificate.SigningInput, certificate.Signature);
    }

    static void Signed(string kind, string key, string text, string signature) {
        var verified = EcdsaP384.Verify(Convert.FromHexString(key), Encoding.ASCII.GetBytes(text), Convert.FromHexString(signature));
        Require.That(verified, "REL14", $"the {kind}'s signature does not verify under the {P384Signature.Scheme} key {key[..16]}...; it was altered or signed by another key, so fetch it again");
    }

    public static TaggedSignature SignRecord(ReadOnlySpan<byte> body, ReadOnlySpan<byte> secret) =>
        new(P384Signature.Scheme, EcdsaP384.Sign(secret, body));

    public static void VerifyRecord(ReadOnlySpan<byte> body, TaggedSignature signature, Digest signer, ReadOnlySpan<byte> publicKey) {
        Require.That(signature.Scheme == P384Signature.Scheme, "INP17", $"the record's signature must be {P384Signature.Scheme} with 96 bytes");
        VerifyInput(body, signature.Bytes, signer, publicKey);
    }

    public static string Sign(Report report, ReadOnlySpan<byte> secret) => report.Text(EcdsaP384.Sign(secret, Encoding.ASCII.GetBytes(report.SigningInput())));

    public static void Verify(Report report, ReadOnlySpan<byte> signature, ReadOnlySpan<byte> publicKey) =>
        VerifyInput(Encoding.ASCII.GetBytes(report.SigningInput()), signature, report.Node, publicKey);

    static void VerifyInput(ReadOnlySpan<byte> body, ReadOnlySpan<byte> signature, Digest signer, ReadOnlySpan<byte> publicKey) =>
        Require.That(NodeId(publicKey) == signer && EcdsaP384.Verify(publicKey, body, signature, inputRecord: true),
            "INP18", "the signature does not verify under the named key. Check the signer and fetch the record again");

    static void Check(bool ok, string what) {
        if (!ok) {
            throw new ArgumentException(what);
        }
    }
}
