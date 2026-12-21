using System.Text;
using Puck.Formats;

namespace Puck.Crypto;

/// <summary>Signs and verifies release manifests, certificates, build associations, and node input records using ECDSA P-384.</summary>
public static class Signatures {
    public static string PublicKey(ReadOnlySpan<byte> secret) => Convert.ToHexStringLower(EcdsaP384.PublicKey(secret));
    public static Digest NodeId(ReadOnlySpan<byte> publicKey) => Digest.Of(publicKey);

    public static Certificate Sign(Certificate certificate, ReadOnlySpan<byte> rootSecret) {
        Check(certificate.Root == PublicKey(rootSecret), "Root signing key does not match the certificate root");
        return certificate with { Signature = SignText(certificate.SigningInput, rootSecret) };
    }

    public static Manifest Sign(Manifest manifest, Certificate signer, ReadOnlySpan<byte> secret) {
        Check(manifest.Signer == signer.Name && signer.Key == PublicKey(secret), "Manifest signer, certificate and signing key do not agree");
        return manifest with { Signature = SignText(manifest.SigningInput, secret) };
    }

    public static BuildAssociation Sign(BuildAssociation build, Certificate signer, ReadOnlySpan<byte> secret) {
        Check(build.Signer == signer.Name && signer.Key == PublicKey(secret), "Build association signer, certificate and signing key do not agree");
        return build with { Signature = SignText(build.SigningInput, secret) };
    }

    static string SignText(string text, ReadOnlySpan<byte> secret) =>
        Convert.ToHexStringLower(EcdsaP384.Sign(secret, Encoding.ASCII.GetBytes(text)));

    public static void Verify(Manifest manifest, Certificate signer, string root, ulong now) {
        Check(manifest.Signer == signer.Name, "Certificate digest differs from the manifest signer");
        Verify(signer, root, manifest.Channel, now);
        Signed("manifest", signer.Key, manifest.SigningInput, manifest.Signature);
    }

    public static void Verify(BuildAssociation build, Certificate signer, string root, ulong now) {
        Check(build.Signer == signer.Name, "Certificate digest differs from the build association signer");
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
        Require.That(verified, "REL14", $"Signature verification failed for {kind} under `{P384Signature.Scheme}` key `{key[..16]}...`. Fetch the {kind} again or verify the signing key.");
    }

    public static TaggedSignature SignRecord(ReadOnlySpan<byte> body, ReadOnlySpan<byte> secret) =>
        new(P384Signature.Scheme, EcdsaP384.Sign(secret, body));

    public static void VerifyRecord(ReadOnlySpan<byte> body, TaggedSignature signature, Digest signer, ReadOnlySpan<byte> publicKey) {
        Require.That(signature.Scheme == P384Signature.Scheme, "INP17", $"Record signature scheme must be `{P384Signature.Scheme}` (found `{signature.Scheme}`)");
        VerifyInput(body, signature.Bytes, signer, publicKey);
    }

    public static string Sign(Report report, ReadOnlySpan<byte> secret) => report.Text(EcdsaP384.Sign(secret, Encoding.ASCII.GetBytes(report.SigningInput())));

    public static void Verify(Report report, ReadOnlySpan<byte> signature, ReadOnlySpan<byte> publicKey) =>
        VerifyInput(Encoding.ASCII.GetBytes(report.SigningInput()), signature, report.Node, publicKey);

    static void VerifyInput(ReadOnlySpan<byte> body, ReadOnlySpan<byte> signature, Digest signer, ReadOnlySpan<byte> publicKey) =>
        Require.That(NodeId(publicKey) == signer && EcdsaP384.Verify(publicKey, body, signature, inputRecord: true),
            "INP18", "Record signer ID or signature does not match the supplied public key");

    static void Check(bool ok, string what) {
        if (!ok) {
            throw new ArgumentException(what);
        }
    }
}
