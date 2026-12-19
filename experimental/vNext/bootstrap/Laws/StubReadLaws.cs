using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Puck.Channel;
using Puck.Crypto;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>What the stub and the selector read into memory of a size they chose (src/stub/README.md, "What it reads, and what bounds it"), each made too long.</summary>
public static partial class StubLaws {
    /// <summary>
    /// Each argument the stub and the selector take goes into a buffer as large as the copy may fill, 1,024 bytes. Read from the sources, for an
    /// overrun there lands in the buffer beside it and shows in nothing a run says: a switch's tick had 64.
    /// </summary>
    [Law("stub/arguments-fit")]
    public static void ArgumentsFit() {
        foreach (var file in new[] { Path.Combine(Src, "stub", "stub.puck"), Path.Combine(Src, "selector", "selector.puck") }) {
            var text = File.ReadAllText(file);
            var most = int.Parse(ArgumentCopy().Match(text).Groups[1].Value, CultureInfo.InvariantCulture);
            var calls = ArgumentInto().Matches(text);
            Assert.True(most == 1024 && calls.Count >= 5, $"{Path.GetFileName(file)}: {calls.Count} calls take an argument of up to {most} bytes");
            foreach (Match call in calls) {
                // The buffer is the one its function declared last above the call.
                var name = call.Groups[1].Value;
                var size = Regex.Matches(text[..call.Index], $@"let {name} = stack\((\d+)\)").LastOrDefault()?.Groups[1].Value ?? throw new LawFailure($"{Path.GetFileName(file)}: {call.Value} has no buffer above it");
                Assert.True(int.Parse(size, CultureInfo.InvariantCulture) >= most, $"{Path.GetFileName(file)}: {call.Value} may copy {most} bytes into {size}");
            }
        }
    }

    [GeneratedRegex(@"fn argument\(start: ptr, index: u32, buffer: ptr\) -> bool \{ return Os\.argument\(start, index, buffer, (\d+)\)")] private static partial Regex ArgumentCopy();
    [GeneratedRegex(@"\bargument\(start, [^,()]+, (\w+)\)")] private static partial Regex ArgumentInto();

    /// <summary>
    /// The stub and the selector make each path of a store in 1,024 bytes, its root the first 512. A longer root is refused by both before
    /// anything is written: cut there, it names another directory, and the store's files went into that one.
    /// </summary>
    [Law("stub/store-path-bounds", Slow = true)]
    public static void StorePathBounds() {
        var dir = Fresh("store-path").Replace('\\', '/');
        var file = Path.Combine(dir, "file");
        File.WriteAllText(file, "an object");
        const string Refused = "refused: the store's path is over 512 bytes; keep the game in a directory nearer the top of its disk\n";
        // "." changes nothing about where a path leads, so a root of any length names <dir>/store, and its first 512 bytes <dir>.
        string Root(int length) {
            var dots = length - dir.Length - 6;
            return dir + (dots % 2 == 0 ? "" : "/") + string.Concat(Enumerable.Repeat("/.", dots / 2)) + "/store";
        }
        Assert.Equal(512, Root(512).Length, "the longest root");
        // Windows takes a path over 260 characters only where its user has allowed long ones, so there the OS may refuse this one, and says so.
        var longest = Run("put", Root(512), file);
        Console.WriteLine($"stub/store-path-bounds: put into a root of 512 bytes ends {longest.Exit}: {longest.Output.TrimEnd()}");
        if (!(Windows && longest.Output.StartsWith("refused: the store's write failed (share ", StringComparison.Ordinal))) {
            Assert.Equal(0, longest.Exit, "a root of 512 bytes");
            Assert.True(Directory.Exists(Path.Combine(dir, "store", "objects")) && !Directory.Exists(Path.Combine(dir, "objects")), "its object is in it");
        }
        foreach (var length in new[] { 513, 700, 1000 }) {
            var root = Root(length);
            Says(Run("put", root, file), 1, Refused, $"put into a root of {length} bytes");
            Says(Run("run", root), 1, Refused, $"run from a root of {length} bytes");
            var (exit, output) = RunProgram(Selector, root);
            Says(new Ran(exit, output), 1, Refused, $"the selector on a root of {length} bytes");
            (exit, output) = RunProgram(Selector, "install", root, "127.0.0.1:1", "test", new string('a', 64));
            Says(new Ran(exit, output), 1, Refused, $"an install into a root of {length} bytes");
            Assert.True(!Directory.Exists(Path.Combine(dir, "objects")) && !Directory.Exists(Path.Combine(dir, "tmp")), $"nothing is written beside a store of {length} bytes");
        }
    }

