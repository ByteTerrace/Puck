using System.Text;
using Puck.Formats;

namespace Puck.Crypto;

/// <summary>
/// The signed texts of spec/release.md and spec/channel.md §5: signing a certificate with a root, a manifest or a build
/// association with a signer, and the checks of spec/release.md §3 step 2. Keys are Ed25519 (&lt;see cref="Ed25519"/&gt;);
/// a public key is written as a &lt;see cref="Digest"/&gt; because both are 32 bytes in 64 lowercase hex. SHA-256, which names
/// every product, is the platform's (&lt;see cref="Digest.Of"/&gt;): FIPS 180-4 as Windows CNG and OpenSSL implement it, the
/// same function the spec names, so a second C# SHA-256 would be a second path to the same bytes for no gain. The
/// stub's own SHA-256 is written in the language (choice 12), where no platform library is assumed.
/// </summary>
public static class Signatures {
    public static Digest PublicKey(ReadOnlySpan<byte> secret) => new(Ed25519.PublicKey(secret));

    public static Certificate Sign(Certificate certificate, ReadOnlySpan<byte> rootSecret) {
        Check(certificate.Root == PublicKey(rootSecret), "the root secret's public key is not the certificate's root");
        return certificate with { Signature = Hex(Ed25519.Sign(rootSecret, Ascii(certificate.SigningInput))) };
    }

    public static Manifest Sign(Manifest manifest, Certificate signer, ReadOnlySpan<byte> secret) {
        Check(manifest.Signer == signer.Name && signer.Key == PublicKey(secret), "the manifest's signer line must name this certificate, whose key is the secret's");
        return manifest with { Signature = Hex(Ed25519.Sign(secret, Ascii(manifest.SigningInput))) };
    }

    public static BuildAssociation Sign(BuildAssociation build, Certificate signer, ReadOnlySpan<byte> secret) {
        Check(build.Signer == signer.Name && signer.Key == PublicKey(secret), "the build association's signer line must name this certificate, whose key is the secret's");
        return build with { Signature = Hex(Ed25519.Sign(secret, Ascii(build.SigningInput))) };
    }

    /// <summary>spec/release.md §3 step 2: the certificate is allowed (REL11-REL13) and signed by the root, and the manifest
    /// is signed by the certificate's key (REL14). &lt;paramref name="signer"/&gt; is the certificate the manifest's signer line names.</summary>
    public static void Verify(Manifest manifest, Certificate signer, Digest root, ulong now) {
        Check(manifest.Signer == signer.Name, "pass the certificate the manifest's signer line names");
        Verify(signer, root, manifest.Channel, now);
        Signed("manifest", manifest.SigningInput, manifest.Signature, signer.Key);
    }

    /// <summary>spec/channel.md §5: a build association is accepted only from a certificate the root allows for its channel.</summary>
    public static void Verify(BuildAssociation build, Certificate signer, Digest root, ulong now) {
        Check(build.Signer == signer.Name, "pass the certificate the build association's signer line names");
        Verify(signer, root, build.Channel, now);
        Signed("build association", build.SigningInput, build.Signature, signer.Key);
    }

    public static void Verify(Certificate certificate, Digest root, string channel, ulong now) {
        certificate.Allows(root, channel, now);
        Signed("certificate", certificate.SigningInput, certificate.Signature, root);
    }

    static void Signed(string kind, string signingInput, string signature, Digest key) =>
        Require.That(Ed25519.Verify(key.Bytes, Ascii(signingInput), Convert.FromHexString(signature)), "REL14",
            $"the {kind}'s signature does not verify under {key}; it was altered or signed by another key, so fetch it again");

    static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);
    static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);

    static void Check(bool ok, string what) {
        if (!ok) {
            throw new ArgumentException(what);
        }
    }
}
