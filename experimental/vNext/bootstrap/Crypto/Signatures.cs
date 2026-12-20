using System.Text;
using Puck.Formats;

namespace Puck.Crypto;

/// <summary>Signs and verifies release manifests, certificates, build associations, and node input records using ECDSA P-384.</summary>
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
        Require.That(verified, "REL14", $"Signature verification failed for {kind} under {P384Signature.Scheme} key {key[..16]}... Fetch the {kind} again or verify the signing key.");
    }

    public static TaggedSignature SignRecord(ReadOnlySpan<byte> body, ReadOnlySpan<byte> secret) =>
        new(P384Signature.Scheme, EcdsaP384.Sign(secret, body));

    public static void VerifyRecord(ReadOnlySpan<byte> body, TaggedSignature signature, Digest signer, ReadOnlySpan<byte> publicKey) {
        Require.That(signature.Scheme == P384Signature.Scheme, "INP17", $"Record signature scheme must be '{P384Signature.Scheme}' (found '{signature.Scheme}').");
        VerifyInput(body, signature.Bytes, signer, publicKey);
    }

    public static string Sign(Report report, ReadOnlySpan<byte> secret) => report.Text(EcdsaP384.Sign(secret, Encoding.ASCII.GetBytes(report.SigningInput())));

    public static void Verify(Report report, ReadOnlySpan<byte> signature, ReadOnlySpan<byte> publicKey) =>
        VerifyInput(Encoding.ASCII.GetBytes(report.SigningInput()), signature, report.Node, publicKey);

    static void VerifyInput(ReadOnlySpan<byte> body, ReadOnlySpan<byte> signature, Digest signer, ReadOnlySpan<byte> publicKey) =>
        Require.That(NodeId(publicKey) == signer && EcdsaP384.Verify(publicKey, body, signature, inputRecord: true),
            "INP18", "Record signature failed verification against the declared signer key. Check the signer and fetch the record again.");

    static void Check(bool ok, string what) {
        if (!ok) {
            throw new ArgumentException(what);
        }
    }
}
