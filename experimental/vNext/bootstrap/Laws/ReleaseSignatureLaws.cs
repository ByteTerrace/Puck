using System.Text;
using Puck.Crypto;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// The release vectors' signatures (spec/release.md §2-§3, spec/channel.md §5): the texts on disk verify under the test
/// keys, and every signature refusal holds with real signatures.
/// </summary>
public static class ReleaseSignatureLaws {
    static string Read(string name) => File.ReadAllText(Path.Combine(Paths.Vectors, "release", name + ".txt"));

    [Law("release/signatures")]
    public static void OnDisk() {
        var cert = Certificate.Parse(Read("certificate"));
        Assert.Equal(Releases.Root, cert.Root, "the certificate's root is the test root");
        Signatures.Verify(cert, Releases.Root, "test", 1_800_000_000);
        foreach (var name in new[] { "manifest-1", "manifest-2" }) {
            Signatures.Verify(Manifest.Parse(Read(name)), cert, Releases.Root, 1_800_000_000);
        }
        Signatures.Verify(BuildAssociation.Parse(Read("build")), cert, Releases.Root, 1_800_000_000);
    }

    [Law("release/refuse-signatures")]
    public static void Refusals() {
        var (m1, cert, root) = (Releases.First, Releases.Cert, Releases.Root);
        const ulong now = 1_800_000_000;
        Signatures.Verify(m1, cert, root, now);
        var altered = m1 with { Sequence = 7, Parent = Digest.Of([7]) };
        Assert.Refuses("REL14", () => Signatures.Verify(altered, cert, root, now), "a manifest altered after signing");
        var otherSecret = Enumerable.Repeat((byte)0x55, 32).ToArray();
        var otherCert = cert with { Key = Signatures.PublicKey(otherSecret) };
        var forged = Signatures.Sign(m1 with { Signer = otherCert.Name }, otherCert, otherSecret);
        Assert.Refuses("REL14", () => Signatures.Verify(forged, otherCert, root, now), "a certificate whose key was changed after the root signed it");
        var stolen = m1 with { Signature = Releases.Second.Signature };
        Assert.Refuses("REL14", () => Signatures.Verify(stolen, cert, root, now), "another manifest's signature");
        var selfRooted = Signatures.Sign(cert with { Root = Signatures.PublicKey(otherSecret) }, otherSecret);
        Assert.Refuses("REL11", () => Signatures.Verify(m1 with { Signer = selfRooted.Name }, selfRooted, root, now), "a certificate signed by another root");
        Assert.Refuses("REL12", () => Signatures.Verify(m1 with { Channel = "deck" }, cert, root, now), "a channel the certificate does not list");
        Assert.Refuses("REL13", () => Signatures.Verify(m1, cert, root, cert.NotAfter + 1), "after the certificate's not-after");
        var build = Releases.Build;
        Signatures.Verify(build, cert, root, now);
        Assert.Refuses("REL14", () => Signatures.Verify(build with { Key = Digest.Of([1]) }, cert, root, now), "a build association whose build_key was replaced");
        Assert.Equal(m1.Signature, Signatures.Sign(m1, cert, Releases.SignerSecret).Signature, "signing is deterministic (RFC 8032 §5.1.6)");
        Assert.Equal(Encoding.ASCII.GetBytes(m1.SigningInput).Length, m1.Text.IndexOf("signature ", StringComparison.Ordinal), "the signing input is every byte above the signature line");
    }
}
