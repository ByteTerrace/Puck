using System.Runtime.InteropServices;
using System.Text;
using Puck.Channel;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>The stub's question about the next stub's Authenticode signature (spec/release.md §5).</summary>
public static partial class StubLaws {
    /// <summary>
    /// What Windows says, through the stub's own call, of a program Microsoft signed, one with no signature, one signed by a law's own
    /// signer, and that one with a byte changed: the stub finds WinVerifyTrust when it asks, so it imports nothing for it.
    /// </summary>
    [Law("stub/signature", Slow = true)]
    public static unsafe void SignatureOf() {
        var dir = Fresh("stub-signature");
        var settings = SigningLaws.TestSigner(dir);
        using var code = Native.Link(StubCode.AllModules, ["Os.signature_of"]);
        uint Says(string path) {
            var text = Marshal.StringToHGlobalAnsi(path);
            try {
                return (uint)Enter.Puck(code.Body("Os.signature_of"), text);
            } finally {
                Marshal.FreeHGlobal(text);
            }
        }
        string File(string name, byte[] bytes) {
            var path = Path.Combine(dir, name);
            System.IO.File.WriteAllBytes(path, bytes);
            return path;
        }
        var signed = SigningLaws.Signed(StubA.Bytes, settings);
        var changed = signed.ToArray();
        changed[0x400] ^= 1;
        var dotnet = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", "dotnet.exe"));
        Assert.Equal(0u, Says(dotnet), $"{dotnet}, which Microsoft signed");
        Assert.Equal(Authenticode.NoSignature, Says(File("unsigned.exe", StubA.Bytes)), "no signature");
        Assert.Equal(0x800B0109u, Says(File("signed.exe", signed)), "a root this Windows does not know");
        Assert.Equal(0x80096010u, Says(File("changed.exe", changed)), "one byte changed");
    }

    /// <summary>
    /// A signed stub takes no unsigned one after it, though the manifest is good: REL27, the installed release runs and the record is
    /// as it was. The same stub signed as the running one is staged. An unsigned stub asks nothing (stub/update).
    /// </summary>
    [Law("stub/signed-successor", Slow = true)]
    public static void SignedSuccessor() => SignedSuccessorAsync().GetAwaiter().GetResult();

    static async Task SignedSuccessorAsync() {
        var settings = SigningLaws.TestSigner(Fresh("signed-successor-signer"));
        var first = SigningLaws.Signed(StubA.Bytes, settings);
        var mine = Hex(Digest.Of(first));
        var (store, _, server, at) = await Installed("signed-successor", "  host.log(\"release 1\", 9)\n  return 0", mine, new string('0', 64), (mine, first));
        await using (server) {
            var running = Path.Combine(store, "stubs", mine, "puck.exe");
            var port = int.Parse(at.Split(':')[1], System.Globalization.CultureInfo.InvariantCulture);
            await using var client = new ChannelClient("127.0.0.1", port);
            var image = ImageOf(Compile("module Node2\nexport fn run(host: Host, arena: ptr, boot: ptr) -> u32 {\n  host.log(\"release 2\", 9)\n  return 0\n}\n"), "Node2");
            var node = NodePlan(new[] { new CodeEntry(Digest.Of(image), Seq<CodeSlot>.Empty) }, 0, Os).Encode();
            Task<Manifest> Publish(byte[] stub) => new Publisher(client, "test", Releases.Cert, Releases.SignerSecret).PublishAsync(new Release([("win", stub)], [("win", node)], [], [image]));
            var before = File.ReadAllText(Path.Combine(store, "install"));

            await Publish(StubB.Bytes);
            var path = $"{store}/objects/{StubB.Hex}";
            Says(RunExe(running, "run", store, at), 0, $"refused REL27: the new stub's signature is not as good as this one's; running the installed release (verify {path}: Windows says 0x800b0100 of its signature)\nrelease 1\n", "an unsigned stub after a signed one");
            Assert.Equal(before, File.ReadAllText(Path.Combine(store, "install")), "the record is as it was");
            Assert.True(!Directory.Exists(Path.Combine(store, "stubs", StubB.Hex)), "and the stub is not staged");

            var next = SigningLaws.Signed(StubB.Bytes, settings);
            var head = await Publish(next);
            var hex = Hex(Digest.Of(next));
            Says(RunExe(running, "run", store, at), 2, $"accepted head 3 {Hex(head.Name)}\nstaged stub {hex}; restarting into it\n", "a stub signed as the running one is");
            Assert.Equal(hex, RecordOf(store).Trial.ToString(), "the record's trial");
        }
    }
}
