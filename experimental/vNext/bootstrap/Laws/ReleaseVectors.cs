using System.Text;
using Puck.Crypto;
using Puck.Formats;

namespace Puck.Laws;

public static class Releases {
    // Public test scalars (spec/release.md, Vectors).
    public static byte[] RootSecret { get; } = TestKey("puck.test.root");
    public static byte[] SignerSecret { get; } = TestKey("puck.test.signer");
    public static byte[] NodeSecret { get; } = TestKey("puck.test.node");

    public static string Root { get; } = Signatures.PublicKey(RootSecret);

    public static Certificate Cert { get; } = Signed("certificate",
        new Certificate(Signatures.PublicKey(SignerSecret), new[] { "main", "test" }, 1830297600, Root, P384Signature.PlaceholderHex),
        c => c.SigningInput, Certificate.Parse, c => Signatures.Verify(c, Root, "test", 1_800_000_000), c => Signatures.Sign(c, RootSecret).Text);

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
            closure.ToArray(), Cert.Name, P384Signature.PlaceholderHex);
        return Signed(vector, unsigned, m => m.SigningInput, Manifest.Parse, m => Signatures.Verify(m, Cert, Root, 1_800_000_000), m => Signatures.Sign(m, Cert, SignerSecret).Text);
    }

    public static BuildAssociation Build { get; } = Signed("build", new BuildAssociation("test",
        BuildKey.Of(BuildKey.Source("shape", "module shape\n"u8), Digest.Of(Encoding.ASCII.GetBytes("a compiler")), BuildKey.Target, "", []),
        new Product(Digest.Of(Images.Hello.Encode()), (ulong)Images.Hello.Encode().Length), new Product(Images.Interface("hello"), 0),
        Seq<Product>.Empty, Cert.Name, P384Signature.PlaceholderHex),
        b => b.SigningInput, BuildAssociation.Parse, b => Signatures.Verify(b, Cert, Root, 1_800_000_000), b => Signatures.Sign(b, Cert, SignerSecret).Text);

    public static InstallRecord Install { get; } = new("test", Digest.Of(Encoding.ASCII.GetBytes("stand-in stub win")), Digest.Zero,
        Digest.Of(Encoding.ASCII.GetBytes("a newer stub win")), 0, First.Name, 1, new[] { Created("slice", "00112233445566778899aabbccddeeff"), Created("slice", "a0000000000000000000000000000001") });

    /// <summary>A world of the test owner's: what the stub keeps once it has drawn the nonce.</summary>
    static InstalledWorld Created(string family, string nonce) =>
        new(family, nonce, WorldId.Make(Digest.Of(Convert.FromHexString(Root)), family, Convert.FromHexString(nonce)));

    static byte[] TestKey(string name) => System.Security.Cryptography.SHA384.HashData(Hash.Tag(name + ".ecdsa"));

    static T Signed<T>(string vector, T unsigned, Func<T, string> input, Func<string, T> parse, Action<T> verify, Func<T, string> sign) {
        var record = new SignedVector("release", vector, true, Encoding.ASCII.GetBytes(input(unsigned)), bytes => {
            var value = parse(Encoding.Latin1.GetString(bytes));
            verify(value);
            return Encoding.ASCII.GetBytes(input(value));
        }, () => Encoding.ASCII.GetBytes(sign(unsigned)));
        return parse(Encoding.ASCII.GetString(record.Bytes()));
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
                yield return V("worlds", string.Join(' ', r.Worlds.Select(w => $"{w.Family}:{w.World.ToString()[..8]}")));
                break;
            }
        }
    }

    static partial void RegisterRelease() {
        Reader("release", ReadRelease);
        Source(ReleaseVectors);
    }

    /// <summary>A manifest text with that many worlds in place of its own.</summary>
    internal static string WithWorlds(string manifest, int count) {
        var lines = manifest.Split('\n').ToList();
        var at = lines.FindIndex(l => l.StartsWith("world ", StringComparison.Ordinal));
        lines.RemoveAll(l => l.StartsWith("world ", StringComparison.Ordinal));
        lines.InsertRange(at, Enumerable.Range(0, count).Select(i => $"world w{i:d3} {Digest.Of(BitConverter.GetBytes(i))} 1"));
        return string.Join('\n', lines);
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
        yield return Ok("manifest-1", m1, "manifest", "the slice's first release on channel test: stand-in stubs for linux and win, both node plans, the slice's world plan, its closure; signed by the test signer (P-384) over every byte above the signature line");
        yield return Ok("manifest-2", Releases.Second.Text, "manifest", "the constant edit's release: sequence 2, parent = manifest-1's name, the world line names plan/slice-constant");
        yield return Ok("certificate", Releases.Cert.Text, "certificate", "a signer certificate for channels main and test until 2028-01-01: the test signer's key (P-384), signed by the test root (P-384)");
        yield return Ok("build", Releases.Build.Text, "build", "a build association for a one-file module: its image (image/hello as a stand-in) and interface; signed by the test signer (P-384)");
        yield return Ok("install", Releases.Install.Text, "install", "an install record with a trial stub not yet attempted: the selector launches the trial with --trial; two worlds of one family were created on this machine");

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
        yield return Bad("refuse-family", m1.Replace("world slice ", $"world {new string('a', 65)} "), "manifest", "REL01", "a world whose family is 65 bytes");
        yield return Bad("refuse-worlds", WithWorlds(m1, 49), "manifest", "REL32", "49 worlds, and a launch takes 48");
        yield return Bad("refuse-parent", Releases.Second.Text.Replace($"parent {Releases.First.Name}", $"parent {new string('0', 64)}"), "manifest", "REL08", "sequence 2 with a zero parent");
        // CRLF bytes go in a .hex file: git normalizes line endings in .txt files (.gitattributes), which would erase the defect.
        yield return Bad("refuse-crlf", m1.Replace("\n", "\r\n"), "manifest", "REL09", "CRLF line endings") with { Text = false };
        yield return Ok("install-server", (Releases.Install with { Server = "127.0.0.1:7311" }).Text, "install", "an install record that names its channel server, so the stub and the selector need no argument for it");
        yield return Ok("install-tried", (Releases.Install with { Tried = (Releases.Second.Name, 2) }).Text, "install", "an install record whose trial stub came with release 2: the active stub's release stays 1 until the trial is promoted");
        var kept = Releases.Install.Worlds.OrderBy(w => w.World.ToString(), StringComparer.Ordinal).ToArray();
        Digest K(string name) => Digest.Of(Encoding.ASCII.GetBytes("stand-in checkpoint " + name));
        var checkpoints = Releases.Install with { Checkpoints = new[] { new InstalledCheckpoint(kept[0].World, K("newer")), new InstalledCheckpoint(kept[1].World, K("newer")) { Older = K("older") } } };
        yield return Ok("install-checkpoints", checkpoints.Text, "install", "an install record that keeps one world's first checkpoint, and another's with the one it continued");
        yield return Ok("install-aside", (checkpoints with { Checkpoints = new[] { new InstalledCheckpoint(kept[0].World, K("newer")) { Aside = K("aside") }, new InstalledCheckpoint(kept[1].World, K("newer")) { Older = K("older"), Aside = K("aside") } } }).Text, "install", "an install record with a checkpoint of each world set aside, one of them beside none older");
        yield return Bad("refuse-checkpoint-zero", InstallRecord.Sealed(checkpoints.Text.Replace($" {K("older")}\n", $" {Digest.Zero}\n")), "install", "REL17", "a checkpoint line that ends in zeros");
        yield return Bad("refuse-checkpoint-world", InstallRecord.Sealed(checkpoints.Text.Replace($"checkpoint {kept[0].World}", $"checkpoint {new string('0', 64)}")), "install", "REL17", "a checkpoint of a world the record does not have");
        yield return Bad("refuse-install", InstallRecord.Sealed(Releases.Install.Text.Replace("attempts 0", "attempts 3")), "install", "REL17", "attempts 3");
        yield return Bad("refuse-server", InstallRecord.Sealed((Releases.Install with { Server = "127.0.0.1:7311" }).Text.Replace("server 127.0.0.1:7311", "server localhost:7311")), "install", "REL17", "a server named by host name, not a.b.c.d:port");
        yield return Bad("refuse-install-damaged", checkpoints.Text.Replace($"checkpoint {kept[0].World.ToString()[..8]}", $"checkpoint {(char)(kept[0].World.ToString()[0] ^ 1)}{kept[0].World.ToString()[1..8]}"), "install", "REL17", "one digit of a world's checkpoint line changed, so that the last line is another record's");
        yield return Bad("refuse-nonce", InstallRecord.Sealed(Releases.Install.Text.Replace("a0000000000000000000000000000001", "a1")), "install", "REL03", "a nonce of one byte");
        yield return Bad("refuse-world-order", Releases.Install with { Worlds = Releases.Install.Worlds.Reverse().ToArray() } is var turned ? turned.Text : "", "install", "REL06", "the worlds out of nonce order");
        yield return Bad("refuse-scheme", m1.Replace($"signature {P384Signature.Scheme} ", "signature ed25519 "), "manifest", "REL18", "a manifest signed with a scheme v1 does not use there");
        yield return Bad("refuse-signature-size", m1[..^3] + "\n", "manifest", "REL03", "a P1363 signature one byte short");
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
        m1.IsOf("test");
        Assert.Refuses("REL31", () => m1.IsOf("main"), "test's head, asked for main's");
        Releases.Cert.Allows(Releases.Root, "test", 1_800_000_000);
        Assert.Refuses("REL11", () => Releases.Cert.Allows(Signatures.PublicKey(Releases.NodeSecret), "test", 0), "another root");
        Assert.Refuses("REL12", () => Releases.Cert.Allows(Releases.Root, "deck", 0), "a channel the certificate does not list");
        Assert.Refuses("REL13", () => Releases.Cert.Allows(Releases.Root, "test", 1830297601), "after not-after");
    }

    [Law("release/selector")]
    public static void Selector() {
        var r = Releases.Install;
        var (launch, trial, next) = r.Select();
        Assert.True(trial && launch == r.Trial && next.Attempts == 1, "a fresh trial is launched after writing attempts 1");
        (launch, trial, next) = next.Select();
        Assert.True(trial && launch == r.Trial && next.Attempts == 2, "one that was marked and never began is launched once more, after writing attempts 2");
        var (again, trial2, cleared) = next.Select();
        Assert.True(!trial2 && again == r.Active && cleared.Trial.IsZero, "a trial that never acknowledged falls back to the active stub, and the trial is cleared");
        var healthy = next.Healthy();
        Assert.True(healthy.Active == r.Trial && healthy.Previous == r.Active && healthy.Trial.IsZero, "a healthy trial becomes active, the old active previous");
        Assert.Equal(r, InstallRecord.Parse(r.Text), "the record round-trips");
    }

    [Law("release/install-utf8")]
    public static void InstallUtf8() {
        static Digest Id(string s) => Digest.Of(Encoding.UTF8.GetBytes(s));
        static InstalledWorld W(string family, int i) => new(family, $"{i:x32}", Id($"world {i}"));
        var ordered = new[] {
            W("a", 1),
            W(new string('b', 64), 2),
            W(new string('\u00e9', 32), 3),
            W("\uff01", 4),
            W("\U0001f30d", 5),
        };
        var r = Releases.Install with { Worlds = ordered };
        Assert.Equal(r, InstallRecord.Parse(r.Text), "UTF-8 families round-trip in UTF-8 byte order");
        var swapped = r with { Worlds = new[] { ordered[0], ordered[1], ordered[2], ordered[4], ordered[3] } };
        Assert.Refuses("REL06", () => InstallRecord.Parse(swapped.Text), "UTF-8 worlds out of byte order");
        var tooLong = r with { Worlds = new[] { W("a" + new string('\u00e9', 32), 6) } };
        Assert.Refuses("REL17", () => InstallRecord.Parse(tooLong.Text), "a 65-byte UTF-8 family");
        var del = r with { Worlds = new[] { W("a\u007fb", 7) } };
        Assert.Refuses("REL09", () => InstallRecord.Parse(del.Text), "a DEL byte in a family");
        var nonAsciiChannel = r with { Channel = "caf\u00e9" };
        Assert.Refuses("REL05", () => InstallRecord.Parse(nonAsciiChannel.Text), "a non-ASCII channel");
    }
}
