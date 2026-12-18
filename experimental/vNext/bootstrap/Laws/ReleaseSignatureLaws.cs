using System.Security.Cryptography;
using System.Text;
using Puck.Crypto;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// The release vectors' signatures (spec/release.md §2-§3, spec/channel.md §5): the texts on disk verify under the test
/// keys (the SLH-DSA-SHA2-256s with ECDSA P-384 root, the ML-DSA-87 with ECDSA P-384 signer), and every signature refusal holds with real signatures.
/// </summary>
public static class ReleaseSignatureLaws {
    static string Read(string name) => File.ReadAllText(Path.Combine(Paths.Vectors, "release", name + ".txt"));

    [Law("release/signatures")]
    public static void OnDisk() {
        var cert = Certificate.Parse(Read("certificate"));
        Assert.Equal(Releases.Root, cert.Root, "the certificate's root is the test root");
        Assert.Equal(Signatures.SignerKey(Releases.SignerSecret), cert.Key, "the certificate's key is the test signer's");
        Signatures.Verify(cert, Releases.Root, "test", 1_800_000_000);
        foreach (var name in new[] { "manifest-1", "manifest-2" }) {
            Signatures.Verify(Manifest.Parse(Read(name)), cert, Releases.Root, 1_800_000_000);
        }
        Signatures.Verify(BuildAssociation.Parse(Read("build")), cert, Releases.Root, 1_800_000_000);
    }

    [Law("release/one-byte")]
    public static void OneByte() {
        // Keep canonical hex so verification, not parsing, decides.
        static string Changed(string name) {
            var text = Read(name).ToCharArray();
            text[^2] = text[^2] == '0' ? '1' : '0';
            return new string(text);
        }
        var cert = Certificate.Parse(Read("certificate"));
        const ulong now = 1_800_000_000;
        Assert.Refuses("REL14", () => Signatures.Verify(Certificate.Parse(Changed("certificate")), Releases.Root, "test", now), "certificate");
        foreach (var name in new[] { "manifest-1", "manifest-2" }) {
            Assert.Refuses("REL14", () => Signatures.Verify(Manifest.Parse(Changed(name)), cert, Releases.Root, now), name);
        }
        Assert.Refuses("REL14", () => Signatures.Verify(BuildAssociation.Parse(Changed("build")), cert, Releases.Root, now), "build");
    }

    [Law("release/refuse-signatures", Slow = true)]
    public static void Refusals() {
        var (m1, cert, root) = (Releases.First, Releases.Cert, Releases.Root);
        const ulong now = 1_800_000_000;
        Signatures.Verify(m1, cert, root, now);
        var altered = m1 with { Sequence = 7, Parent = Digest.Of([7]) };
        Assert.Refuses("REL14", () => Signatures.Verify(altered, cert, root, now), "a manifest altered after signing");
        var otherSeed = MlDsa87EcdsaP384.SecretKey(SHA256.HashData("another signer"u8), SHA384.HashData("another signer"u8));
        var swapped = cert with { Key = Signatures.SignerKey(otherSeed) };
        var forged = Signatures.Sign(m1 with { Signer = swapped.Name }, swapped, otherSeed);
        Assert.Refuses("REL14", () => Signatures.Verify(forged, swapped, root, now), "a certificate whose key was changed after the root signed it");
        Assert.Refuses("REL14", () => Signatures.Verify(m1 with { Signature = Releases.Second.Signature }, cert, root, now), "another manifest's signature");
        var otherRoot = SlhDsa256sEcdsaP384.SecretKey(new byte[32], new byte[32], Enumerable.Repeat((byte)1, 32).ToArray(), Enumerable.Repeat((byte)7, 48).ToArray());
        var selfRooted = Signatures.Sign(cert with { Root = Signatures.RootKey(otherRoot) }, otherRoot);
        Signatures.Verify(selfRooted, Signatures.RootKey(otherRoot), "test", now);
        Assert.Refuses("REL11", () => Signatures.Verify(m1 with { Signer = selfRooted.Name }, selfRooted, root, now), "a certificate signed by another root");
        Assert.Refuses("REL12", () => Signatures.Verify(m1 with { Channel = "deck" }, cert, root, now), "a channel the certificate does not list");
        Assert.Refuses("REL13", () => Signatures.Verify(m1, cert, root, cert.NotAfter + 1), "after the certificate's not-after");
        var build = Releases.Build;
        Signatures.Verify(build, cert, root, now);
        Assert.Refuses("REL14", () => Signatures.Verify(build with { Key = Digest.Of([1]) }, cert, root, now), "a build association whose build_key was replaced");
        var again = Signatures.Sign(m1, cert, Releases.SignerSecret);
        Assert.True(again.Signature != m1.Signature, "signing is hedged (FIPS 204 Algorithm 2 with fresh randomness): a second signature differs");
        Signatures.Verify(again, cert, root, now);
        Assert.Equal(Encoding.ASCII.GetBytes(m1.SigningInput).Length, m1.Text.IndexOf("signature ", StringComparison.Ordinal), "the signing input is every byte above the signature line");
        Assert.Refuses("REL18", () => Certificate.Parse(cert.Text.Replace($"root {Schemes.Root} ", "root ed25519 ")), "a root of a scheme v1 does not use");
    }
}
