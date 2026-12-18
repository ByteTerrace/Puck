using System.Text;
using Puck.Crypto;
using Puck.Formats;

namespace Puck.Laws;

public static class Releases {
    /// <summary>The test root, an SLH-DSA-SHA2-128s key whose SK.seed, SK.prf and PK.seed are the first 48 bytes of
    /// SHA-512(tag("puck.test.root")) (spec/release.md, Vectors): public, for vectors and laws only.</summary>
    public static byte[] RootSecret { get; } = TestRoot();
    /// <summary>The test signer, the ML-DSA-87 key of the seed SHA-256(tag("puck.test.signer")).</summary>
    public static byte[] SignerSecret { get; } = Hash.Tagged("puck.test.signer", []).Bytes.ToArray();
    /// <summary>The test node, the ML-DSA-87 key of the seed SHA-256(tag("puck.test.node")) (spec/input.md, Vectors).</summary>
    public static byte[] NodeSecret { get; } = Hash.Tagged("puck.test.node", []).Bytes.ToArray();

    public static Digest Root { get; } = Signatures.RootKey(RootSecret);

    public static Certificate Cert { get; } = Signed("certificate",
        new Certificate(Signatures.SignerKey(SignerSecret), new[] { "main", "test" }, 1830297600, Root, Schemes.Unsigned(Schemes.RootSignatureBytes)),
        c => c.SigningInput, Certificate.Parse, c => Verifies(() => Signatures.Verify(c, Root, "test", 1_800_000_000)), c => Signatures.Sign(c, RootSecret));

    static Product P(byte[] bytes) => new(Digest.Of(bytes), (ulong)bytes.Length);

    /// <summary>The slice's first release: stand-in stubs, the two node plans, the slice's world plan and its closure.</summary>
    public static Manifest First { get; } = Make("manifest-1", 1, Digest.Zero, Plans.Slice);
    public static Manifest Second { get; } = Make("manifest-2", 2, First.Name, Plans.Constant);

    static Manifest Make(string vector, ulong sequence, Digest parent, Plan world) {
        var win = Encoding.ASCII.GetBytes("stand-in stub win");
        var linux = Encoding.ASCII.GetBytes("stand-in stub linux");
        var nodeWin = Plans.Node(PlanOs.Windows).Encode();
        var nodeLinux = Plans.Node(PlanOs.Linux).Encode();
        var plan = world.Encode();
        var closure = new List<Product> {
            P(Slice.Shape.Encode()), P(Slice.WorldBlock.Encode()), P(Slice.StickLayout.Encode()), P(Slice.Push.Encode()),
            P(Slice.Frame().Encode()), P(Plans.NodeBlock.Encode()), P(new LayoutDescriptor(LayoutRule.State, new StructType()).Encode()),
        };
        closure = [.. closure.DistinctBy(p => p.Hash).OrderBy(p => p.Hash.ToString(), StringComparer.Ordinal)];
        var unsigned = new Manifest("test", sequence, parent,
            new[] { new Role("linux", Digest.Of(linux), (ulong)linux.Length), new Role("win", Digest.Of(win), (ulong)win.Length) },
            new[] { new Role("linux", Digest.Of(nodeLinux), (ulong)nodeLinux.Length), new Role("win", Digest.Of(nodeWin), (ulong)nodeWin.Length) },
            new[] { new Role("slice", Digest.Of(plan), (ulong)plan.Length) },
            closure.ToArray(), Cert.Name, Schemes.Unsigned(Schemes.SignerSignatureBytes));
        return Signed(vector, unsigned, m => m.SigningInput, Manifest.Parse, m => Verifies(() => Signatures.Verify(m, Cert, Root, 1_800_000_000)), m => Signatures.Sign(m, Cert, SignerSecret));
    }

    public static BuildAssociation Build { get; } = Signed("build", new BuildAssociation("test",
        BuildKey.Of(BuildKey.Source([("shape.pk", Encoding.ASCII.GetBytes("module shape\n"))]), Digest.Of(Encoding.ASCII.GetBytes("a compiler")), BuildKey.Target, "", []),
        new Product(Digest.Of(Images.Hello.Encode()), (ulong)Images.Hello.Encode().Length), new Product(Images.Interface("hello"), 0),
        Seq<Product>.Empty, Cert.Name, Schemes.Unsigned(Schemes.SignerSignatureBytes)),
        b => b.SigningInput, BuildAssociation.Parse, b => Verifies(() => Signatures.Verify(b, Cert, Root, 1_800_000_000)), b => Signatures.Sign(b, Cert, SignerSecret));

    public static InstallRecord Install { get; } = new("test", Digest.Of(Encoding.ASCII.GetBytes("stand-in stub win")), Digest.Zero,
        Digest.Of(Encoding.ASCII.GetBytes("a newer stub win")), 0, First.Name, 1);

