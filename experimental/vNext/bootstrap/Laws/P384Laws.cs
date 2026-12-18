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

    [Law("p384/full-signing-input")]
    public static void FullInput() {
        var m = Manifest.Parse(Read("manifest-1"));
        var data = Encoding.ASCII.GetBytes(m.SigningInput);
        var sig = EcdsaP384.Sign(Releases.SignerSecret, data);
        var point = Convert.FromHexString(Certificate.Parse(Read("certificate")).Key);
        using var key = ECDsa.Create(new ECParameters {
            Curve = ECCurve.NamedCurves.nistP384, Q = new ECPoint { X = point[1..49], Y = point[49..] }
        });
        const DSASignatureFormat format = DSASignatureFormat.IeeeP1363FixedFieldConcatenation;
        Assert.True(key.VerifyHash(SHA384.HashData(data), sig, format), "the provider must verify SHA-384 through the final LF");
        Assert.True(!key.VerifyHash(SHA384.HashData(data[..^1]), sig, format), "the final LF is signed");
    }

    // RFC 5903 §3.2. Exercise n itself, not the field modulus.
    const string Order = "ffffffffffffffffffffffffffffffffffffffffffffffffc7634d81f4372ddf581a0db248b0a77aecec196accc52973";

    [Law("p384/normalization")]
    public static void Boundary() {
        var one = new string('0', 95) + "1";
        var max = Convert.FromHexString(one + Order);
        max[^1]--; // n - 1 must normalize to 47 leading zeros and a one
        P384Signature.Normalize(max);
        Assert.Bytes(Convert.FromHexString(one + one), max, "fixed-width low S");
        var n = new System.Numerics.BigInteger(Convert.FromHexString(Order), isUnsigned: true, isBigEndian: true);
        byte[] S(System.Numerics.BigInteger value) => [.. Convert.FromHexString(one), .. value.ToByteArray(true, true)];
        P384Signature.CheckRelease(S(n / 2));
        Assert.Refuses("REL19", () => P384Signature.CheckRelease(S(n / 2 + 1)), "first high S");
    }

    [LawSource]
    public static IEnumerable<Law> Cases() {
        var path = Path.Combine(Paths.Vectors, "ecdsa-p384-sha384", "refusals.txt");
        foreach (var line in File.ReadLines(path)) {
            if (line.StartsWith('#') || line.Length == 0) {
                continue;
            }
            var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(5, fields.Length, line);
            yield return new Law("p384/" + fields[0], () => {
                var (verify, changed) = Case(fields[1], fields[2], fields[3]);
                verify();
                Assert.Refuses(fields[4], changed, line);
            });
        }
    }

    static (Action Original, Action Changed) Case(string fixture, string field, string replacement) {
        var node = EcdsaP384.PublicKey(Releases.NodeSecret);
        var cert = Certificate.Parse(Read("certificate"));
        const ulong now = 1_800_000_000;
        byte[] Vector(string dir) => Hex.ReadVector(File.ReadAllText(Path.Combine(Paths.Vectors, dir, fixture + ".hex")));

        if (fixture == "genesis") {
            var (lease, signer, sig) = Lease.Decode(Vector("lease"));
            var body = lease.Body();
            var changed = body.ToArray();
            changed["puck.lease.v1\0"u8.Length] ^= 1;
            void Verify(byte[] b) => Signatures.VerifyRecord(b, sig, signer, Convert.FromHexString(cert.Root));
            return (() => Verify(body), () => Verify(changed));
        }
        if (fixture == "ready-signed") {
            var bytes = Vector("prepare");
            var (p, sig) = Prepare.Decode(bytes);
            byte[] changed;
            if (field == "world") {
                changed = bytes.ToArray();
                changed["puck.prepare.v1\0"u8.Length] ^= 1;
            } else {
                var bad = ChangeSignature(Convert.ToHexStringLower(sig.Bytes), field, replacement);
                changed = p.Signed(sig with { Bytes = Convert.FromHexString(bad) });
            }
            void Verify(byte[] b) {
                var (prepare, signature) = Prepare.Decode(b);
                Signatures.VerifyRecord(prepare.Body(), signature, prepare.Node, node);
            }
            return (() => Verify(bytes), () => Verify(changed));
        }

        var original = fixture == "accepted" ? File.ReadAllText(Path.Combine(Paths.Vectors, "report", "accepted.txt")) : Read(fixture);
        void VerifyText(string text) {
            switch (fixture) {
                case "certificate": Signatures.Verify(Certificate.Parse(text), cert.Root, "test", now); break;
                case "manifest-1": Signatures.Verify(Manifest.Parse(text), cert, cert.Root, now); break;
                case "build": Signatures.Verify(BuildAssociation.Parse(text), cert, cert.Root, now); break;
                case "accepted":
                    var (report, signature) = Report.Decode(text);
                    Signatures.Verify(report, signature, node);
                    break;
                default: throw new LawFailure(fixture);
            }
        }
        var lines = original.Split('\n');
        var target = field is "r" or "s" or "signed-by" ? "signature" : field;
        int at = Array.FindIndex(lines, l => l.StartsWith(target + " ", StringComparison.Ordinal));
        var line = lines[at];
        int start = line.LastIndexOf(' ') + 1;
        var value = line[start..];
        string OtherSignature() {
            var secret = replacement switch {
                "root" => Releases.RootSecret, "signer" => Releases.SignerSecret, "node" => Releases.NodeSecret,
                _ => throw new LawFailure(replacement),
            };
            var body = Encoding.ASCII.GetBytes(original[..original.IndexOf("signature ", StringComparison.Ordinal)]);
            return Convert.ToHexStringLower(EcdsaP384.Sign(secret, body));
        }
        var badValue = replacement switch {
            "byte" => value[..^1] + (value[^1] == '1' ? "2" : "1"),
            "origin" => "04" + new string('0', 192),
            "compressed-tag" => "02" + value[2..],
            _ when field == "signed-by" => OtherSignature(),
            _ => ChangeSignature(value, field, replacement),
        };
        lines[at] = line[..start] + badValue;
        return (() => VerifyText(original), () => VerifyText(string.Join('\n', lines)));
    }

    static string ChangeSignature(string hex, string field, string change) {
        if (field is "r" or "s") {
            var scalar = change switch {
                "zero" => new string('0', 96), "max" => new string('f', 96), "n" => Order,
                _ => throw new LawFailure(change),
            };
            return field == "r" ? scalar + hex[96..] : hex[..96] + scalar;
        }
        return change switch {
            "short" => hex[..^2], "long" => hex + "00", "n-s" => CanonicalSignatureLaws.High(hex),
            _ => throw new LawFailure(change),
        };
    }
}