    /// <summary>
    /// A node plan's entry block lies in its arena whole (PLN05), and the plan a running node swaps to takes the arena there is, so it may
    /// declare no larger one. Either is refused before run, which would write where no arena is.
    /// </summary>
    [Law("stub/arena-bounds", Slow = true)]
    public static void ArenaBounds() {
        var store = Path.Combine(Fresh("arena-bounds"), "store");
        (Digest Name, Plan Plan) Node(string source, string module, Func<Plan, Plan> change) {
            var image = ImageOf(Compile(source), module);
            Put(store, image);
            var plan = change(NodePlan(new[] { new CodeEntry(Digest.Of(image), Seq<CodeSlot>.Empty) }, 0));
            Put(store, plan.Encode());
            return (Digest.Of(plan.Encode()), plan);
        }
        static Plan Entry(Plan p, uint arena, uint offset, uint size) => p with { ArenaSize = arena, Blocks = new[] { p.Blocks[0], p.Blocks[1] with { Offset = offset, Size = size } } };
        const string Marks = """
              export fn run(host: Host, arena: ptr, boot: ptr) -> u32 {
                store(u64, arena, 1)
                host.log("marked its block", length("marked its block"))
                return 0
              }
            """;
        var whole = Node("module Whole\n" + Marks, "Whole", p => Entry(p, 4096, 4032, 64));
        Says(Run("plan", store, Hex(whole.Name)), 0, "marked its block\n", "a block that ends where its arena does");
        var past = Node("module Past\n" + Marks, "Past", p => Entry(p, 4096, 4032, 128));
        Says(Run("plan", store, Hex(past.Name)), 1, "refused: the node plan is not one this platform runs (3)\n", "a block that ends past its arena");

        (Digest Name, Plan Plan) Swapping(string module, Digest next) => Node($$"""
            module {{module}}
            const next: [u8; 32] = ({{Table(next)}})
            export fn run(host: Host, arena: ptr, boot: ptr) -> u32 {
              host.next(address(next))
              return 1
            }
            """, module, p => p);
        var same = Node("module Same\n" + Marks, "Same", p => Entry(p, 4096, 64, 64));
        Says(Run("plan", store, Hex(Swapping("ToSame", same.Name).Name)), 0, "marked its block\n", "a swap to an arena as large");
        var large = Node("module Large\n" + Marks, "Large", p => Entry(p, 16 << 20, 8 << 20, 64));
        Says(Run("plan", store, Hex(Swapping("ToLarge", large.Name).Name)), 1,
            "refused: the next node plan's arena is 16777216 bytes and this process has 4096 for it; restart the stub into that plan\n", "a swap to a larger arena");
    }

    /// <summary>
    /// The selector passes a trial its root, its server and --trial whole, however long the first two are: with a server of 1,023 bytes the last
    /// was written into the server's text, so the stub never knew it was a trial and a healthy one was rolled back.
    /// </summary>
    [Law("stub/selector-long-server", Slow = true)]
    public static void SelectorLongServer() => SelectorLongServerAsync().GetAwaiter().GetResult();

    static async Task SelectorLongServerAsync() {
        var (a, b) = (StubA, StubB);
        var (store, _, server, _) = await Installed("long-server", "  host.ready()\n  return 0", a.Hex, b.Hex, a, b);
        await using (server) {
            // As long a root as Windows lets the stub's own path have.
            var root = store.Replace('\\', '/');
            root += string.Concat(Enumerable.Repeat("/.", (177 - root.Length) / 2));
            var (exit, output) = RunProgram(Selector, root, new string('x', 1023));
            Assert.True(exit == 0 && RecordOf(store).Active.ToString() == b.Hex, $"the healthy trial is active: exit {exit:x}, {output}");
        }
    }
    /// <summary>
    /// A head is of the channel it was asked for (spec/release.md §3, REL31), for the first install and for each update: a server that answers with
    /// another channel's, signed by a key that may sign both, changes nothing.
    /// </summary>
    [Law("stub/head-channel", Slow = true)]
    public static void HeadChannel() => HeadChannelAsync().GetAwaiter().GetResult();

