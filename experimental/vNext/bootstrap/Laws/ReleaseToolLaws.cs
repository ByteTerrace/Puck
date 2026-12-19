using System.Net;
using System.Security.Cryptography;
using System.Text;
using Puck.Channel;
using Puck.Crypto;
using Puck.Executables;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>Step 5's release path (spec/release.md §1, §2 and §5): puck-channel release, against ChannelServer.</summary>
public static class ReleaseToolLaws {
    /// <summary>An owner for the laws, not the test root: its secret is SHA-384(tag("puck.test.owner.ecdsa")).</summary>
    internal static readonly byte[] OwnerSecret = SHA384.HashData(Hash.Tag("puck.test.owner.ecdsa"));
    internal static string OwnerRoot => Signatures.PublicKey(OwnerSecret);

    /// <summary>The laws' signer, certified by the owner for channel test.</summary>
    internal static Certificate OwnerCert { get; } = Certificate.Parse(Signatures.Sign(Certificate.Parse(
        new Certificate(Signatures.PublicKey(Releases.SignerSecret), new[] { "test" }, 1830297600, OwnerRoot, P384Signature.PlaceholderHex).Text), OwnerSecret).Text);

    static int Channel(params string[] args) => Puck.Channel.Program.Main(args).GetAwaiter().GetResult();

