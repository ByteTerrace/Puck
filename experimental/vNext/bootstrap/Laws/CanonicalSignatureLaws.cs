using System.Numerics;
using System.Security.Cryptography;
using Puck.Crypto;
using Puck.Formats;

namespace Puck.Laws;

public static class CanonicalSignatureLaws {
    const ulong Now = 1_800_000_000;

    [Law("release/canonical-parent")]
    public static void Parent() {
        var (first, next, cert) = (Releases.First, Releases.Second, Releases.Cert);
        Signatures.Verify(first, cert, Releases.Root, Now);
        Signatures.Verify(next, cert, Releases.Root, Now);
        Assert.Equal(Manifest.Outcome.Accept, next.Follows(first.Name, first.Sequence), "the signed pair links");

        var high = first with { Signature = High(first.Signature) };
        Assert.True(high.Name != first.Name && high.SigningInput == first.SigningInput, "only the signature changes the name");
        Assert.Refuses("REL15", () => next.Follows(high.Name, high.Sequence), "the alternate name breaks the next link");
        Assert.Refuses("REL19", () => Signatures.Verify(Manifest.Parse(high.Text), cert, Releases.Root, Now),
            "high-S manifest-1 (manifest-2 then refuses its name with REL15)");
    }

    [Law("release/certificate-high-s")]
    public static void CertificateSignature() {
        var c = Releases.Cert with { Signature = High(Releases.Cert.Signature) };
        Release(() => Certificate.Parse(c.Text), () => Signatures.Verify(c, Releases.Root, "test", Now));
    }

    [Law("release/manifest-high-s")]
    public static void ManifestSignature() {
        var m = Releases.First with { Signature = High(Releases.First.Signature) };
        Release(() => Manifest.Parse(m.Text), () => Signatures.Verify(m, Releases.Cert, Releases.Root, Now));
    }

    [Law("release/build-high-s")]
    public static void BuildSignature() {
        var b = Releases.Build with { Signature = High(Releases.Build.Signature) };
        Release(() => BuildAssociation.Parse(b.Text), () => Signatures.Verify(b, Releases.Cert, Releases.Root, Now));
    }

    [Law("input/root-lease-high-s")]
    public static void RootLease() {
        var (lease, signer, sig) = Lease.Decode(Vector("lease", "genesis"));
        CheckLease(lease, signer, sig, Convert.FromHexString(Releases.Root));
    }

    [Law("input/node-lease-high-s")]
    public static void NodeLease() {
        var key = NodeKey();
        var lease = Lease.DecodeBody(Vector("lease", "transfer-body")) with { Epoch = 2 };
        CheckLease(lease, Digest.Of(key), Signatures.SignRecord(lease.Body(), Releases.NodeSecret), key);
    }

    static void CheckLease(Lease lease, Digest signer, TaggedSignature sig, byte[] key) {
        Signatures.VerifyRecord(lease.Body(), sig, signer, key);
        var bad = sig with { Bytes = HighS(sig.Bytes) };
        Input(() => Lease.Decode(lease.Signed(signer, bad)), () => Signatures.VerifyRecord(lease.Body(), bad, signer, key));
    }

    [Law("input/prepare-high-s")]
    public static void PrepareSignature() {
        var (p, sig) = Prepare.Decode(Vector("prepare", "ready-signed"));
        var bad = sig with { Bytes = HighS(sig.Bytes) };
        Input(() => Prepare.Decode(p.Signed(bad)), () => Signatures.VerifyRecord(p.Body(), bad, p.Node, NodeKey()));
    }

    [Law("input/report-high-s")]
    public static void ReportSignature() {
        var (report, sig) = Report.Decode(File.ReadAllBytes(Path.Combine(Paths.Vectors, "report", "accepted.txt")));
        var bad = HighS(sig);
        Input(() => Report.Decode(report.Text(bad)), () => Signatures.Verify(report, bad, NodeKey()));
    }

    static byte[] Vector(string dir, string name) => Hex.ReadVector(File.ReadAllText(Path.Combine(Paths.Vectors, dir, name + ".hex")));
    static byte[] NodeKey() => EcdsaP384.PublicKey(Releases.NodeSecret);

    static void Release(Action parse, Action verify) {
        Assert.Refuses("REL19", parse, "release reader");
        Assert.Refuses("REL19", verify, "release verifier");
    }

    static void Input(Action parse, Action verify) {
        Assert.Refuses("INP19", parse, "input reader");
        Assert.Refuses("INP19", verify, "input verifier");
    }

    internal static string High(string hex) => Convert.ToHexStringLower(HighS(Convert.FromHexString(hex)));

    // Read n from the provider independently of the wire implementation.
    static byte[] HighS(byte[] sig) {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var n = new BigInteger(ec.ExportExplicitParameters(false).Curve.Order!, isUnsigned: true, isBigEndian: true);
        var s = new BigInteger(sig.AsSpan(48), isUnsigned: true, isBigEndian: true);
        Assert.True(s > 0 && s <= n / 2, "a signed fixture has low S");
        return [.. sig[..48], .. (n - s).ToByteArray(isUnsigned: true, isBigEndian: true)];
    }
}