    static async Task HeadChannelAsync() {
        var a = StubA;
        var (store, m1, server, at) = await Installed("head-channel", "  host.log(\"release 1\", 9)\n  return 0", a.Hex, new string('0', 64), a);
        await using (server) {
            var serverStore = new Channel.Store(Path.Combine(Path.GetDirectoryName(store)!, "server"));
            async Task Head(Manifest m) {
                await serverStore.PutAsync(Encoding.ASCII.GetBytes(m.Text));
                serverStore.WriteRecord("heads/test", Encoding.ASCII.GetBytes($"{m.Name}\n"), replace: true);
            }
            Manifest Main(Manifest m) => Signatures.Sign(m with { Channel = "main" }, Releases.Cert, Releases.SignerSecret);
            await Head(Main(m1 with { Sequence = 2, Parent = m1.Name }));
            Says(Run("run", store, at), 0, "refused REL31; running the installed release\nrelease 1\n", "an update to main's head, asked for test's");
            Assert.Equal((m1.Name, 1ul), (RecordOf(store).Manifest, RecordOf(store).Sequence), "the record is as it was");

            await Head(Main(m1));
            var fresh = Path.Combine(Path.GetDirectoryName(store)!, "fresh");
            Says(Select("install", fresh, at, "test", a.Hex), 1, "refused REL31\nrefused: the first install's head was not accepted\n", "a first install from main's head");
            Assert.True(!File.Exists(Path.Combine(fresh, "install")), "and no record is written");
            await Head(m1);
            Says(Select("install", fresh, at, "test", a.Hex), 0, $"installed head 1 {Hex(m1.Name)}\ninstalled stub {a.Hex}\n", "test's own head");
        }
    }

    /// <summary>
    /// The install record keeps 120 worlds (spec/release.md §4) and gives none up, so a release with a new world for a full record is refused
    /// (REL33): as an update, and the installed release runs on; and as the installed one, and it does not run without its world in silence.
    /// </summary>
    [Law("stub/record-worlds-full", Slow = true)]
    public static void RecordWorldsFull() => RecordWorldsFullAsync().GetAwaiter().GetResult();

    static async Task RecordWorldsFullAsync() {
        var a = StubA;
        var (store, m1, server, at) = await Installed("worlds-full", "  host.log(\"release 1\", 9)\n  return 0", a.Hex, new string('0', 64), a);
        await using (server) {
            var serverStore = new Channel.Store(Path.Combine(Path.GetDirectoryName(store)!, "server"));
            var install = Path.Combine(store, "install");
            var full = Full(RecordOf(store));
            // The longest lines there are: a family of 64 bytes, and three checkpoints for each world.
            string Kept(int count) {
                var worlds = full.Worlds.Take(count).ToArray();
                return (full with { Worlds = worlds, Checkpoints = full.Checkpoints.Where(c => worlds.Any(w => w.World == c.World)).ToArray() }).Text;
            }
            var world = "a world plan the stub only names"u8.ToArray();
            var m2 = Signatures.Sign(m1 with { Sequence = 2, Parent = m1.Name, Worlds = new[] { new Role("slice", Digest.Of(world), (ulong)world.Length) } }, Releases.Cert, Releases.SignerSecret);
            foreach (var bytes in new[] { world, Encoding.ASCII.GetBytes(m2.Text) }) {
                await serverStore.PutAsync(bytes);
                Put(store, bytes);
            }
            serverStore.WriteRecord("heads/test", Encoding.ASCII.GetBytes($"{m2.Name}\n"), replace: true);

            File.WriteAllText(install, InstallRecord.Sealed(Kept(120)));
            Says(Run("run", store, at), 0, "refused REL33; running the installed release\nrelease 1\n", "an update with a new world, and no place for it");
            Assert.Equal(Kept(120), File.ReadAllText(install), "the record is as it was");
            var installed = Kept(120).Replace($"manifest {m1.Name}\nsequence 1", $"manifest {m2.Name}\nsequence 2", StringComparison.Ordinal);
            File.WriteAllText(install, InstallRecord.Sealed(installed));
            Says(Run("run", store), 1, "refused REL33\n", "that release already installed");
            Assert.Equal(InstallRecord.Sealed(installed), File.ReadAllText(install), "and the record is as it was");
            File.WriteAllText(install, InstallRecord.Sealed(Kept(119)));
            Says(Run("run", store, at), 0, $"accepted head 2 {Hex(m2.Name)}\nrelease 1\n", "with a place for it");
            Assert.Equal((120, 119), (RecordOf(store).Worlds.Count, RecordOf(store).Checkpoints.Count), "which it takes, and every checkpoint stays");
        }
    }
}
