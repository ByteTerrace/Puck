using System.Security.Cryptography;
using System.Text;
using Puck.Crypto;
using Puck.Formats;

namespace Puck.Laws;

public static class P384Laws {
    static string Read(string name) => File.ReadAllText(Path.Combine(Paths.Vectors, "release", name + ".txt"));

    [Law("p384/wire")]
    public static void Wire() {
        var c = Certificate.Parse(Read("certificate"));
        Assert.True(c.Text.Contains("\nkey ecdsa-p384-sha384 04", StringComparison.Ordinal) &&
                    c.Text.Contains("\nroot ecdsa-p384-sha384 04", StringComparison.Ordinal), "SEC1 points and v1 scheme");
        Assert.Equal(194, c.Key.Length, "publishing point");
        Assert.Equal(194, c.Root.Length, "root point");
        Assert.Equal(192, c.Signature.Length, "P1363 certificate signature");
        var m = Manifest.Parse(Read("manifest-1"));
        Assert.Equal(192, m.Signature.Length, "P1363 manifest signature");
        Assert.True(m.Text.Contains("\nsignature ecdsa-p384-sha384 ", StringComparison.Ordinal), "manifest scheme");
    }

    [Law("p384/wrong-root-role")]
    public static void WrongRootRole() {
        var c = Certificate.Parse(Read("certificate"));
        var m = Manifest.Parse(Read("manifest-1"));
        var wrong = m with { Signature = SignedBy(m.SigningInput, Releases.RootSecret) };
        Assert.Refuses("REL14", () => Signatures.Verify(Manifest.Parse(wrong.Text), c, Releases.Root, 1_800_000_000),
            "the root cannot sign for a publisher");
    }

    [Law("p384/wrong-signer-role")]
    public static void WrongSignerRole() {
        var c = Certificate.Parse(Read("certificate"));
        var wrong = c with { Signature = SignedBy(c.SigningInput, Releases.SignerSecret) };
        Assert.Refuses("REL14", () => Signatures.Verify(Certificate.Parse(wrong.Text), Releases.Root, "test", 1_800_000_000),
            "a publisher cannot certify itself");
    }

    [Law("p384/another-key")]
    public static void OtherKey() {
        var c = Certificate.Parse(Read("certificate"));
        var m = Manifest.Parse(Read("manifest-1"));
        var wrong = m with { Signature = SignedBy(m.SigningInput, Releases.NodeSecret) };
        Assert.Refuses("REL14", () => Signatures.Verify(Manifest.Parse(wrong.Text), c, Releases.Root, 1_800_000_000),
            "a different key signed this same message");
    }

    static string SignedBy(string message, byte[] secret) =>
        Convert.ToHexStringLower(EcdsaP384.Sign(secret, Encoding.ASCII.GetBytes(message)));

    [Law("p384/off-curve")]
    public static void Point() {
        var c = Certificate.Parse(Read("certificate"));
        var invalid = c with { Key = "04" + new string('0', 192) };
        Assert.Refuses("REL21", () => Certificate.Parse(invalid.Text), "P-384 does not contain (0,0)");
    }
}
