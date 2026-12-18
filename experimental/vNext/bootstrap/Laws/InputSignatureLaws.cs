using System.Text;
using Puck.Crypto;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// spec/input.md's signed records with real keys: the genesis lease signed by the owner's root (SLH-DSA-SHA2-256s with ECDSA P-384), a
/// lease, the prepare and the report signed by the test node (ML-DSA-87 with ECDSA P-384), each named by the SHA-256 of its public key;
/// the vectors' bodies are the signing inputs.
/// </summary>
public static class InputSignatureLaws {
    static byte[] Vector(string dir, string name) => Hex.ReadVector(File.ReadAllText(Path.Combine(Paths.Vectors, dir, name + ".hex")));

    [Law("input/signed-files")]
    public static void OnDisk() {
        var (lease, signer, signature) = Lease.Decode(Vector("lease", "genesis"));
        Signatures.VerifyRecord(lease.Body(), signature, signer, Convert.FromHexString(Releases.Root));
        var alteredLease = lease.Body();
        alteredLease[^1] ^= 1;
        Assert.Refuses("INP18", () => Signatures.VerifyRecord(alteredLease, signature, signer, Convert.FromHexString(Releases.Root)), "one changed lease byte");
        var nodeKey = MlDsa87EcdsaP384.PublicKey(Releases.NodeSecret);
        var (p, ps) = Prepare.Decode(Vector("prepare", "ready-signed"));
        Signatures.VerifyRecord(p.Body(), ps, p.Node, nodeKey);
        var alteredPrepare = p.Body();
        alteredPrepare[16] ^= 1; // first byte of the world
        Assert.Refuses("INP18", () => Signatures.VerifyRecord(alteredPrepare, ps, p.Node, nodeKey), "one changed prepare byte");
        foreach (var name in new[] { "accepted", "refused" }) {
            var bytes = File.ReadAllBytes(Path.Combine(Paths.Vectors, "report", name + ".txt"));
            var (report, rs) = Report.Decode(bytes);
            Signatures.Verify(report, rs, nodeKey);
            rs[^1] ^= 1;
            Assert.Refuses("INP18", () => Signatures.Verify(report, rs, nodeKey), $"one changed report/{name} signature byte");
        }
    }

    [Law("input/signatures", Slow = true)]
    public static void Signed() {
        var rootKey = Convert.FromHexString(Releases.Root);
        var nodeKey = MlDsa87EcdsaP384.PublicKey(Releases.NodeSecret);
        var owner = Signatures.NodeId(rootKey);
        var node = Signatures.NodeId(nodeKey);

        var genesis = Lease.DecodeBody(Vector("lease", "genesis-body"));
        Assert.Equal(owner, genesis.Holder, "the genesis lease is held by the owner, named by the SHA-256 of the root's public key");
        var (lease, signer, signature) = Lease.Decode(genesis.Signed(owner, Signatures.SignAsRoot(genesis.Body(), Releases.RootSecret)));
        Signatures.VerifyRecord(lease.Body(), signature, signer, rootKey);
        Assert.Refuses("INP18", () => Signatures.VerifyRecord((lease with { FromTick = 2 }).Body(), signature, signer, rootKey), "an altered lease does not");
        Assert.Refuses("INP18", () => Signatures.VerifyRecord(lease.Body(), signature, signer, nodeKey), "nor under a key its signer does not name");

        var handed = new Lease(genesis.World, 2, owner, 900, Digest.Of([9]), Digest.Of([8]));
        var (l2, s2, sig2) = Lease.Decode(handed.Signed(node, Signatures.SignAsNode(handed.Body(), Releases.NodeSecret)));
        Signatures.VerifyRecord(l2.Body(), sig2, s2, nodeKey);

        var ready = Prepare.DecodeBody(Vector("prepare", "ready"));
        Assert.Equal(node, ready.Node, "the prepare is the test node's");
        var (p, ps) = Prepare.Decode(ready.Signed(Signatures.SignAsNode(ready.Body(), Releases.NodeSecret)));
        Signatures.VerifyRecord(p.Body(), ps, p.Node, nodeKey);
        Assert.Refuses("INP18", () => Signatures.VerifyRecord((p with { Status = Prepare.Refused, Reason = "x" }).Body(), ps, p.Node, nodeKey), "an altered prepare does not");

        var (report, _) = Report.Decode(File.ReadAllBytes(Path.Combine(Paths.Vectors, "report", "accepted.txt")));
        Assert.Equal(node, report.Node, "the report is the test node's");
        var text = Signatures.Sign(report, Releases.NodeSecret);
        var (read, rs) = Report.Decode(Encoding.ASCII.GetBytes(text));
        Signatures.Verify(read, rs, nodeKey);
        Assert.Refuses("INP18", () => Signatures.Verify(read with { Tick = 302 }, rs, nodeKey), "an altered report does not");
    }
}