    static byte[] TestRoot() {
        var seeds = System.Security.Cryptography.SHA512.HashData(Hash.Tag("puck.test.root"));
        return SlhDsaSha2128s.KeyGen(seeds.AsSpan(0, 16), seeds.AsSpan(16, 16), seeds.AsSpan(32, 16)).Secret;
    }

    /// <summary>
    /// Both schemes sign hedged, so a fresh signature differs every time. The vector a text was written to keeps its
    /// signature while the signing input is unchanged and the signature verifies; any change to the input signs anew.
    /// --write-vectors then rewrites nothing that did not change, and every law still verifies what it reads.
    /// </summary>
    static T Signed<T>(string vector, T unsigned, Func<T, string> input, Func<string, T> parse, Func<T, bool> verifies, Func<T, T> sign) {
        var path = Path.Combine(Paths.Vectors, "release", vector + ".txt");
        if (File.Exists(path)) {
            try {
                var onDisk = parse(File.ReadAllText(path));
                if (input(onDisk) == input(unsigned) && verifies(onDisk)) {
                    return onDisk;
                }
            } catch (Refusal) {
                // an older format: sign anew
            }
        }
        return sign(unsigned);
    }

    static bool Verifies(Action verify) {
        try {
            verify();
            return true;
        } catch (Refusal) {
            return false;
        }
    }
}

public static partial class VectorFiles {
    static IEnumerable<(string, string)> ReadRelease(byte[] bytes, IReadOnlyDictionary<string, string> expect) {
        var text = Encoding.ASCII.GetString(bytes);
        switch (expect["in.kind"]) {
            case "manifest": {
                var m = Manifest.Parse(text);
                yield return V("sequence", m.Sequence);
                yield return V("closure", m.Objects.Count);
                yield return V("signing-input-length", m.SigningInput.Length);
                yield return V("signing-input-sha256", Digest.Of(Encoding.ASCII.GetBytes(m.SigningInput)));
                break;
            }
            case "certificate": {
                var c = Certificate.Parse(text);
                yield return V("channels", string.Join(',', c.Channels));
                yield return V("signing-input-length", c.SigningInput.Length);
                yield return V("signing-input-sha256", Digest.Of(Encoding.ASCII.GetBytes(c.SigningInput)));
                break;
            }
            case "build": {
                var b = BuildAssociation.Parse(text);
                yield return V("key", b.Key);
                yield return V("signing-input-sha256", Digest.Of(Encoding.ASCII.GetBytes(b.SigningInput)));
                break;
            }
            default: {
                var r = InstallRecord.Parse(text);
                var (launch, trial, _) = r.Select();
                yield return V("launches", $"{launch.ToString()[..8]}{(trial ? " --trial" : "")}");
                break;
            }
        }
    }

    static partial void RegisterRelease() {
        Reader("release", ReadRelease);
        Source(ReleaseVectors);
    }

