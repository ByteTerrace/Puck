using System.Formats.Asn1;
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

        var high = first with { Signature = High(first.Signature, Schemes.SignerPqBytes) };
        Assert.True(high.Name != first.Name && high.SigningInput == first.SigningInput, "only the signature changes the name");
        Assert.Refuses("REL15", () => next.Follows(high.Name, high.Sequence), "the alternate name breaks the next link");
        Assert.Refuses("REL19", () => Signatures.Verify(Manifest.Parse(high.Text), cert, Releases.Root, Now),
            "high-S manifest-1 (manifest-2 then refuses its name with REL15)");
    }

    [LawSource]
    public static IEnumerable<Law> Refusals() {
        foreach (var defect in new[] { "high-s", "nonminimal" }) {
            yield return new Law($"release/certificate-{defect}", () => {
                var c = Releases.Cert with { Signature = BadHex(Releases.Cert.Signature, Schemes.Root) };
                Release(() => Certificate.Parse(c.Text), () => Signatures.Verify(c, Releases.Root, "test", Now));
            });
            yield return new Law($"release/manifest-{defect}", () => {
                var m = Releases.First with { Signature = BadHex(Releases.First.Signature, Schemes.Signer) };
                Release(() => Manifest.Parse(m.Text), () => Signatures.Verify(m, Releases.Cert, Releases.Root, Now));
            });
            yield return new Law($"release/build-{defect}", () => {
                var b = Releases.Build with { Signature = BadHex(Releases.Build.Signature, Schemes.Signer) };
                Release(() => BuildAssociation.Parse(b.Text), () => Signatures.Verify(b, Releases.Cert, Releases.Root, Now));
            });
            yield return new Law($"input/root-lease-{defect}", () => {
                var (lease, signer, sig) = Lease.Decode(Vector("lease", "genesis"));
                CheckLease(lease, signer, sig, Convert.FromHexString(Releases.Root));
            });
            yield return new Law($"input/node-lease-{defect}", () => {
                var key = NodeKey();
                var lease = Lease.DecodeBody(Vector("lease", "transfer-body")) with { Epoch = 2 };
                CheckLease(lease, Digest.Of(key), Signatures.SignAsNode(lease.Body(), Releases.NodeSecret), key);
            });
            yield return new Law($"input/prepare-{defect}", () => {
                var (p, sig) = Prepare.Decode(Vector("prepare", "ready-signed"));
                var bad = sig with { Bytes = Bad(sig.Bytes, sig.Scheme) };
                Input(() => Prepare.Decode(p.Signed(bad)), () => Signatures.VerifyRecord(p.Body(), bad, p.Node, NodeKey()));
            });
            yield return new Law($"input/report-{defect}", () => {
                var (report, sig) = Report.Decode(File.ReadAllBytes(Path.Combine(Paths.Vectors, "report", "accepted.txt")));
                var bad = Bad(sig, Schemes.Signer);
                Input(() => Report.Decode(report.Text(bad)), () => Signatures.Verify(report, bad, NodeKey()));
            });

            void CheckLease(Lease lease, Digest signer, TaggedSignature sig, byte[] key) {
                Signatures.VerifyRecord(lease.Body(), sig, signer, key);
                var bad = sig with { Bytes = Bad(sig.Bytes, sig.Scheme) };
                Input(() => Lease.Decode(lease.Signed(signer, bad)), () => Signatures.VerifyRecord(lease.Body(), bad, signer, key));
            }

            string BadHex(string hex, string scheme) => Convert.ToHexStringLower(Bad(Convert.FromHexString(hex), scheme));

            byte[] Bad(byte[] sig, string scheme) {
                int pq = Schemes.PqBytes(scheme);
                if (defect == "high-s") {
                    return HighS(sig, pq);
                }
                // Redundant zero before r, with both lengths adjusted.
                byte[] bad = [.. sig[..(pq + 4)], 0, .. sig[(pq + 4)..]];
                bad[pq + 1]++;
                bad[pq + 3]++;
                return bad;
            }
        }
    }

    static byte[] Vector(string dir, string name) => Hex.ReadVector(File.ReadAllText(Path.Combine(Paths.Vectors, dir, name + ".hex")));
    static byte[] NodeKey() => MlDsa87EcdsaP384.PublicKey(Releases.NodeSecret);

    static void Release(Action parse, Action verify) {
        Assert.Refuses("REL19", parse, "release reader");
        Assert.Refuses("REL19", verify, "release verifier");
    }

    static void Input(Action parse, Action verify) {
        Assert.Refuses("INP19", parse, "input reader");
        Assert.Refuses("INP19", verify, "input verifier");
    }

    static string High(string hex, int pq) => Convert.ToHexStringLower(HighS(Convert.FromHexString(hex), pq));

    // Use the platform's explicit P-384 parameters independently of the wire reader.
    static byte[] HighS(byte[] sig, int pq) {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var n = new BigInteger(ec.ExportExplicitParameters(false).Curve.Order!, isUnsigned: true, isBigEndian: true);
        var der = new AsnReader(sig.AsMemory(pq), AsnEncodingRules.DER).ReadSequence();
        var r = der.ReadInteger();
        var s = der.ReadInteger();
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence()) {
            writer.WriteInteger(r);
            writer.WriteInteger(BigInteger.Max(s, n - s));
        }
        return [.. sig[..pq], .. writer.Encode()];
    }
}