    /// <summary>
    /// puck-channel release takes puckc's products: the stubs, a node plan per platform and a world plan, each plan by
    /// file or by hash in the products directory. It computes the closure from the plans (every image and layout they
    /// name), signs the manifest with the publisher's key and publishes it; a stub that carries the test root is refused
    /// (REL22), as is a Windows one with no identity (REL24), and nothing is published. The Windows stub gets its release's version.
    /// </summary>
    [Law("release/tool", Slow = true, Most = 112)]  // a whole release's products
    public static void Tool() {
        var dir = StubLaws.Fresh("release-tool");
        var products = Path.Combine(dir, "products");
        var objects = Directory.CreateDirectory(Path.Combine(products, "o")).FullName;
        void Product(byte[] b) => File.WriteAllBytes(Path.Combine(objects, Digest.Of(b).ToString()), b);
        var a = StubLaws.Compile("module WorldA\nexport fn seven() -> u32 {\n  let s = stack(64)\n  store(u32, s, 7)\n  return load(u32, s)\n}\n");
        var b = StubLaws.Compile("module WorldB\nexport fn eight() -> u32 { return 8 }\n");
        var node = StubLaws.Compile("module Hello\nexport fn run(host: Host, arena: ptr, boot: ptr) -> u32 {\n  host.log(\"hello\", 5)\n  return 0\n}\n");
        var (imageA, imageB, nodeImage) = (StubLaws.ImageOf(a, "WorldA"), StubLaws.ImageOf(b, "WorldB"), StubLaws.ImageOf(node, "Hello"));
        var world = StubLaws.WorldPlan(imageA, imageB);
        var code = new[] { new CodeEntry(Digest.Of(nodeImage), Seq<CodeSlot>.Empty) };
        var (nodeWin, nodeLinux) = (StubLaws.NodePlan(code, 0, PlanOs.Windows).Encode(), StubLaws.NodePlan(code, 0, PlanOs.Linux).Encode());
        foreach (var x in new[] { imageA, imageB, nodeImage, world, nodeWin, nodeLinux, StubLaws.Empty.Encode() }) {
            Product(x);
        }
        var owner = StubLaws.RootModule(Convert.FromHexString(OwnerRoot));
        var (stubWin, stubLinux) = (Path.Combine(dir, "puck.exe"), Path.Combine(dir, "puck"));
        File.WriteAllBytes(stubWin, StubLaws.StubBytes(ExecutablePlatform.Windows, owner));
        File.WriteAllBytes(stubLinux, StubLaws.StubBytes(ExecutablePlatform.Linux, owner));
        var (secret, cert) = (Path.Combine(dir, "signer.secret"), Path.Combine(dir, "signer.cert"));
        File.WriteAllBytes(secret, Releases.SignerSecret);
        File.WriteAllText(cert, OwnerCert.Text);
        var serverStore = new Puck.Channel.Store(Path.Combine(dir, "server"));
        var server = new ChannelServer(serverStore, OwnerRoot, () => 1_800_000_000);
        try {
            var at = $"127.0.0.1:{server.Start(new IPEndPoint(IPAddress.Loopback, 0)).Port}";
            var testStub = Path.Combine(dir, "test-root.exe");
            File.WriteAllBytes(testStub, StubLaws.StubBytes(ExecutablePlatform.Windows, StubLaws.RootModule(Convert.FromHexString(Releases.Root))));
            Assert.Refuses("REL22", () => Puck.Channel.Program.CheckStub("win", File.ReadAllBytes(testStub)), "the tool's check refuses a stub with the test root");
            Assert.Equal(1, Channel("release", at, "test", secret, cert, products, $"stub:win={testStub}", $"stub:linux={stubLinux}",
                $"node:win={Digest.Of(nodeWin)}", $"node:linux={Digest.Of(nodeLinux)}", $"world:probe={Digest.Of(world)}", "unsigned"), "a release whose stub carries the test root is refused");
            Assert.True(serverStore.ReadRecord("heads/test") is null, "and nothing was published");
            var anonymous = Path.Combine(dir, "anonymous.exe");
            File.WriteAllBytes(anonymous, StubLaws.StubBytes(ExecutablePlatform.Windows, owner, named: false));
            Assert.Refuses("REL24", () => Puck.Channel.Program.CheckStub("win", File.ReadAllBytes(anonymous)), "the tool's check refuses a Windows stub that does not say what it is");
            Assert.Equal(1, Channel("release", at, "test", secret, cert, products, $"stub:win={anonymous}", $"stub:linux={stubLinux}",
                $"node:win={Digest.Of(nodeWin)}", $"node:linux={Digest.Of(nodeLinux)}", $"world:probe={Digest.Of(world)}", "unsigned"), "a release with an anonymous stub is refused");
            Assert.True(serverStore.ReadRecord("heads/test") is null, "before it is signed: nothing was published");
            var nodeFile = Path.Combine(dir, "node-win.plan");
            File.WriteAllBytes(nodeFile, nodeWin);
            Assert.Equal(0, Channel("release", at, "test", secret, cert, products, $"stub:win={stubWin}", $"stub:linux={stubLinux}",
                $"node:win={nodeFile}", $"node:linux={Digest.Of(nodeLinux)}", $"world:probe={Digest.Of(world)}", "unsigned"), "puck-channel release");
            Manifest Head() => Manifest.Parse(Encoding.ASCII.GetString(serverStore.Read(Digest.Parse(Encoding.ASCII.GetString(serverStore.ReadRecord("heads/test")!).Trim(), "REL03", "head"))!));
            var head = Head();
            Assert.Equal(1ul, head.Sequence, "the channel's first head");
            Assert.Equal("linux win", string.Join(' ', head.Stubs.Select(s => s.Platform)), "both stubs");
            Assert.Equal($"{Digest.Of(nodeLinux)} {Digest.Of(nodeWin)}", string.Join(' ', head.Nodes.Select(s => s.Hash)), "the node plans, linux then win");
            Assert.Equal($"probe {Digest.Of(world)}", string.Join(' ', head.Worlds.Select(w => $"{w.Platform} {w.Hash}")), "the world plan");
            var closure = new[] { imageA, imageB, nodeImage, StubLaws.Empty.Encode() }.Select(x => Digest.Of(x).ToString()).Order(StringComparer.Ordinal);
            Assert.Equal(string.Join(' ', closure), string.Join(' ', head.Objects.Select(o => o.Hash.ToString())), "the closure: every image and layout the plans name, each once");
            Signatures.Verify(head, OwnerCert, OwnerRoot, 1_800_000_000);

            // The Windows stub's version is its release's, and stays while nothing else in the stub changes: a stub that changes restarts every player.
            byte[] Stub(Manifest m) => serverStore.Read(m.Stubs.Single(s => s.Platform == "win").Hash)!;
            Manifest Next(string win, string what) {
                Assert.Equal(0, Channel("release", at, "test", secret, cert, products, $"stub:win={win}", $"stub:linux={stubLinux}",
                    $"node:win={nodeFile}", $"node:linux={Digest.Of(nodeLinux)}", $"world:probe={Digest.Of(world)}", "unsigned"), what);
                return Head();
            }
            var linked = File.ReadAllBytes(stubWin);
            Assert.Equal(("0.0.0.1", "sequence 1, parent 0000000000000000"), (PeIdentity.Read(Stub(head))!.Version, PeIdentity.Read(Stub(head))!.VersionText!), "the first release's version");
            Assert.Equal(("Puck", "ByteTerrace"), (PeIdentity.Read(Stub(head))!.Product, PeIdentity.Read(Stub(head))!.Company), "whose it is");
            Assert.Bytes(linked, PeIdentity.Stamp(Stub(head), PeIdentity.Read(linked)!), "nothing else of the stub changed");
            var second = Next(stubWin, "a second release");
            Assert.Equal((2ul, head.Stubs.Single(s => s.Platform == "win").Hash), (second.Sequence, second.Stubs.Single(s => s.Platform == "win").Hash), "an unchanged stub is the last release's, version and all");
            var changed = Path.Combine(dir, "changed.exe");
            File.WriteAllBytes(changed, StubLaws.StubBytes(ExecutablePlatform.Windows, StubLaws.RootModule([.. Convert.FromHexString(OwnerRoot), 2])));
            var third = Next(changed, "a third release, its stub changed");
            Assert.Equal((3ul, "0.0.0.3", $"sequence 3, parent {second.Name.ToString()[..16]}"), (third.Sequence, PeIdentity.Read(Stub(third))!.Version, PeIdentity.Read(Stub(third))!.VersionText!), "a changed stub has its own release's version");
            if (OperatingSystem.IsWindows()) {
                var shown = Path.Combine(dir, "third.exe");
                File.WriteAllBytes(shown, Stub(third));
                var v = System.Diagnostics.FileVersionInfo.GetVersionInfo(shown);
                Assert.Equal((0, 0, 0, 3, $"sequence 3, parent {second.Name.ToString()[..16]}"), (v.FileMajorPart, v.FileMinorPart, v.FileBuildPart, v.FilePrivatePart, v.ProductVersion!), "what Windows shows a player");
            }
            var kept = Directory.GetFiles(Path.Combine(dir, "server"), third.Stubs.Single(s => s.Platform == "win").Hash.ToString(), SearchOption.AllDirectories).Single();
            File.Move(kept, kept + ".lost");
            Assert.Equal(1, Channel("release", at, "test", secret, cert, products, $"stub:win={changed}", $"stub:linux={stubLinux}",
                $"node:win={nodeFile}", $"node:linux={Digest.Of(nodeLinux)}", $"world:probe={Digest.Of(world)}", "unsigned"), "a release after one whose stub the channel lost is refused (REL26)");
            File.Move(kept + ".lost", kept);
            Assert.Equal(third.Name, Head().Name, "and the head stays");
            var of = PeIdentity.Read(linked)!;
            Assert.Equal("0.0.0.65535 0.0.1.0 0.0.65535.65535", string.Join(' ', new[] { 65535ul, 65536ul, uint.MaxValue }.Select(n => Puck.Channel.Program.Stamped(of, n, head.Name).Version)), "a sequence past 16 bits carries");
            Assert.Refuses("REL25", () => Puck.Channel.Program.Stamped(of, 1ul << 32, head.Name), "a sequence no version holds");
        } finally {
            server.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }
}