    static IEnumerable<Vector> ReleaseVectors() {
        const string D = "release";
        Vector Ok(string name, string text, string kind, string meaning) {
            var inputs = new[] { ("in.kind", kind) };
            return new Vector(D, name, Encoding.ASCII.GetBytes(text), meaning, "accept", Text: true) {
                Inputs = inputs, Values = [.. ReadRelease(Encoding.ASCII.GetBytes(text), inputs.ToDictionary(p => p.Item1, p => p.Item2))],
            };
        }
        Vector Bad(string name, string text, string kind, string code, string meaning) =>
            new(D, name, Encoding.ASCII.GetBytes(text), meaning, $"refuse {code}", Text: true) { Inputs = [("in.kind", kind)], Defect = meaning };

        var m1 = Releases.First.Text;
        yield return Ok("manifest-1", m1, "manifest", "the slice's first release on channel test: stand-in stubs for linux and win, both node plans, the slice's world plan, its closure; signed by the test signer (ML-DSA-87) over every byte above the signature line");
        yield return Ok("manifest-2", Releases.Second.Text, "manifest", "the constant edit's release: sequence 2, parent = manifest-1's name, the world line names plan/slice-constant");
        yield return Ok("certificate", Releases.Cert.Text, "certificate", "a signer certificate for channels main and test until 2028-01-01: the test signer's ML-DSA-87 key, signed by the test root (SLH-DSA-SHA2-128s)");
        yield return Ok("build", Releases.Build.Text, "build", "a build association for a one-file module: its image (image/hello as a stand-in) and interface; signed by the test signer (ML-DSA-87)");
        yield return Ok("install", Releases.Install.Text, "install", "an install record with a trial stub not yet attempted: the selector launches the trial with --trial");

        yield return Bad("refuse-header", m1.Replace("puck-release 1", "puck-release 2"), "manifest", "REL01", "the first line names version 2");
        yield return Bad("refuse-missing", m1[..m1.IndexOf("signature ", StringComparison.Ordinal)], "manifest", "REL02", "the signature line is missing");
        yield return Bad("refuse-hex", m1.Replace($"signer {Releases.Cert.Name}", $"signer {Releases.Cert.Name.ToString().ToUpperInvariant()}"), "manifest", "REL03", "the signer hash in upper case");
        yield return Bad("refuse-number", m1.Replace("sequence 1\n", "sequence 01\n"), "manifest", "REL04", "the sequence written 01");
        yield return Bad("refuse-channel", m1.Replace("channel test", "channel Test"), "manifest", "REL05", "a channel name with a capital");
        var lines = m1.Split('\n').ToList();
        var stubLinux = lines.FindIndex(l => l.StartsWith("stub linux", StringComparison.Ordinal));
        (lines[stubLinux], lines[stubLinux + 1]) = (lines[stubLinux + 1], lines[stubLinux]);
        yield return Bad("refuse-order", string.Join('\n', lines), "manifest", "REL06", "stub win listed before stub linux");
        yield return Bad("refuse-platform", m1.Replace("stub win ", "stub xbox "), "manifest", "REL07", "a stub for platform xbox, which v1 does not have (and which sorts after linux)");
        yield return Bad("refuse-parent", Releases.Second.Text.Replace($"parent {Releases.First.Name}", $"parent {new string('0', 64)}"), "manifest", "REL08", "sequence 2 with a zero parent");
        // CRLF bytes go in a .hex file: git normalizes line endings in .txt files (.gitattributes), which would erase the defect.
        yield return Bad("refuse-crlf", m1.Replace("\n", "\r\n"), "manifest", "REL09", "CRLF line endings") with { Text = false };
        yield return Bad("refuse-install", Releases.Install.Text.Replace("attempts 0", "attempts 2"), "install", "REL17", "attempts 2");
        yield return Bad("refuse-scheme", m1.Replace($"signature {Schemes.Signer} ", "signature ed25519 "), "manifest", "REL18", "a manifest signed with a scheme v1 does not use there");
        yield return Bad("refuse-signature-size", m1[..^3] + "\n", "manifest", "REL03", "an ML-DSA-87 signature one byte short");
    }
}

public static class ReleaseLaws {
    [Law("release/accept")]
    public static void Accept() {
        var (m1, m2) = (Releases.First, Releases.Second);
        Assert.Equal(Manifest.Outcome.Accept, m1.Follows(Digest.Zero, 0), "a fresh node accepts sequence 1");
        Assert.Equal(Manifest.Outcome.Accept, m2.Follows(m1.Name, 1), "sequence 2 follows sequence 1 by its parent");
        Assert.Equal(Manifest.Outcome.Resume, m2.Follows(m2.Name, 2), "an identical head resumes");
        Assert.Refuses("REL16", () => m1.Follows(m2.Name, 2), "a head before the last verified");
        var fork = m2 with { Parent = Digest.Of([1]) };
        Assert.Refuses("REL15", () => fork.Follows(m1.Name, 1), "a head whose parent is not the last verified");
        Assert.Equal(Manifest.Outcome.Walk, (m2 with { Sequence = 5 }).Follows(m1.Name, 1), "a head three ahead walks its parents back");
        Releases.Cert.Allows(Releases.Root, "test", 1_800_000_000);
        Assert.Refuses("REL11", () => Releases.Cert.Allows(Digest.Zero, "test", 0), "another root");
        Assert.Refuses("REL12", () => Releases.Cert.Allows(Releases.Root, "deck", 0), "a channel the certificate does not list");
        Assert.Refuses("REL13", () => Releases.Cert.Allows(Releases.Root, "test", 1830297601), "after not-after");
    }

    [Law("release/selector")]
    public static void Selector() {
        var r = Releases.Install;
        var (launch, trial, next) = r.Select();
        Assert.True(trial && launch == r.Trial && next.Attempts == 1, "a fresh trial is launched once, after writing attempts 1");
        var (again, trial2, cleared) = next.Select();
        Assert.True(!trial2 && again == r.Active && cleared.Trial.IsZero, "a trial that never acknowledged falls back to the active stub, and the trial is cleared");
        var healthy = next.Healthy();
        Assert.True(healthy.Active == r.Trial && healthy.Previous == r.Active && healthy.Trial.IsZero, "a healthy trial becomes active, the old active previous");
        Assert.Equal(r, InstallRecord.Parse(r.Text), "the record round-trips");
    }
}
