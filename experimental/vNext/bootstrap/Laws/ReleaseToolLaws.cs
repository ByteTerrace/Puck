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
    /// (REL22) and nothing is published.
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
                $"node:win={Digest.Of(nodeWin)}", $"node:linux={Digest.Of(nodeLinux)}", $"world:probe={Digest.Of(world)}"), "a release whose stub carries the test root is refused");
            Assert.True(serverStore.ReadRecord("heads/test") is null, "and nothing was published");
            var nodeFile = Path.Combine(dir, "node-win.plan");
            File.WriteAllBytes(nodeFile, nodeWin);
            Assert.Equal(0, Channel("release", at, "test", secret, cert, products, $"stub:win={stubWin}", $"stub:linux={stubLinux}",
                $"node:win={nodeFile}", $"node:linux={Digest.Of(nodeLinux)}", $"world:probe={Digest.Of(world)}"), "puck-channel release");
            var head = Manifest.Parse(Encoding.ASCII.GetString(serverStore.Read(Digest.Parse(Encoding.ASCII.GetString(serverStore.ReadRecord("heads/test")!).Trim(), "REL03", "head"))!));
            Assert.Equal(1ul, head.Sequence, "the channel's first head");
            Assert.Equal("linux win", string.Join(' ', head.Stubs.Select(s => s.Platform)), "both stubs");
            Assert.Equal($"{Digest.Of(nodeLinux)} {Digest.Of(nodeWin)}", string.Join(' ', head.Nodes.Select(s => s.Hash)), "the node plans, linux then win");
            Assert.Equal($"probe {Digest.Of(world)}", string.Join(' ', head.Worlds.Select(w => $"{w.Platform} {w.Hash}")), "the world plan");
            var closure = new[] { imageA, imageB, nodeImage, StubLaws.Empty.Encode() }.Select(x => Digest.Of(x).ToString()).Order(StringComparer.Ordinal);
            Assert.Equal(string.Join(' ', closure), string.Join(' ', head.Objects.Select(o => o.Hash.ToString())), "the closure: every image and layout the plans name, each once");
            Signatures.Verify(head, OwnerCert, OwnerRoot, 1_800_000_000);
        } finally {
            server.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }
}
