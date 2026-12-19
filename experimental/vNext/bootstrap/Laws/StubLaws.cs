using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Puck.Channel;
using Puck.Compiler;
using Puck.Crypto;
using Puck.Executables;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// The stub (src/stub and src/std, in the language), linked by puckc for this machine's OS and run as a person runs it:
/// its store, its two-phase map behind the HostTable, the node's entry from a plan and from the install record, and its
/// channel client against bootstrap/Channel's server (spec/abi.md §1 and §5, spec/image.md §5, spec/channel.md,
/// spec/release.md §4). The same laws run the Linux stub on Linux.
/// </summary>
public static partial class StubLaws {
    static readonly bool Windows = OperatingSystem.IsWindows();
    static PlanOs Os => Windows ? PlanOs.Windows : PlanOs.Linux;
    internal static string Src => Path.Combine(Paths.Root, "src");

    /// <summary>A release stub's sources: std, the stub, its OS's os module and src/stub/root.puck, the owner's root.</summary>
    static IEnumerable<string> ReleaseFiles(ExecutablePlatform platform) =>
        Directory.GetFiles(Path.Combine(Src, "std"), "*.puck")
            .Concat(Directory.GetFiles(Path.Combine(Src, "stub"), "*.puck"))
            .Concat(Directory.GetFiles(Path.Combine(Src, "stub", platform == ExecutablePlatform.Windows ? "win" : "linux"), "*.puck"))
            .Order(StringComparer.Ordinal);

    /// <summary>A stub's executable for a platform, linked in-process from its sources with the root module given. A session builds but that module again.</summary>
    internal static byte[] StubBytes(ExecutablePlatform platform, string rootSource, bool named = true, Session? session = null) {
        var root = Src;
        var sources = ReleaseFiles(platform).Where(f => Path.GetFileName(f) != "root.puck")
            .Select(f => new Source(Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText(f))).Append(new Source("stub/root.puck", rootSource)).ToList();
        var c = (session ?? new Session()).Compile(sources, false);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        var image = Builder.Executable(c.Modules["Stub"], c.Modules, platform);
        return platform == ExecutablePlatform.Windows
            ? PeWriter.Write(image with { Subsystem = PeSubsystem.WindowsGui, Identity = named ? new("Puck", "ByteTerrace", "0.0.0.0", "Puck", "puck.exe") : null })
            : ElfWriter.Write(image);
    }

    /// <summary>How a release links a program for this machine: on Windows a GUI one with the release's product and version.</summary>
    static string[] Released(string version, string description) =>
        ["--platform", .. Windows ? new[] { "windows", "--subsystem", "gui", "--product", "Puck", "--company", "ByteTerrace", "--version", version, "--description", description } : ["linux"]];

    /// <summary>A root module holding the 97-byte point given, as src/stub/root.puck does.</summary>
    internal static string RootModule(byte[] point) => $"module Root\nconst key: [u8; {point.Length}] = ({string.Join(", ", point)})\nexport fn point() -> ptr {{ return address(key) }}\n";

    /// <summary>The laws' stub: a release stub's sources with the public test root.</summary>
    static IEnumerable<string> StubFiles(ExecutablePlatform platform) =>
        ReleaseFiles(platform).Where(f => Path.GetFileName(f) != "root.puck").Append(Path.Combine(Src, "stub", "test-root", "root.puck"));

    /// <summary>The laws' stub's sources for this machine, for a law that enters its modules in process.</summary>
    internal static IEnumerable<string> Sources => StubFiles(Windows ? ExecutablePlatform.Windows : ExecutablePlatform.Linux);

    // A cold link compiles std, both store readers and this OS's bindings together: up to 60 MiB, of which it keeps 8.
    const int LinkMost = 96;

    /// <summary>The same unsigned program goes to SignTool, the release tool and Defender.</summary>
    internal static readonly Shared<byte[]> OwnerStub = new("the release's Windows stub", () =>
        StubBytes(ExecutablePlatform.Windows, RootModule(Convert.FromHexString(ReleaseToolLaws.OwnerRoot))), LinkMost);

    /// <summary>The stub for this machine, linked once by 'puckc link' as a person would.</summary>
    static readonly Shared<string> Linked = new("the stub, linked", () => Link("program", StubFiles(Windows ? ExecutablePlatform.Windows : ExecutablePlatform.Linux)), LinkMost);

    /// <summary>The release after it: the same root with one more byte compiled in, the release's number, and on Windows its version.</summary>
    static readonly Shared<string> LinkedNext = new("the next release's stub, linked", () => {
        var root = Path.Combine(Fresh("next-root"), "root.puck");
        File.WriteAllText(root, RootModule([.. Convert.FromHexString(Releases.Root), 2]));
        return Link("program-next", ReleaseFiles(Windows ? ExecutablePlatform.Windows : ExecutablePlatform.Linux).Where(f => Path.GetFileName(f) != "root.puck").Append(root), "0.0.2.0");
    }, LinkMost);

    static string Link(string name, IEnumerable<string> files, string version = "0.0.1.0") {
        var dir = Fresh(name);
        var path = Path.Combine(dir, Windows ? "puck.exe" : "puck");
        var platform = Windows ? ExecutablePlatform.Windows : ExecutablePlatform.Linux;
        string[] args = ["link", .. files, .. Released(version, "Puck"), "--out", path];
        Assert.Equal(0, Compiler.Program.Main(args), "puckc link of the stub");
        if (!OperatingSystem.IsWindows()) {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        return path;
    }

    /// <summary>Links a program from the source with std, the gates and this OS's os module, as 'puckc link' does.</summary>
    internal static string LinkProgram(string name, string source, params string[] modules) {
        var dir = Fresh(name);
        var file = Path.Combine(dir, "program.puck");
        File.WriteAllText(file, source);
        var path = Path.Combine(dir, Windows ? "program.exe" : "program");
        string[] args = ["link", Path.Combine(Src, "std"), Path.Combine(Src, "stub", "gates.puck"), Path.Combine(Src, "stub", Windows ? "win" : "linux"), .. modules, file,
            "--platform", Windows ? "windows" : "linux", "--out", path];
        Assert.Equal(0, Compiler.Program.Main(args), $"puckc link of {name}");
        if (!OperatingSystem.IsWindows()) {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        return path;
    }

    /// <summary>Runs a linked program and gives its exit code and output.</summary>
    internal static (int Exit, string Output) RunProgram(string path, params string[] args) {
        var start = new ProcessStartInfo(path) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) {
            start.ArgumentList.Add(a);
        }
        using var p = Process.Start(start)!;
        var output = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(120_000)) {
            p.Kill(true);
            throw new LawFailure($"{Path.GetFileName(path)} {string.Join(' ', args)} did not exit within two minutes");
        }
        return (p.ExitCode, output.GetAwaiter().GetResult());
    }

    internal static string Fresh(string name) => Scratch.Fresh(Path.Combine("stub", name));

    sealed record Ran(int Exit, string Output);

    internal static Process Start(params string[] args) => Start(null, args);

    internal static Process Start(Action<ProcessStartInfo>? prepare, params string[] args) {
        var start = new ProcessStartInfo(Linked.Value) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) {
            start.ArgumentList.Add(a);
        }
        prepare?.Invoke(start);
        return Process.Start(start)!;
    }

    static Ran Run(params string[] args) {
        using var p = Start(args);
        var output = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(60_000)) {
            p.Kill(true);
            throw new LawFailure($"puck {string.Join(' ', args)} did not exit within a minute: {(output.Wait(5000) ? output.Result : "")}");
        }
        return new Ran(p.ExitCode, output.GetAwaiter().GetResult());
    }

    static void Says(Ran ran, int exit, string output, string what) {
        Assert.Equal(output, ran.Output, what);
        Assert.Equal(exit, ran.Exit, $"{what}: the exit code");
    }

    static string Hex(Digest d) => d.ToString();

    internal static Compiled Compile(string text) {
        var c = new Session().Compile([new Source("node.puck", text)], false);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        return c;
    }

    internal static byte[] ImageOf(Compiled c, string module) => c.Products.First(p => p.Key == c.Modules[module].Image).Value;

    static void Put(string store, byte[] bytes) {
        var objects = Path.Combine(store, "objects");
        Directory.CreateDirectory(objects);
        File.WriteAllBytes(Path.Combine(objects, Hex(Digest.Of(bytes))), bytes);
    }

    /// <summary>
    /// The root is a link-time module choice (spec/release.md §0): the test root lives outside a release stub's sources, so
    /// a release link without the owner's src/stub/root.puck is refused (no module Root), and that file, once the owner
    /// makes it, never holds the test root.
    /// </summary>
    [Law("stub/release-root")]
    public static void ReleaseRoot() {
        var platform = Windows ? ExecutablePlatform.Windows : ExecutablePlatform.Linux;
        var release = Path.Combine(Src, "stub", "root.puck");
        var test = File.ReadAllText(Path.Combine(Src, "stub", "test-root", "root.puck"));
        var key = Convert.FromHexString(Releases.Root);
        Assert.True(test.Contains(string.Join(", ", key), StringComparison.Ordinal), "the test root module holds the public test root");
        Assert.True(!ReleaseFiles(platform).Any(f => f.Contains("test-root", StringComparison.Ordinal)), "a release link's sources leave the test root out");
        if (File.Exists(release)) {
            Assert.True(!File.ReadAllText(release).Contains(string.Join(", ", key), StringComparison.Ordinal), "src/stub/root.puck is the owner's root, never the test root");
            return;
        }
        var root = Src;
        var c = new Session().Compile([.. ReleaseFiles(platform).Select(f => new Source(Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText(f)))], false);
        Assert.True(!c.Succeeded && c.Diagnostics.Any(d => d.Code == "N004" && d.ToString().Contains("Root", StringComparison.Ordinal)), "without the owner's root a release link is refused: no module is named 'Root'");
    }

    /// <summary>The stub's HostTable interface hash is Formats' (spec/abi.md §5), so a node built against it accepts the table (ABI01).</summary>
    [Law("stub/host-interface")]
    public static void HostInterface() {
        var text = File.ReadAllText(Path.Combine(Src, "stub", "host.puck"));
        var m = Regex.Match(text, @"const interface: \[u8; 32\] = \(([^)]*)\)");
        Assert.True(m.Success, "host.puck declares the interface hash as a table");
        var bytes = m.Groups[1].Value.Split(',').Select(s => byte.Parse(s.Trim(), System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        Assert.Bytes(HostTable.InterfaceHash.Bytes, bytes, "the HostTable v1 interface hash in host.puck");
    }

    /// <summary>
    /// The stub links for both platforms from the same modules but its os, and imports only from what the OS ships: kernel32,
    /// ws2_32, bcrypt, the synchronization API set (WaitOnAddress) and winmm (timeBeginPeriod, without which a wait of 4 ms
    /// takes 16: os-win/waits) on Windows, libc on Linux. No .NET and no other C runtime.
    /// </summary>
    [Law("stub/links", Most = 112)]  // both stubs linked and compared
    public static void Links() {
        foreach (var (platform, libraries) in new[] { (ExecutablePlatform.Windows, "api-ms-win-core-synch-l1-2-0.dll bcrypt.dll kernel32.dll winmm.dll ws2_32.dll"), (ExecutablePlatform.Linux, "libc.so.6") }) {
            var root = Src;
            var c = new Session().Compile([.. StubFiles(platform).Select(f => new Source(Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText(f)))], false);
            Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
            var image = Builder.Executable(c.Modules["Stub"], c.Modules, platform);
            Assert.Equal(libraries, string.Join(' ', image.Imports.Select(i => i.Library).Distinct().Order(StringComparer.Ordinal)), $"the {platform} stub's libraries");
            var bytes = platform == ExecutablePlatform.Windows ? PeWriter.Write(image) : ElfWriter.Write(image);
            Assert.True(bytes.Length is > 0 and < 1 << 20, $"the {platform} stub is {bytes.Length} bytes");
        }
    }

    const string Hello = """
        module Hello
        export fn run(host: Host, arena: ptr, boot: ptr) -> u32 {
          host.log("hello from a mapped module, through the HostTable", length("hello from a mapped module, through the HostTable"))
          return 0
        }
        """;

    /// <summary>Slice step 1: the stub stores a hello image, reads it back verified, maps it and runs it; it prints through the HostTable.</summary>
    [Law("stub/step1-hello", Slow = true)]
    public static void Step1Hello() {
        var image = ImageOf(Compile(Hello), "Hello");
        var name = Hex(Digest.Of(image));
        var dir = Fresh("hello");
        var store = Path.Combine(dir, "store");
        var file = Path.Combine(dir, "hello.pkm");
        File.WriteAllBytes(file, image);
        Says(Run("put", store, file), 0, $"put {name} {image.Length}\n", "puck put");
        Assert.Bytes(image, File.ReadAllBytes(Path.Combine(store, "objects", name)), "the stored object");
        Assert.Equal(0, Directory.GetFiles(Path.Combine(store, "tmp")).Length, "put leaves nothing in tmp");
        Says(Run("get", store, name), 0, $"object {name} {image.Length} verified\n", "puck get");
        Says(Run("image", store, name), 0, "hello from a mapped module, through the HostTable\n", "puck image");
    }

    internal static readonly LayoutDescriptor Empty = new(LayoutRule.State, new StructType());

    /// <summary>A node plan: entry block 1 at arena offset 64 runs code entry 0's export run.</summary>
    static Plan NodePlan(Seq<CodeEntry> code, uint runOrdinal) => NodePlan(code, runOrdinal, Os);

    internal static Plan NodePlan(Seq<CodeEntry> code, uint runOrdinal, PlanOs os) {
        var blocks = new Block[] {
            new("_world", Seq<string>.Empty, Empty.Hash, 0, 0, Block.None, Block.None, Block.None, Seq<uint>.Empty, Seq<uint>.Empty),
            new("node", Seq<string>.Empty, Empty.Hash, 64, 64, 0, Block.None, Block.None, Seq<uint>.Empty, Seq<uint>.Empty),
        };
        var budget = new Budget(0, 0, 0, 0, 0, 0, 64 * 1024, 0, Seq<TimeTarget>.Empty) {
            MaxWorlds = 16,
            MaxRetiring = 2,
            Pools = new NodePool[] { new("code", 16 << 20), new("scratch", 4 << 20) },
        };
        return new Plan(PlanKind.Node, os, "node", 60, 4096, 1, runOrdinal, code, blocks, new uint[] { 1 }, Seq<Copy>.Empty,
            Seq<Seat>.Empty, Seq<Port>.Empty, Seq<PlanExport>.Empty, Seq<MigrationEntry>.Empty, 0, Seq<Copy>.Empty, Seq<TargetProgram>.Empty, budget);
    }

    internal static string Table(Digest d) => string.Join(", ", d.Bytes.ToArray());

    /// <summary>
    /// Two node plans: the first's run calls Lib through a function slot, counts in its data cell, marks its arena block,
    /// keeps its boot record in the store (host.store), names the second (host.next) and returns 1; the second's finds the
    /// block kept and keeps its own boot record.
    /// </summary>
    sealed class Nodes {
        public required byte[] First, Second, Lib, FirstImage, SecondImage, LibImage;
        public required Plan FirstPlan;
        public required Func<Digest, Pkm> Images;
        public Digest FirstName => Digest.Of(First);
        public Digest SecondName => Digest.Of(Second);

        public static Nodes Make() {
            var second = Compile("""
                module Second
                export fn run(host: Host, arena: ptr, boot: ptr) -> u32 {
                  host.log("second: run", length("second: run"))
                  if load(u64, arena) == 0x5EED { host.log("second: arena block kept", length("second: arena block kept")) }
                  let digest = stack(32)
                  host.store(boot, u64(load(u32, boot + 4)), digest)
                  return 0
                }
                """);
            var secondImage = ImageOf(second, "Second");
            var secondPlan = NodePlan(new[] { new CodeEntry(Digest.Of(secondImage), Seq<CodeSlot>.Empty) }, 0).Encode();
            var first = Compile($$"""
                module Lib
                export fn answer() -> u32 { return 42 }

                module First
                import Lib
                cell calls
                const second: [u8; 32] = ({{Table(Digest.Of(secondPlan))}})
                export fn run(host: Host, arena: ptr, boot: ptr) -> u32 {
                  host.log("first: run", length("first: run"))
                  if Lib.answer() == 42 { host.log("first: Lib answered through its slot", length("first: Lib answered through its slot")) }
                  store(u32, address(calls), wrap(load(u32, address(calls)) + 1))
                  if load(u32, address(calls)) == 1 { host.log("first: its data cell counts", length("first: its data cell counts")) }
                  if load(u64, arena) == 0 { host.log("first: arena block zeroed", length("first: arena block zeroed")) }
                  store(u64, arena, 0x5EED)
                  let digest = stack(32)
                  host.store(boot, u64(load(u32, boot + 4)), digest)
                  host.next(address(second))
                  return 1
                }
                """);
            var firstImage = ImageOf(first, "First");
            var libImage = ImageOf(first, "Lib");
            Assert.Equal(1, first.Modules["First"].Code!.Exports.Count, "First exports run only, at ordinal 0");
            var plan = NodePlan(new[] {
                new CodeEntry(Digest.Of(firstImage), new[] { new CodeSlot(1, 0), CodeSlot.DataCell }),
                new CodeEntry(Digest.Of(libImage), Seq<CodeSlot>.Empty),
            }, 0);
            var images = new Dictionary<Digest, Pkm> {
                [Digest.Of(firstImage)] = Pkm.Decode(firstImage), [Digest.Of(libImage)] = Pkm.Decode(libImage), [Digest.Of(secondImage)] = Pkm.Decode(secondImage),
            };
            Binding.Check(plan, d => images[d]);
            return new Nodes {
                First = plan.Encode(), Second = secondPlan, Lib = libImage, FirstImage = firstImage, SecondImage = secondImage, LibImage = libImage,
                FirstPlan = plan, Images = d => images[d],
            };
        }

        public void PutAll(string store) {
            foreach (var b in new[] { First, Second, FirstImage, SecondImage, LibImage }) {
                Put(store, b);
            }
        }
    }

    const string Ran2 = "first: run\nfirst: Lib answered through its slot\nfirst: its data cell counts\nfirst: arena block zeroed\nsecond: run\nsecond: arena block kept\n";

    /// <summary>The boot records the nodes kept with host.store: every object the store holds that the law did not put.</summary>
    static List<Boot> Kept(string store, IEnumerable<byte[]> put) {
        var known = put.Select(b => Hex(Digest.Of(b))).ToHashSet();
        return [.. Directory.GetFiles(Path.Combine(store, "objects")).Where(f => !known.Contains(Path.GetFileName(f))).Select(f => Boot.Decode(File.ReadAllBytes(f)))];
    }

    /// <summary>
    /// Slice step 1, the node's entry from a plan: the stub maps a node plan whose images it finds by hash, binds a function
    /// slot and a data cell, calls run(host, arena, boot) with arena the entry block, and on 1 swaps to the plan host.next
    /// named, the block kept, each run given its boot record (spec/abi.md §1, read back with Formats' Boot).
    /// </summary>
    [Law("stub/step1-plan", Slow = true)]
    public static void Step1Plan() {
        var n = Nodes.Make();
        var store = Path.Combine(Fresh("plan"), "store");
        n.PutAll(store);
        Says(Run("plan", store, Hex(n.FirstName)), 0, Ran2, "puck plan");
        var boots = Kept(store, [n.First, n.Second, n.FirstImage, n.SecondImage, n.LibImage]);
        Assert.Equal(2, boots.Count, "two boot records kept, one per run");
        var first = boots.Single(b => b.NodePlan == n.FirstName);
        var second = boots.Single(b => b.NodePlan == n.SecondName);
        Assert.Equal(BootReason.Fresh, first.Reason, "the first run's reason");
        Assert.Equal(BootReason.Switch, second.Reason, "after run returned 1, the switch");
        Assert.Equal(0u, first.RunOrdinal, "the plan's run ordinal");
        Assert.Equal(0, first.Worlds.Count + second.Worlds.Count, "a plan run by hash has no worlds");
    }

    /// <summary>
    /// The launch a player's machine makes: the install record names the accepted manifest, whose node line names the
    /// plan; the boot record carries the manifest's name and sequence, and each world the record keeps with the plan the
    /// manifest gives its family (spec/release.md §4).
    /// </summary>
    [Law("stub/launch", Slow = true)]
    public static void Launch() {
        var n = Nodes.Make();
        var store = Path.Combine(Fresh("launch"), "store");
        n.PutAll(store);
        var world = Encoding.ASCII.GetBytes("a world plan the stub only names");
        var worldPlan = Digest.Of(world);
        var worldId = Digest.Of(Encoding.ASCII.GetBytes("a WorldId kept from genesis"));
        var platform = Windows ? "win" : "linux";
        var zero = new string('0', 64);
        var manifest = Encoding.ASCII.GetBytes($"puck-release 1\nchannel test\nsequence 7\nparent {zero}\nstub linux {zero} 0\nstub win {zero} 0\nnode {platform} {Hex(n.FirstName)} {n.First.Length}\nworld slice {Hex(worldPlan)} {world.Length}\nsigner {zero}\nsignature ecdsa-p384-sha384 {new string('0', 192)}\n");
        Put(store, manifest);
        var name = Digest.Of(manifest);
        Says(Run("run", store), 1, "refused: there is no install record in the store\n", "no install record");
        File.WriteAllText(Path.Combine(store, "install"), InstallRecord.Sealed("puck-install 2\n"));
        Says(Run("run", store), 1, "refused REL17: install record line 1 must be 'puck-install 1'\n", "a record of another version");
        var head = $"puck-install 1\nchannel test\nactive {Hex(Digest.Of("the active stub"u8.ToArray()))}\nprevious {zero}\ntrial {zero}\nattempts 0\nmanifest {Hex(name)}\nsequence 7\n";
        var put = new List<byte[]> { n.First, n.Second, n.FirstImage, n.SecondImage, n.LibImage, manifest };

        // A world the record keeps: its WorldId goes into the boot record as it is, and nothing is drawn.
        var nonce = "00112233445566778899aabbccddeeff";
        File.WriteAllText(Path.Combine(store, "install"), InstallRecord.Sealed(head + $"world slice {nonce} {Hex(worldId)}\n"));
        Says(Run("run", store), 0, Ran2, "puck run, with the world in the record");
        var boots = Kept(store, put);
        var first = boots.Single(b => b.NodePlan == n.FirstName);
        Assert.Equal(7ul, first.Sequence, "the accepted manifest's sequence");
        Assert.Equal(name, first.Manifest, "the accepted manifest's name");
        Assert.Equal(BootReason.Restart, first.Reason, "a record that keeps its worlds: the stub started again");
        Assert.Equal(1, first.Worlds.Count, "the record's one world");
        Assert.Equal(("slice", worldPlan, worldId, Digest.Zero), (first.Worlds[0].Family, first.Worlds[0].Plan, first.Worlds[0].World, first.Worlds[0].Recording), "its family, plan, WorldId and no recording");
        Assert.Equal(BootReason.Switch, boots.Single(b => b.NodePlan == n.SecondName).Reason, "the swap");
        Assert.Equal(InstallRecord.Sealed(head + $"world slice {nonce} {Hex(worldId)}\n"), File.ReadAllText(Path.Combine(store, "install")), "the record as it was");

        // Genesis: the manifest's family has no line, so the stub draws a nonce, computes the WorldId under its compiled-in
        // root (spec/input.md §1) and writes the line before it calls run (spec/release.md §4).
        foreach (var f in Directory.GetFiles(Path.Combine(store, "objects")).Where(f => !put.Select(b => Hex(Digest.Of(b))).Contains(Path.GetFileName(f)))) {
            File.Delete(f);
        }
        File.WriteAllText(Path.Combine(store, "install"), InstallRecord.Sealed(head));
        Says(Run("run", store), 0, Ran2, "puck run, at genesis");
        var record = File.ReadAllText(Path.Combine(store, "install"));
        var parsed = InstallRecord.Parse(record);
        Assert.Equal(record, parsed.Text, "the rewritten record is canonical as Formats writes it");
        Assert.True(record.StartsWith(head, StringComparison.Ordinal) && parsed.Worlds.Count == 1 && parsed.Worlds[0].Family == "slice", $"the record gains the world's line: {record}");
        var owner = Digest.Of(Convert.FromHexString(Releases.Root));
        var genesis = WorldId.Make(owner, "slice", Convert.FromHexString(parsed.Worlds[0].Nonce));
        Assert.Equal(genesis, parsed.Worlds[0].World, "WorldId = SHA-256(tag(puck.world.v1) ‖ owner ‖ family ‖ nonce), owner the stub's root (Formats' WorldId)");
        var born = Kept(store, put).Single(b => b.NodePlan == n.FirstName);
        Assert.Equal(BootReason.Fresh, born.Reason, "the first node of this install");
        Assert.Equal(genesis, born.Worlds.Single().World, "the boot record carries the new WorldId");
        File.WriteAllText(Path.Combine(store, "install"), InstallRecord.Sealed(head + "world slice 00112233 " + Hex(worldId) + "\n"));
        var shortNonce = Run("run", store);
        Assert.True(shortNonce.Exit == 1 && shortNonce.Output.StartsWith("refused REL17: the install record is over 53312 bytes", StringComparison.Ordinal), $"a nonce of the wrong length: {shortNonce.Exit}, {shortNonce.Output}");
    }

    /// <summary>Two plans, the second named by the first's host.next: compiled, planned, put in a fresh store.</summary>
    static (string Store, Digest First) Pair(string name, Func<Digest, string> first, string firstModule, Seq<CodeSlot> firstSlots, string second, string secondModule, Seq<CodeSlot> secondSlots, uint run, uint worker) {
        var s = Compile(second);
        var secondImage = ImageOf(s, secondModule);
        var secondPlan = NodePlan(new[] { new CodeEntry(Digest.Of(secondImage), secondSlots) }, run).Encode();
        var f = Compile(first(Digest.Of(secondPlan)));
        var firstImage = ImageOf(f, firstModule);
        var firstPlan = NodePlan(new[] { new CodeEntry(Digest.Of(firstImage), firstSlots) }, run);
        foreach (var (c, m) in new[] { (f, firstModule), (s, secondModule) }) {
            var exports = c.Modules[m].Code!.Exports;
            Assert.Equal(Signature.Parse("fn(ptr,ptr,ptr)->u32").Hash, exports[(int)run].Signature, $"{m}'s run is export {run}");
            if (worker != uint.MaxValue) {
                Assert.Equal(Signature.Parse("fn(ptr,ptr,u64)->u32").Hash, exports[(int)worker].Signature, $"{m}'s worker is export {worker}");
            }
        }
        var images = new Dictionary<Digest, Pkm> { [Digest.Of(firstImage)] = Pkm.Decode(firstImage) };
        Binding.Check(firstPlan, d => images[d]);
        var store = Path.Combine(Fresh(name), "store");
        foreach (var b in new[] { firstPlan.Encode(), secondPlan, firstImage, secondImage }) {
            Put(store, b);
        }
        return (store, Digest.Of(firstPlan.Encode()));
    }

    /// <summary>
    /// Gates (spec/abi.md §6): a node registers gate 3 on its own function and calls the address it is given in the
    /// platform's C convention, as the OS would; a gate with no target gives its closed value; index 64 and seven
    /// arguments are refused. Across the swap the old node's gate is closed, and the new node reopens it at the same
    /// address with its own target.
    /// </summary>
    [Law("stub/gates", Slow = true)]
    public static void Gates() {
        var (store, first) = Pair("gates", second => $$"""
            module GateFirst
            foreign c { fn two(a: u64, b: u64) -> u64 }
            const second: [u8; 32] = ({{Table(second)}})
            fn sum(a: u64, b: u64) -> u64 { return wrap(a + b) }
            export fn run(host: Host, arena: ptr, boot: ptr) -> u32 {
              let g = host.gate(3, 0x102, address(sum), 7)
              if u64(g) != 0 and two(g, 40, 2) == 42 { host.log("first: gate 3 called its target", length("first: gate 3 called its target")) }
              let closed = host.gate(4, 0x102, null, 9)
              if u64(closed) != 0 and two(closed, 40, 2) == 9 { host.log("first: a gate with no target gives its closed value", length("first: a gate with no target gives its closed value")) }
              if u64(host.gate(64, 0x100, address(sum), 0)) == 0 and u64(host.gate(5, 0x107, address(sum), 0)) == 0 { host.log("first: gate 64 and seven arguments are refused", length("first: gate 64 and seven arguments are refused")) }
              store(u64, arena, u64(g))
              host.next(address(second))
              return 1
            }
            """, "GateFirst", new[] { CodeSlot.PlatformThunk }, """
            module GateSecond
            foreign c { fn two(a: u64, b: u64) -> u64 }
            fn product(a: u64, b: u64) -> u64 { return wrap(a * b) }
            export fn run(host: Host, arena: ptr, boot: ptr) -> u32 {
              let kept = ptr(load(u64, arena))
              if two(kept, 40, 2) == 7 { host.log("second: the old node's gate is closed after the swap", length("second: the old node's gate is closed after the swap")) }
              let g = host.gate(3, 0x102, address(product), 7)
              if u64(g) == u64(kept) and two(g, 40, 2) == 80 { host.log("second: gate 3 reopened at its address with the new target", length("second: gate 3 reopened at its address with the new target")) }
              return 0
            }
            """, "GateSecond", new[] { CodeSlot.PlatformThunk }, 0, uint.MaxValue);
        Says(Run("plan", store, Hex(first)), 0, "first: gate 3 called its target\nfirst: a gate with no target gives its closed value\nfirst: gate 64 and seven arguments are refused\nsecond: the old node's gate is closed after the swap\nsecond: gate 3 reopened at its address with the new target\n", "puck plan");
    }

    /// <summary>
    /// Park (spec/abi.md §6): two core threads run the node's worker export and park; run returns 1 once both have; the
    /// stub swaps with them parked in its own loop and calls the same ordinal in the new node, whose run sees both resume.
    /// </summary>
    [Law("stub/park", Slow = true)]
    public static void Park() {
        var (store, first) = Pair("park", second => $$"""
            module ParkFirst
            const second: [u8; 32] = ({{Table(second)}})
            export fn run(host: Host, arena: ptr, boot: ptr) -> u32 {
              if host.thread(1, 1, 65536) == 0 or host.thread(1, 2, 65536) == 0 { return 9 }
              for i in 0..1000 {
                let n = add(u32, arena + 16, 0)
                if n >= 2 { break }
                host.wait(arena + 16, n, 10000000)
              }
              if add(u32, arena + 16, 0) == 2 { host.log("first: two workers ran and parked", length("first: two workers ran and parked")) }
              host.next(address(second))
              return 1
            }
            export fn worker(host: Host, arena: ptr, argument: u64) -> u32 {
              add(u32, arena + 16, 1)
              host.wake(arena + 16, 0xFFFFFFFF)
              return 1
            }
            """, "ParkFirst", Seq<CodeSlot>.Empty, """
            module ParkSecond
            export fn run(host: Host, arena: ptr, boot: ptr) -> u32 {
              for i in 0..1000 {
                let n = add(u32, arena + 20, 0)
                if n >= 2 { break }
                host.wait(arena + 20, n, 10000000)
              }
              if add(u32, arena + 20, 0) == 2 { host.log("second: both workers resumed by the same ordinal", length("second: both workers resumed by the same ordinal")) }
              return 0
            }
            export fn worker(host: Host, arena: ptr, argument: u64) -> u32 {
              add(u32, arena + 20, 1)
              host.wake(arena + 20, 0xFFFFFFFF)
              return 0
            }
            """, "ParkSecond", Seq<CodeSlot>.Empty, 0, 1);
        Says(Run("plan", store, Hex(first)), 0, "first: two workers ran and parked\nsecond: both workers resumed by the same ordinal\n", "puck plan");
    }

    /// <summary>
    /// host.map and host.export from the node (spec/abi.md §5, entries 7 to 9): a world plan (kind 1, os 0) maps; an
    /// instance's export is found through its block's code entry, not by its index as an entry; unmap retires it.
    /// </summary>
    [Law("stub/host-map", Slow = true)]
    public static void HostMap() {
        var a = Compile("module WorldA\nexport fn seven() -> u32 {\n  let s = stack(64)\n  store(u32, s, 7)\n  return load(u32, s)\n}\n");
        var b = Compile("module WorldB\nexport fn eight() -> u32 { return 8 }\n");
        var (imageA, imageB) = (ImageOf(a, "WorldA"), ImageOf(b, "WorldB"));
        var world = WorldPlan(imageA, imageB);
        var node = Compile($$"""
            module MapNode
            foreign puck { fn probe() -> u32 }
            const world: [u8; 32] = ({{Table(Digest.Of(world))}})
            export fn run(host: Host, arena: ptr, boot: ptr) -> u32 {
              let handle = stack(8)
              if host.map(address(world), handle) != 0 {
                host.log("node: map refused", length("node: map refused"))
                return 0
              }
              host.log("node: mapped the world plan", length("node: mapped the world plan"))
              let seven = host.export(load(u64, handle), 2, 0)
              let eight = host.export(load(u64, handle), 1, 0)
              if u64(seven) != 0 and probe(seven) == 7 { host.log("node: instance 2 is code entry 0", length("node: instance 2 is code entry 0")) }
              if u64(eight) != 0 and probe(eight) == 8 { host.log("node: instance 1 is code entry 1", length("node: instance 1 is code entry 1")) }
              if u64(host.export(load(u64, handle), 0, 0)) == 0 and u64(host.export(load(u64, handle), 3, 0)) == 0 { host.log("node: the world block and instance 3 have no export", length("node: the world block and instance 3 have no export")) }
              host.unmap(load(u64, handle))
              host.log("node: unmapped", length("node: unmapped"))
              return 0
            }
            """);
        var nodeImage = ImageOf(node, "MapNode");
        var plan = NodePlan(new[] { new CodeEntry(Digest.Of(nodeImage), Seq<CodeSlot>.Empty) }, 0).Encode();
        var store = Path.Combine(Fresh("host-map"), "store");
        foreach (var x in new[] { imageA, imageB, world, nodeImage, plan }) {
            Put(store, x);
        }
        Says(Run("plan", store, Hex(Digest.Of(plan))), 0, "node: mapped the world plan\nnode: instance 2 is code entry 0\nnode: instance 1 is code entry 1\nnode: the world block and instance 3 have no export\nnode: unmapped\n", "puck plan");
    }

    /// <summary>A world plan of two code entries whose instances name them crosswise: instance 1 is entry 1, instance 2 entry 0.</summary>
    internal static byte[] WorldPlan(byte[] imageA, byte[] imageB) {
        var blocks = new Block[] {
            new("_world", Seq<string>.Empty, Empty.Hash, 0, 0, Block.None, Block.None, Block.None, Seq<uint>.Empty, Seq<uint>.Empty),
            new("b", Seq<string>.Empty, Empty.Hash, 64, 64, 1, Block.None, Block.None, Seq<uint>.Empty, Seq<uint>.Empty),
            new("a", Seq<string>.Empty, Empty.Hash, 128, 64, 0, Block.None, Block.None, Seq<uint>.Empty, Seq<uint>.Empty),
        };
        var budget = new Budget(0, 0, 0, 0, 0, 0, 64 * 1024, 0, Seq<TimeTarget>.Empty);
        return new Plan(PlanKind.World, PlanOs.Any, "probe", 60, 4096, Block.None, Block.None,
            new[] { new CodeEntry(Digest.Of(imageA), Seq<CodeSlot>.Empty), new CodeEntry(Digest.Of(imageB), Seq<CodeSlot>.Empty) }, blocks, new uint[] { 1, 2 },
            Seq<Copy>.Empty, Seq<Seat>.Empty, Seq<Port>.Empty, Seq<PlanExport>.Empty, Seq<MigrationEntry>.Empty, 0, Seq<Copy>.Empty, Seq<TargetProgram>.Empty, budget).Encode();
    }

    /// <summary>
    /// Unmapping deletes a binding's unwind rows before its pages go (spec/image.md §7): 'puck map' maps a plan, counts the
    /// rows Windows finds for its functions, unmaps it and counts again. Linux registers none (frame pointers serve).
    /// </summary>
    [Law("stub/unmap-unwind", Slow = true)]
    public static void UnmapUnwind() {
        var a = Compile("module WorldA\nexport fn seven() -> u32 {\n  let s = stack(64)\n  store(u32, s, 7)\n  return load(u32, s)\n}\n");
        var b = Compile("module WorldB\nexport fn eight() -> u32 { return 8 }\n");
        var (imageA, imageB) = (ImageOf(a, "WorldA"), ImageOf(b, "WorldB"));
        var world = WorldPlan(imageA, imageB);
        var store = Path.Combine(Fresh("unmap-unwind"), "store");
        foreach (var x in new[] { imageA, imageB, world }) {
            Put(store, x);
        }
        var rows = Pkm.Decode(imageA).UnwindCount + Pkm.Decode(imageB).UnwindCount;
        Assert.True(rows > 0, "WorldA's seven has a frame, so its image has an unwind row");
        Says(Run("map", store, Hex(Digest.Of(world))), 0, $"mapped 2 entries, {(Windows ? rows : 0)} unwind rows found\nunmapped, 0 unwind rows found\n", "puck map");
    }

    /// <summary>
    /// The node's pools (spec/budget.md §5, abi.md §5 entries 10 to 13): reserve gives address space, commit makes pages
    /// usable, decommit returns them so they come back zeroed, and after seal reserve gives 0.
    /// </summary>
    [Law("stub/pools", Slow = true)]
    public static void Pools() {
        var node = Compile("""
            module PoolNode
            export fn run(host: Host, arena: ptr, boot: ptr) -> u32 {
              let pool = host.reserve(1, 4194304)
              if u64(pool) == 0 { return 9 }
              if host.commit(pool, 65536) != 0 { return 8 }
              store(u64, pool + 4096, 0x1234)
              if load(u64, pool + 4096) == 0x1234 { host.log("node: committed pages hold what is stored", length("node: committed pages hold what is stored")) }
              host.decommit(pool, 65536)
              if host.commit(pool, 65536) == 0 and load(u64, pool + 4096) == 0 { host.log("node: decommitted pages come back zeroed", length("node: decommitted pages come back zeroed")) }
              host.seal()
              if u64(host.reserve(1, 4096)) == 0 { host.log("node: reserve after seal gives 0", length("node: reserve after seal gives 0")) }
              return 0
            }
            """);
        var image = ImageOf(node, "PoolNode");
        var plan = NodePlan(new[] { new CodeEntry(Digest.Of(image), Seq<CodeSlot>.Empty) }, 0).Encode();
        var store = Path.Combine(Fresh("pools"), "store");
        Put(store, image);
        Put(store, plan);
        Says(Run("plan", store, Hex(Digest.Of(plan))), 0, "node: committed pages hold what is stored\nnode: decommitted pages come back zeroed\nnode: reserve after seal gives 0\n", "puck plan");
    }

    /// <summary>
    /// Retirement (spec/abi.md §6, image.md §7): a plan the node unmaps stays mapped until every stub thread has been
    /// quiescent since; a worker that goes on calling the retired plan's code until it calls quiescent is never cut off.
    /// </summary>
    [Law("stub/retire", Slow = true)]
    public static void Retire() {
        var a = Compile("module WorldA\nexport fn seven() -> u32 {\n  let s = stack(64)\n  store(u32, s, 7)\n  return load(u32, s)\n}\n");
        var b = Compile("module WorldB\nexport fn eight() -> u32 { return 8 }\n");
        var (imageA, imageB) = (ImageOf(a, "WorldA"), ImageOf(b, "WorldB"));
        var world = WorldPlan(imageA, imageB);
        var node = Compile($$"""
            module RetireNode
            foreign puck { fn probe() -> u32 }
            const world: [u8; 32] = ({{Table(Digest.Of(world))}})
            export fn run(host: Host, arena: ptr, boot: ptr) -> u32 {
              let handle = stack(8)
              if host.map(address(world), handle) != 0 { return 9 }
              store(u64, arena + 32, u64(host.export(load(u64, handle), 2, 0)))
              if host.thread(1, 0, 65536) == 0 { return 8 }
              for i in 0..10000 {
                let n = add(u32, arena + 40, 0)
                if n >= 1000 { break }
                host.wait(arena + 40, n, 1000000)
              }
              host.unmap(load(u64, handle))
              exchange(u32, arena + 44, 1)
              for i in 0..10000 {
                if add(u32, arena + 48, 0) == 1 { break }
                host.wait(arena + 48, 0, 1000000)
              }
              if add(u32, arena + 48, 0) == 1 { host.log("node: the worker kept calling the retired plan until it was quiescent", length("node: the worker kept calling the retired plan until it was quiescent")) }
              let text = stack(32)
              hex(text, load(u64, arena + 32))
              host.log(text, 18)
              host.wait(arena + 56, 0, 2000000000)
              return 0
            }
            fn hex(out: ptr, value: u64) {
              store(u8, out, 48)
              store(u8, out + 1, 120)
              for i in 0..16 {
                let nibble = (value >> (60 - u64(i) * 4)) & 15
                store(u8, out + 2 + u64(i), u8(if nibble < 10 then 48 + nibble else 87 + nibble))
              }
            }
            export fn worker(host: Host, arena: ptr, argument: u64) -> u32 {
              let f = ptr(load(u64, arena + 32))
              var after: u32 = 0
              for i in 0..10000000 bound 10000000 {
                if probe(f) == 7 { add(u32, arena + 40, 1) }
                if add(u32, arena + 44, 0) == 1 {
                  after = wrap(after + 1)
                  if after >= 100000 { break }
                }
              }
              host.quiescent()
              exchange(u32, arena + 48, 1)
              host.wake(arena + 48, 0xFFFFFFFF)
              return 0
            }
            """);
        var nodeImage = ImageOf(node, "RetireNode");
        var plan = NodePlan(new[] { new CodeEntry(Digest.Of(nodeImage), Seq<CodeSlot>.Empty) }, 0).Encode();
        var store = Path.Combine(Fresh("retire"), "store");
        foreach (var x in new[] { imageA, imageB, world, nodeImage, plan }) {
            Put(store, x);
        }
        using var p = Start("plan", store, Hex(Digest.Of(plan)));
        Assert.Equal("node: the worker kept calling the retired plan until it was quiescent", p.StandardOutput.ReadLine(), "the deferral");
        var at = p.StandardOutput.ReadLine() ?? "";
        Assert.True(at.StartsWith("0x", StringComparison.Ordinal), $"the retired export's address: {at}");
        var committed = Committed(p, Convert.ToUInt64(at[2..], 16));
        var rest = p.StandardOutput.ReadToEnd();
        Assert.True(p.WaitForExit(30_000), "the node returned");
        Assert.Equal(0, p.ExitCode, "the exit code");
        Assert.Equal("", rest, "nothing more");
        Assert.True(!committed, "once the worker was quiescent and the next stub call returned, the retired plan's pages are not committed: reclaimed");
    }

    /// <summary>
    /// The count of retired plans that host.wait and host.quiescent read before they look for one to unmap (src/stub/host.puck, unmap):
    /// it covers every plan retired and not yet unmapped. With none retired a call does not search the slots; a plan some thread may
    /// still use stays and is counted; the call after that thread was quiescent unmaps it and the count is 0; and so it ends when
    /// plans are retired while other threads are in reclaim, where the count never falls below 0.
    /// </summary>
    [Law("stub/retired-count")]
    public static unsafe void RetiredCount() {
        var (a, b) = (Compile("module WorldA\nexport fn seven() -> u32 { return 7 }\n"), Compile("module WorldB\nexport fn eight() -> u32 { return 8 }\n"));
        var (imageA, imageB) = (ImageOf(a, "WorldA"), ImageOf(b, "WorldB"));
        var world = WorldPlan(imageA, imageB);
        using var store = new StoreDirectory();
        foreach (var x in new[] { imageA, imageB, world }) {
            store.Put(x);
        }
        using var stub = new StubCode(store.Path, 1 << 24);
        using var room = new Room(4096);
        var digest = room.At;
        Digest.Of(world).Bytes.CopyTo(new Span<byte>(digest, 32));
        var handle = (ulong*)(room.At + 64);
        // src/stub/host.puck, cell run: 24 the workers' records, 32 how many, 36 the count, 48 the epoch, 56 the retired plans
        var run = (byte*)stub.Cell("run");
        var worker = *(byte**)(run + 24);
        var list = *(ulong**)(run + 56);
        uint Count() => Volatile.Read(ref *(uint*)(run + 36));
        int Held() => Enumerable.Range(0, 256).Count(i => Volatile.Read(ref list[2 * i]) != 0);
        ulong Map() {
            Assert.Equal(0UL, stub.Host("map", (long)digest, (long)handle) & 0xFFFFFFFF, "the plan maps");
            return *handle;
        }
        var quiescent = stub.Entry("quiescent");
        double Nanoseconds() {
            var best = double.MaxValue;
            for (var round = 0; round < 50; round++) {
                var from = Stopwatch.GetTimestamp();
                for (var i = 0; i < 200; i++) {
                    Enter.Puck(quiescent);
                }
                best = Math.Min(best, Stopwatch.GetElapsedTime(from).TotalNanoseconds / 200);
            }
            return best;
        }
        // a worker's record, running and of no thread that calls here: it holds what is retired after the epoch it saw
        *(uint*)(worker + 4) = 1;
        *(uint*)(run + 32) = 1;
        var idle = Nanoseconds();
        var plan = Map();
        stub.Host("unmap", (long)plan);
        var searching = Nanoseconds();
        Console.WriteLine($"retired-count: host.quiescent takes {idle:F0} ns with no plan retired and {searching:F0} ns with one held");
        Assert.True(idle < searching / 2, $"with no plan retired a call does not search: {idle:F0} ns, and {searching:F0} with one");
        Assert.Equal(1, Held(), "the worker may still use the plan, so it is not unmapped");
        Assert.Equal(1u, Count(), "and it is counted");
        Volatile.Write(ref *(ulong*)(worker + 16), *(ulong*)(run + 48));
        stub.Host("quiescent");
        Assert.Equal((0, 0u), (Held(), Count()), "the first call after the worker was quiescent unmaps it, and none is counted");
        stub.Host("unmap", (long)Map());
        Assert.Equal((1, 1u), (Held(), Count()), "the next plan waits for the worker again");
        Volatile.Write(ref *(ulong*)(worker + 16), ulong.MaxValue - 1);
        stub.Host("quiescent");
        stub.Host("unmap", (long)Map());
        Assert.Equal((0, 0u), (Held(), Count()), "a plan nobody may use is unmapped by the call that retires it");

        // Plans retired while two threads are in reclaim all the while and a third watches the count.
        (uint Least, uint Most, long Calls) Race(int plans, Action<int> between) {
            var (stop, least, most, calls) = (false, uint.MaxValue, 0u, 0L);
            var threads = Enumerable.Range(0, 2).Select(_ => new Thread(() => {
                while (!Volatile.Read(ref stop)) {
                    Enter.Puck(quiescent);
                    Interlocked.Increment(ref calls);
                }
            })).Append(new Thread(() => {
                while (!Volatile.Read(ref stop)) {
                    var n = Count();
                    (least, most) = (Math.Min(least, n), Math.Max(most, n));
                }
            })).ToList();
            threads.ForEach(t => t.Start());
            try {
                for (var i = 0; i < plans; i++) {
                    stub.Host("unmap", (long)Map());
                    between(i);
                }
            } finally {
                Volatile.Write(ref stop, true);
                threads.ForEach(t => t.Join());
            }
            return (least, most, calls);
        }
        // The worker is quiescent now and then, so plans wait and any of the three unmaps them.
        const int Plans = 2_000;
        Volatile.Write(ref *(ulong*)(worker + 16), *(ulong*)(run + 48));
        var waiting = Race(Plans, i => {
            if (i % 3 == 0) {
                Volatile.Write(ref *(ulong*)(worker + 16), Volatile.Read(ref *(ulong*)(run + 48)));
            }
        });
        Volatile.Write(ref *(ulong*)(worker + 16), *(ulong*)(run + 48));
        stub.Host("quiescent");
        Assert.Equal((0, 0u), (Held(), Count()), "every plan is unmapped, and none is counted");
        Assert.True(waiting.Most <= 256, $"the count never falls below 0: {waiting.Most}");
        // One plan is held throughout, by an epoch no thread reaches, so the count is never 0; the others are unmapped as soon as they are seen.
        stub.Host("unmap", (long)Map());
        var kept = Enumerable.Range(0, 256).Single(i => list[2 * i] != 0);
        var epoch = list[(2 * kept) + 1];
        Volatile.Write(ref list[(2 * kept) + 1], ulong.MaxValue);
        Volatile.Write(ref *(ulong*)(worker + 16), ulong.MaxValue - 1);
        var held = Race(Plans, _ => { });
        Console.WriteLine($"retired-count: {Plans} plans retired while two threads made {waiting.Calls} calls, at most {waiting.Most} counted at once; {Plans} more with one held, {held.Calls} calls, {held.Least} to {held.Most} counted");
        Assert.True(held.Least >= 1 && held.Most <= 256, $"the count is never below the plans held: {held.Least} to {held.Most}, with one held throughout");
        Assert.Equal((1, 1u), (Held(), Count()), "only the held plan is left");
        Volatile.Write(ref list[(2 * kept) + 1], epoch);
        stub.Host("quiescent");
        Assert.Equal((0, 0u), (Held(), Count()), "and it goes once nobody holds it");
    }

    /// <summary>Whether the page holding address is committed in process p: VirtualQueryEx on Windows, /proc/pid/maps on Linux.</summary>
    static bool Committed(Process p, ulong address) {
        if (OperatingSystem.IsWindows()) {
            Assert.True(VirtualQueryEx(p.Handle, (nint)address, out var info, (nuint)System.Runtime.InteropServices.Marshal.SizeOf<MemoryInfo>()) != 0, "VirtualQueryEx answered");
            return info.State == 0x1000;
        }
        foreach (var line in File.ReadLines($"/proc/{p.Id}/maps")) {
            var range = line.Split(' ')[0].Split('-');
            var (from, to) = (Convert.ToUInt64(range[0], 16), Convert.ToUInt64(range[1], 16));
            if (address >= from && address < to) {
                return line.Split(' ')[1] != "---p";
            }
        }
        return false;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct MemoryInfo {
        public nint BaseAddress, AllocationBase;
        public uint AllocationProtect;
        public ushort PartitionId;
        public nuint RegionSize;
        public uint State, Protect, Type;
    }

    [System.Runtime.InteropServices.LibraryImport("kernel32")]
    private static partial nuint VirtualQueryEx(nint process, nint address, out MemoryInfo info, nuint length);

    /// <summary>
    /// The node's pools hold what it may reserve (spec/budget.md §5, image.md §5 and §7): a pool no larger than the plan
    /// declares, reserved once, the code pool the stub's own; mapped bindings fill the code pool and no further, and 500
    /// maps and unmaps reuse its pages, so a long run's reservations stay inside the declared pools.
    /// </summary>
    [Law("stub/pools-bounded", Slow = true)]
    public static void PoolsBounded() {
        var a = Compile("module WorldA\nexport fn seven() -> u32 {\n  let s = stack(64)\n  store(u32, s, 7)\n  return load(u32, s)\n}\n");
        var b = Compile("module WorldB\nexport fn eight() -> u32 { return 8 }\n");
        var (imageA, imageB) = (ImageOf(a, "WorldA"), ImageOf(b, "WorldB"));
        var world = WorldPlan(imageA, imageB);
        var node = Compile($$"""
            module PoolsNode
            const world: [u8; 32] = ({{Table(Digest.Of(world))}})
            export fn run(host: Host, arena: ptr, boot: ptr) -> u32 {
              if u64(host.reserve(2, 8388608)) == 0 { host.log("node: no pool is larger than declared", length("node: no pool is larger than declared")) }
              if u64(host.reserve(2, 4194304)) != 0 { host.log("node: the scratch pool is reserved whole", length("node: the scratch pool is reserved whole")) }
              if u64(host.reserve(2, 4096)) == 0 { host.log("node: a pool is reserved once", length("node: a pool is reserved once")) }
              if u64(host.reserve(0, 4096)) == 0 { host.log("node: the code pool is the stub's", length("node: the code pool is the stub's")) }
              if u64(host.reserve(5, 4096)) == 0 { host.log("node: there is no sixth pool", length("node: there is no sixth pool")) }
              var held: u32 = 0
              var refusal: u32 = 0
              for i in 0..400 {
                refusal = host.map(address(world), arena + 64 + u64(i) * 8)
                if refusal != 0 { break }
                held = wrap(held + 1)
              }
              if held > 0 and held < 400 and refusal == 101 { host.log("node: mapped bindings fill the code pool and no further (101)", length("node: mapped bindings fill the code pool and no further (101)")) }
              for i in 0..held bound 400 {
                host.unmap(load(u64, arena + 64 + u64(i) * 8))
              }
              var again = true
              for i in 0..500 {
                if host.map(address(world), arena + 8) != 0 {
                  again = false
                  break
                }
                host.unmap(load(u64, arena + 8))
              }
              if again { host.log("node: 500 maps and unmaps reuse the code pool", length("node: 500 maps and unmaps reuse the code pool")) }
              return 0
            }
            """);
        var nodeImage = ImageOf(node, "PoolsNode");
        var budget = new Budget(0, 0, 0, 0, 0, 0, 64 * 1024, 0, Seq<TimeTarget>.Empty) {
            MaxWorlds = 16,
            MaxRetiring = 2,
            Pools = new NodePool[] { new("code", 1 << 20), new("gpu", 0), new("scratch", 4 << 20), new("staging", 0), new("worlds", 0) },
        };
        var plan = (NodePlan(new[] { new CodeEntry(Digest.Of(nodeImage), Seq<CodeSlot>.Empty) }, 0) with { Budget = budget }).Encode();
        var store = Path.Combine(Fresh("pools-bounded"), "store");
        foreach (var x in new[] { imageA, imageB, world, nodeImage, plan }) {
            Put(store, x);
        }
        Says(Run("plan", store, Hex(Digest.Of(plan))), 0, "node: no pool is larger than declared\nnode: the scratch pool is reserved whole\nnode: a pool is reserved once\nnode: the code pool is the stub's\nnode: there is no sixth pool\nnode: mapped bindings fill the code pool and no further (101)\nnode: 500 maps and unmaps reuse the code pool\n", "puck plan");
    }

    /// <summary>
    /// The stub reads release texts as Formats does (spec/release.md §1 and §2): every manifest and certificate vector,
    /// and changes to them (a CR, a tab, a trailing space, no final newline, an unknown platform, an object that is a role's,
    /// a zero r, a high s, a compressed key, channels out of order, a not-after with a leading zero), give the stub's
    /// verdict Formats' parser gives: the text's name, or the same REL refusal.
    /// </summary>
    [Law("stub/release-texts", Slow = true)]
    public static void ReleaseTexts() {
        var dir = Fresh("release-texts");
        var vectors = Path.Combine(Paths.Vectors, "release");
        var cases = new List<(string Name, string Text, bool Certificate)>();
        foreach (var f in Directory.GetFiles(vectors, "*.txt").Order(StringComparer.Ordinal)) {
            var text = File.ReadAllText(f);
            if (text.StartsWith("puck-release ", StringComparison.Ordinal) || text.StartsWith("puck-cert ", StringComparison.Ordinal)) {
                cases.Add((Path.GetFileName(f), text, text.StartsWith("puck-cert", StringComparison.Ordinal)));
            }
        }
        var m1 = File.ReadAllText(Path.Combine(vectors, "manifest-1.txt"));
        var cert = File.ReadAllText(Path.Combine(vectors, "certificate.txt"));
        string Line(string text, string prefix) => text.Split('\n').First(l => l.StartsWith(prefix, StringComparison.Ordinal));
        var signature = Line(m1, "signature ");
        var objectLine = Line(m1, "object ");
        var nodeLine = Line(m1, "node win ");
        var nodeHash = nodeLine.Split(' ')[2];
        cases.AddRange([
            ("a CR", m1.Replace("channel test\n", "channel test\r\n", StringComparison.Ordinal), false),
            ("a tab", m1.Replace("channel test", "channel\ttest", StringComparison.Ordinal), false),
            ("a trailing space", m1.Replace("channel test\n", "channel test \n", StringComparison.Ordinal), false),
            ("no final newline", m1[..^1], false),
            ("an unknown platform", m1.Replace("stub win ", "stub xbox ", StringComparison.Ordinal), false),
            ("an object that is a role's", m1.Replace(objectLine, $"object {nodeHash} 1\n{objectLine}"[..^0], StringComparison.Ordinal), false),
            ("a zero r", m1.Replace(signature, "signature ecdsa-p384-sha384 " + new string('0', 96) + signature[^96..], StringComparison.Ordinal), false),
            ("a family of 64 bytes", m1.Replace("world slice ", $"world {new string('a', 64)} ", StringComparison.Ordinal), false),
            ("a world with no family", m1.Replace("world slice ", "world  ", StringComparison.Ordinal), false),
            ("48 worlds", VectorFiles.WithWorlds(m1, 48), false),
            ("an extra line", m1 + "signer " + new string('0', 64) + "\n", false),
            ("a compressed key", cert.Replace("key ecdsa-p384-sha384 04", "key ecdsa-p384-sha384 02", StringComparison.Ordinal), true),
            ("a key off the curve", cert.Replace(Line(cert, "key ").Split(' ')[2], "04" + new string('0', 192), StringComparison.Ordinal), true),
            ("a root off the curve", cert.Replace(Line(cert, "root ").Split(' ')[2], "04" + new string('0', 190) + "01", StringComparison.Ordinal), true),
            ("channels out of order", cert.Replace("channels main,test", "channels test,main", StringComparison.Ordinal), true),
            ("a channel twice", cert.Replace("channels main,test", "channels main,main", StringComparison.Ordinal), true),
            ("a not-after with a leading zero", cert.Replace("not-after ", "not-after 0", StringComparison.Ordinal), true),
            ("a certificate's missing root", string.Join('\n', cert.Split('\n').Where(l => !l.StartsWith("root ", StringComparison.Ordinal))), true),
        ]);
        var file = Path.Combine(dir, "text");
        foreach (var (name, text, certificate) in cases) {
            Assert.True(name.EndsWith(".txt", StringComparison.Ordinal) || (text != m1 && text != cert), $"{name}: the change changed the text");
            File.WriteAllBytes(file, Encoding.Latin1.GetBytes(text));
            string want;
            try {
                want = certificate ? $"accepted {Certificate.Parse(text).Name}\n" : $"accepted {Manifest.Parse(text).Name}\n";
            } catch (Refusal r) {
                want = $"refused {r.Code}\n";
            }
            var got = Run(certificate ? "certificate" : "manifest", file);
            Assert.Equal(want, got.Output, $"{name}: the stub's verdict is Formats'");
        }
    }

    /// <summary>
    /// The stub's update (spec/release.md §3 to §5) against ChannelServer: 'puck run <store> <server>' accepts the next
    /// head, resumes an unchanged one, walks back two heads to the last verified, and refuses a head that goes back
    /// (REL16), a fork one or two ahead (REL15), a certificate of another root (REL11), another channel (REL12) or past
    /// its time (REL13), and a closure object whose bytes are not its line (PKM20), each time running the installed
    /// release with the record unchanged; a new stub for this platform is staged as the record's trial and the stub
    /// exits 2 for the selector. Signatures are the marked hole until std.crypto.
    /// </summary>
    [Law("stub/update", Slow = true)]
    public static void Update() => UpdateAsync().GetAwaiter().GetResult();

    static async Task UpdateAsync() {
        var dir = Fresh("update");
        var serverStore = new Channel.Store(Path.Combine(dir, "server"));
        await using var server = new ChannelServer(serverStore, Releases.Root, () => 1_800_000_000);
        var port = server.Start(new IPEndPoint(IPAddress.Loopback, 0)).Port;
        var at = $"127.0.0.1:{port}";
        await using var client = new ChannelClient("127.0.0.1", port);
        var publisher = new Publisher(client, "test", Releases.Cert, Releases.SignerSecret);
        var (mine, other) = Windows ? ("win", "linux") : ("linux", "win");
        var stub = Encoding.ASCII.GetBytes("the running stub");
        Release R(int k, byte[] myStub) {
            var image = ImageOf(Compile($"module Rel{k}\nexport fn run(host: Host, arena: ptr, boot: ptr) -> u32 {{\n  host.log(\"release {k}\", {("release " + k).Length})\n  return 0\n}}\n"), $"Rel{k}");
            var code = new[] { new CodeEntry(Digest.Of(image), Seq<CodeSlot>.Empty) };
            return new Release([(mine, myStub), (other, Encoding.ASCII.GetBytes("another platform's stub"))],
                [(mine, NodePlan(code, 0, Os).Encode()), (other, NodePlan(code, 0, Windows ? PlanOs.Linux : PlanOs.Windows).Encode())], [], [image]);
        }
        var m1 = await publisher.PublishAsync(R(1, stub));
        var store = Path.Combine(dir, "store");
        foreach (var f in Directory.GetFiles(Path.Combine(dir, "server", "objects"))) {
            Put(store, File.ReadAllBytes(f));
        }
        var zero = new string('0', 64);
        File.WriteAllText(Path.Combine(store, "install"), InstallRecord.Sealed($"puck-install 1\nchannel test\nactive {Hex(Digest.Of(stub))}\nprevious {zero}\ntrial {zero}\nattempts 0\nmanifest {Hex(m1.Name)}\nsequence 1\n"));
        InstallRecord Record() => InstallRecord.Parse(File.ReadAllText(Path.Combine(store, "install")));
        Says(Run("run", store), 0, "release 1\n", "the installed release, offline");

        var m2 = await publisher.PublishAsync(R(2, stub));
        Says(Run("run", store, at), 0, $"accepted head 2 {Hex(m2.Name)}\nrelease 2\n", "the next head");
        Assert.Equal((m2.Name, 2ul), (Record().Manifest, Record().Sequence), "the record names the accepted head");
        Says(Run("run", store, at), 0, "release 2\n", "an unchanged head: nothing to do");
        var m3 = await publisher.PublishAsync(R(3, stub));
        var m4 = await publisher.PublishAsync(R(4, stub));
        Says(Run("run", store, at), 0, $"accepted head 4 {Hex(m4.Name)}\nrelease 4\n", "two heads ahead: the walk back to 2");
        Assert.Equal((m4.Name, 4ul), (Record().Manifest, Record().Sequence), "the record names head 4");

        async Task Head(Manifest m) {
            await serverStore.PutAsync(Encoding.ASCII.GetBytes(m.Text));
            serverStore.WriteRecord("heads/test", Encoding.ASCII.GetBytes($"{m.Name}\n"), replace: true);
        }
        async Task Refused(string code, Manifest forged, string what) {
            await Head(forged);
            Says(Run("run", store, at), 0, $"refused {code}; running the installed release\nrelease 4\n", what);
            Assert.Equal((m4.Name, 4ul), (Record().Manifest, Record().Sequence), $"{what}: the record unchanged");
        }
        Manifest Signed(Release r, Manifest parent, Certificate cert, byte[] secret) {
            foreach (var p in r.Nodes.Select(n => n.Bytes).Concat(r.Objects).Append(Encoding.ASCII.GetBytes(cert.Text))) {
                serverStore.PutAsync(p).GetAwaiter().GetResult();
            }
            return Signatures.Sign(new Publisher(client, "test", cert, secret).Compose(r, parent), cert, secret);
        }
        await Refused("REL16", m3, "a head that goes back");
        var side = Signed(R(41, stub), m3, Releases.Cert, Releases.SignerSecret);
        var fork = Signed(R(5, stub), side, Releases.Cert, Releases.SignerSecret);
        await serverStore.PutAsync(Encoding.ASCII.GetBytes(side.Text));
        await Refused("REL15", fork, "a fork one ahead");
        await Refused("REL15", Signed(R(6, stub), fork, Releases.Cert, Releases.SignerSecret), "a fork two ahead");
        await Refused("REL11", Signed(R(5, stub), m4, ReleaseToolLaws.OwnerCert, Releases.SignerSecret), "a certificate of another root");
        Certificate Cert(string[] channels, ulong notAfter) => Certificate.Parse(Signatures.Sign(Certificate.Parse(
            new Certificate(Signatures.PublicKey(Releases.SignerSecret), channels, notAfter, Releases.Root, P384Signature.PlaceholderHex).Text), Releases.RootSecret).Text);
        await Refused("REL12", Signed(R(5, stub), m4, Cert(["main"], 1830297600), Releases.SignerSecret), "a certificate for another channel");
        await Refused("REL13", Signed(R(5, stub), m4, Cert(["test"], 1000), Releases.SignerSecret), "a certificate past its time");

        // The signatures (std.P384): another key's, one signed byte changed, a certificate its root did not sign.
        var r5a = R(5, stub);
        var good5 = Signed(r5a, m4, Releases.Cert, Releases.SignerSecret);
        var composed = new Publisher(client, "test", Releases.Cert, Releases.SignerSecret).Compose(r5a, m4);
        await Refused("REL14", composed with { Signature = Convert.ToHexStringLower(EcdsaP384.Sign(ReleaseToolLaws.OwnerSecret, Encoding.ASCII.GetBytes(composed.SigningInput))) }, "another key's signature");
        var nodeLine = good5.Text.Split('\n').First(l => l.StartsWith($"node {mine} ", StringComparison.Ordinal));
        var size = ulong.Parse(nodeLine.Split(' ')[3], System.Globalization.CultureInfo.InvariantCulture);
        await Refused("REL14", Manifest.Parse(good5.Text.Replace(nodeLine, nodeLine[..^nodeLine.Split(' ')[3].Length] + (size + 1), StringComparison.Ordinal)), "one signed byte changed");
        var unsignedCert = Certificate.Parse(new Certificate(Signatures.PublicKey(Releases.SignerSecret), new[] { "test" }, 1830297600, Releases.Root, P384Signature.PlaceholderHex).Text);
        var notByRoot = unsignedCert with { Signature = Convert.ToHexStringLower(EcdsaP384.Sign(ReleaseToolLaws.OwnerSecret, Encoding.ASCII.GetBytes(unsignedCert.SigningInput))) };
        await Refused("REL14", Signed(R(5, stub), m4, notByRoot, Releases.SignerSecret), "a certificate its root did not sign");

        // Encodings the server would not serve: a high-s twin and an r out of range, given by a server that answers once.
        var orderHex = "ffffffffffffffffffffffffffffffffffffffffffffffffc7634d81f4372ddf581a0db248b0a77aecec196accc52973";
        var order = BigInteger.Parse("0" + orderHex, System.Globalization.NumberStyles.HexNumber);
        var sHex = good5.Signature[96..];
        var twinS = (order - BigInteger.Parse("0" + sHex, System.Globalization.NumberStyles.HexNumber)).ToString("x96", System.Globalization.CultureInfo.InvariantCulture)[^96..];
        foreach (var (code, text, what) in new[] {
            ("REL19", good5.Text.Replace(sHex, twinS, StringComparison.Ordinal), "the signature's high-s twin"),
            ("REL20", good5.Text.Replace(good5.Signature[..96], orderHex, StringComparison.Ordinal), "an r out of range"),
        }) {
            var output = await Serve(_ => $"HTTP/1.1 200 OK\r\nETag: \"{Hex(Digest.Of(Encoding.ASCII.GetBytes(text)))}\"\r\nContent-Length: {text.Length}\r\n\r\n{text}", p => Run("run", store, $"127.0.0.1:{p}").Output);
            Assert.Equal($"refused {code}; running the installed release\nrelease 4\n", output, what);
            Assert.Equal((m4.Name, 4ul), (Record().Manifest, Record().Sequence), $"{what}: the record unchanged");
        }
        var r5 = R(5, stub);
        var m5 = Signed(r5, m4, Releases.Cert, Releases.SignerSecret);
        var image5 = Path.Combine(dir, "server", "objects", Hex(Digest.Of(r5.Objects[0])));
        var good = File.ReadAllBytes(image5);
        File.WriteAllBytes(image5, [.. good[..^1], (byte)(good[^1] ^ 1)]);
        await Refused("PKM20", m5, "a closure object whose bytes are not its line");
        File.WriteAllBytes(image5, good);
        await Head(m5);

        var newer = Encoding.ASCII.GetBytes("the next stub");
        var m6 = Signed(R(6, newer), m5, Releases.Cert, Releases.SignerSecret);
        foreach (var p in R(6, newer).Stubs.Select(s => s.Bytes)) {
            await serverStore.PutAsync(p);
        }
        await Head(m6);
        Says(Run("run", store, at), 2, $"accepted head 6 {Hex(m6.Name)}\nstaged stub {Hex(Digest.Of(newer))}; restarting into it\n", "a new stub for this platform");
        Assert.Bytes(newer, File.ReadAllBytes(Path.Combine(store, "stubs", Hex(Digest.Of(newer)), Windows ? "puck.exe" : "puck")), "the staged stub");
        var staged = Record();
        Assert.Equal(((m6.Name, 6ul), 4ul, Digest.Of(newer), 0), (staged.Tried!.Value, staged.Sequence, staged.Trial, staged.Attempts), "the record: the head as the release on trial, with its stub; the active stub's stays");
    }

    /// <summary>The selector for this machine, linked once by 'puckc link' as a person would.</summary>
    static readonly Shared<string> LinkedSelector = new("the selector, linked", () => {
        var dir = Fresh("selector-program");
        var path = Path.Combine(dir, Windows ? "selector.exe" : "selector");
        string[] args = ["link", Path.Combine(Src, "std"), Path.Combine(Src, "stub", "gates.puck"), Path.Combine(Src, "stub", "cas.puck"), Path.Combine(Src, "stub", "http.puck"),
            Path.Combine(Src, "stub", Windows ? "win" : "linux"), Path.Combine(Src, "selector"), .. Released("0.0.1.0", "Puck launcher"), "--out", path];
        Assert.Equal(0, Compiler.Program.Main(args), "puckc link of the selector");
        if (!OperatingSystem.IsWindows()) {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        return path;
    });

    /// <summary>The selector, where Windows Defender has not taken it: stub/defender reports that, and a law that needs the selector cannot be run.</summary>
    static string Selector {
        get {
            var path = LinkedSelector.Value;
            try {
                File.ReadAllBytes(path);
                return path;
            } catch (IOException e) when (Windows && (uint)e.HResult is 0x800700E1 or 0x80070002) {  // ERROR_VIRUS_INFECTED, or gone since it was linked
                throw Quarantined(e);
            }
        }
    }

    static LawFailure Quarantined(Exception e) => new($"not run: Defender quarantines the selector (Wacatac.B!ml, and .H!ml with a manifest and version): {e.Message}");

    static Process Launched(ProcessStartInfo start) {
        try {
            return Process.Start(start)!;
        } catch (System.ComponentModel.Win32Exception e) when (Windows && e.NativeErrorCode == 225) {
            throw Quarantined(e);
        }
    }

    static Ran Select(params string[] args) {
        var start = new ProcessStartInfo(Selector) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) {
            start.ArgumentList.Add(a);
        }
        using var p = Launched(start);
        var output = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(120_000)) {
            p.Kill(true);
            throw new LawFailure($"selector {string.Join(' ', args)} did not exit within two minutes");
        }
        return new Ran(p.ExitCode, output.GetAwaiter().GetResult());
    }

    /// <summary>A store installed at release 1 of a node whose run is given, with stubs/ holding the stubs given.</summary>
    static async Task<(string Store, Manifest M1, ChannelServer Server, string At)> Installed(string name, string run, string active, string trial, params (string Hex, byte[] Bytes)[] stubs) {
        var dir = Fresh(name);
        var serverStore = new Channel.Store(Path.Combine(dir, "server"));
        var server = new ChannelServer(serverStore, Releases.Root, () => 1_800_000_000);
        var port = server.Start(new IPEndPoint(IPAddress.Loopback, 0)).Port;
        await using var client = new ChannelClient("127.0.0.1", port);
        var image = ImageOf(Compile($"module Node1\nexport fn run(host: Host, arena: ptr, boot: ptr) -> u32 {{\n{run}\n}}\n"), "Node1");
        var code = new[] { new CodeEntry(Digest.Of(image), Seq<CodeSlot>.Empty) };
        var mine = Windows ? "win" : "linux";
        var (stubOfMine, _) = stubs.Length > 0 ? stubs[0] : ("", Array.Empty<byte>());
        var m1 = await new Publisher(client, "test", Releases.Cert, Releases.SignerSecret).PublishAsync(new Release(
            [(mine, stubs.Length > 0 ? stubs[0].Bytes : Encoding.ASCII.GetBytes("a stub"))], [(mine, NodePlan(code, 0, Os).Encode())], [], [image]));
        var store = Path.Combine(dir, "store");
        foreach (var f in Directory.GetFiles(Path.Combine(dir, "server", "objects"))) {
            Put(store, File.ReadAllBytes(f));
        }
        foreach (var (hex, bytes) in stubs) {
            var folder = Directory.CreateDirectory(Path.Combine(store, "stubs", hex)).FullName;
            File.WriteAllBytes(Path.Combine(folder, Windows ? "puck.exe" : "puck"), bytes);
            if (!OperatingSystem.IsWindows()) {
                File.SetUnixFileMode(Path.Combine(folder, "puck"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
        if (active.Length > 0) {
            File.WriteAllText(Path.Combine(store, "install"), InstallRecord.Sealed($"puck-install 1\nchannel test\nactive {active}\nprevious {new string('0', 64)}\ntrial {trial}\nattempts 0\nmanifest {Hex(m1.Name)}\nsequence 1\n"));
        }
        return (store, m1, server, $"127.0.0.1:{port}");
    }

    /// <summary>
    /// The record as the stub's own readers open it: shared with writers and with its replacement. The stub has a record it put in place open for
    /// writing until the rename is flushed, so a reader that shares less is refused for that moment.
    /// </summary>
    static InstallRecord RecordOf(string store) {
        using var reader = new StreamReader(Hold(Path.Combine(store, "install"), FileShare.ReadWrite | FileShare.Delete));
        return InstallRecord.Parse(reader.ReadToEnd());
    }

    /// <summary>The stub the laws run, and a second one, the release after it.</summary>
    static (string Hex, byte[] Bytes) StubA => (Hex(Digest.Of(File.ReadAllBytes(Linked.Value))), File.ReadAllBytes(Linked.Value));
    static (string Hex, byte[] Bytes) StubB => (Hex(Digest.Of(File.ReadAllBytes(LinkedNext.Value))), File.ReadAllBytes(LinkedNext.Value));

    static string Promotion(string trial) => $"promoted the trial stub {trial}\n";

    /// <summary>The run without the promotion's line, which the promoter's thread logs beside the node's own; it must be there once.</summary>
    static Ran Promoted(Ran ran, string trial) {
        Assert.Equal(2, ran.Output.Split(Promotion(trial)).Length, $"the promotion is logged once:\n{ran.Output}");
        return ran with { Output = ran.Output.Replace(Promotion(trial), "", StringComparison.Ordinal) };
    }

    /// <summary>
    /// The selector promotes a trial on ready (spec/release.md §4 and §5, abi.md §5 entry 27): the record's trial stub runs
    /// once with --trial, its node calls host.ready, the trial makes itself the active stub (the old one previous, the
    /// trial and its attempts cleared), and the selector gives the trial's exit code.
    /// </summary>
    [Law("stub/selector-promote", Slow = true)]
    public static void SelectorPromote() => SelectorPromoteAsync().GetAwaiter().GetResult();

    static async Task SelectorPromoteAsync() {
        var (a, b) = (StubA, StubB);
        var (store, _, server, _) = await Installed("selector-promote", "  host.ready()\n  host.log(\"release 1, ready\", 16)\n  return 0", a.Hex, b.Hex, a, b);
        await using (server) {
            Says(Promoted(Select(store), b.Hex), 0, "release 1, ready\n", "the selector runs the trial, which becomes ready");
            var r = RecordOf(store);
            Assert.Equal((b.Hex, a.Hex, new string('0', 64), 0), (r.Active.ToString(), r.Previous.ToString(), r.Trial.ToString(), r.Attempts), "the trial is active, the old stub previous");
            Says(Select(store), 0, "release 1, ready\n", "the promoted stub runs as the active one");
        }
    }

    /// <summary>
    /// A trial that never calls ready is rolled back (spec/release.md §4): it runs once, exits without promoting itself,
    /// and the selector clears the trial and runs the active stub.
    /// </summary>
    [Law("stub/selector-rollback", Slow = true)]
    public static void SelectorRollback() => SelectorRollbackAsync().GetAwaiter().GetResult();

    static async Task SelectorRollbackAsync() {
        var (a, b) = (StubA, StubB);
        var (store, _, server, _) = await Installed("selector-rollback", "  host.log(\"release 1\", 9)\n  return 0", a.Hex, b.Hex, a, b);
        await using (server) {
            Says(Select(store), 0, $"release 1\nrolled back the trial stub {b.Hex}\nrelease 1\n", "the trial ran, never ready, and was rolled back");
            var r = RecordOf(store);
            Assert.Equal((a.Hex, new string('0', 64), 0), (r.Active.ToString(), r.Trial.ToString(), r.Attempts), "the active stub stays, the trial is cleared");
        }
    }

    /// <summary>
    /// A trial that crashes before ready is rolled back, and the active stub runs; a node that crashes as
    /// ready returns is promoted or rolled back, whichever of the crash and the promoter's thread comes first, with the record
    /// whole and the next launch healthy; one that crashes after the promotion's line is promoted, and no crash after it is
    /// the stub's to roll back.
    /// </summary>
    [Law("stub/selector-crash", Slow = true)]
    public static void SelectorCrash() => SelectorCrashAsync().GetAwaiter().GetResult();

    static async Task SelectorCrashAsync() {
        var (a, b) = (StubA, StubB);
        var (store, _, server, _) = await Installed("selector-crash", CrashOnce, a.Hex, b.Hex, a, b);
        await using (server) {
            Says(Select(store), 0, $"rolled back the trial stub {b.Hex}\nrelease 1\n", "the crashed trial is rolled back");
            var r = RecordOf(store);
            Assert.Equal((a.Hex, new string('0', 64), 0), (r.Active.ToString(), r.Trial.ToString(), r.Attempts), "the record after the crash");
        }
        foreach (var after in new[] { false, true }) {
            var name = after ? "after the promotion's line" : "at ready";
            var (late, _, lateServer, _) = await Installed("selector-crash-ready", CrashAtReady(after), a.Hex, b.Hex, a, b);
            await using (lateServer) {
                var before = File.ReadAllText(Path.Combine(late, "install"));
                Ran ran;
                if (after) {
                    var start = new ProcessStartInfo(Selector) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true, ArgumentList = { late } };
                    using var p = Launched(start);
                    try {
                        var said = Said(p, l => l + "\n" == Promotion(b.Hex));
                        Assert.Equal(Promotion(b.Hex), string.Concat(said.Select(l => l + "\n")), "the promotion's line comes while the node runs");
                        Appear(late, Crash);
                        var rest = Said(p, _ => false);
                        Assert.True(p.WaitForExit(20_000), "the run ends with the node's crash");
                        ran = new Ran(p.ExitCode, string.Concat(said.Concat(rest).Select(l => l + "\n")));
                    } finally {
                        if (!p.HasExited) {
                            Killed(p);
                        }
                    }
                } else {
                    ran = Select(late);
                }
                Assert.True(ran.Exit != 0, $"a node that crashes {name} ends the run with its code:\n{ran.Output}");
                var now = File.ReadAllText(Path.Combine(late, "install"));
                var promoted = now.Contains($"active {b.Hex}\n", StringComparison.Ordinal);
                Console.WriteLine($"crash {name}: {(promoted ? "promoted" : "rolled back")}");
                Assert.True(promoted || !after, $"a crash {name} leaves the stub promoted; it said:\n{ran.Output}");
                Assert.Equal(promoted
                    ? InstallRecord.Sealed(before.Replace($"active {a.Hex}", $"active {b.Hex}", StringComparison.Ordinal).Replace($"previous {new string('0', 64)}", $"previous {a.Hex}", StringComparison.Ordinal).Replace($"trial {b.Hex}", $"trial {new string('0', 64)}", StringComparison.Ordinal))
                    : InstallRecord.Sealed(before.Replace($"trial {b.Hex}", $"trial {new string('0', 64)}", StringComparison.Ordinal)), now, $"the record after a crash {name}");
                Assert.Equal(!promoted, ran.Output.Contains($"rolled back the trial stub {b.Hex}\n", StringComparison.Ordinal), $"what the run says of a crash {name}:\n{ran.Output}");
                Appear(late, Healthy);
                Says(Select(late), 0, "healthy\n", $"the launch after a crash {name}");
                Assert.Equal(now, File.ReadAllText(Path.Combine(late, "install")), "and it leaves the record as it is");
            }
        }
    }

    /// <summary>
    /// Windows Defender on every stub and selector the laws make: both stubs, the one the release
    /// tool's law publishes under another root, and the selector, each named by its SHA-256, written and run under real-time protection, then scanned as a directory. It names what Defender called the file. A detection by its cloud can come later than this law,
    /// so it also asks for any of this run's files since the run began.
    /// </summary>
    [Law("stub/defender", Slow = true)]
    public static void Defender() {
        if (!OperatingSystem.IsWindows()) {
            throw new LawFailure("not run: Windows Defender exists only on Windows");
        }
        using var place = new PeLaws.Scanned("stub-defender");
        var dir = place.Dir;
        var store = Path.Combine(dir, "store");
        Directory.CreateDirectory(store);
        var blocked = new List<string>();
        foreach (var (name, bytes, args) in new (string, byte[], string[])[] {
            ("stub", StubA.Bytes, ["run", store]), ("next stub", StubB.Bytes, ["run", store]),
            ("release's stub", OwnerStub.Value, ["run", store]),
            ("selector", File.ReadAllBytes(LinkedSelector.Value), [store]),
        }) {
            var path = Path.Combine(dir, $"{Hex(Digest.Of(bytes))}.exe");
            Console.WriteLine($"{name} {Path.GetFileName(path)}");
            File.WriteAllBytes(path, bytes);
            try {
                var (exit, output) = RunProgram(path, args);
                Assert.True(exit is > 0 and < 100, $"the {name} refuses an empty store: exit {exit}, {output}");
            } catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode is 225 or 2 or 5) {
                blocked.Add($"the {name} {Path.GetFileName(path)}: {e.Message}");     // 225 ERROR_VIRUS_INFECTED; 2 or 5 once it is taken away
            }
        }
        blocked.ForEach(Console.WriteLine);
        PeLaws.Undetected(place, place.Told is null ? Scratch.Run : dir, Process.GetCurrentProcess().StartTime);
        Assert.True(blocked.Count == 0, $"Windows starts every stub and selector: {string.Join("; ", blocked)}");
    }

    static readonly byte[] Healthy = "the node is healthy"u8.ToArray(), Crash = "the node crashes"u8.ToArray();

    /// <summary>Puts an object in a store a node is watching: whole, by a rename.</summary>
    static void Appear(string store, byte[] bytes) {
        var part = Path.Combine(store, "object.part");
        File.WriteAllBytes(part, bytes);
        File.Move(part, Path.Combine(store, "objects", Hex(Digest.Of(bytes))));
    }

    // Crashes before ready, the first time it runs in a store: it keeps an object there first.
    static readonly string CrashOnce = $$"""
          let length = stack(8)
          if u64(host.object(address(crashed), length)) != 0 {
            host.log("release 1", 9)
            return 0
          }
          let digest = stack(32)
          if host.store("crashed", 7, digest) != 0 { return 9 }
          return load(u32, ptr(u64(8)))
        }
        const crashed: [u8; 32] = ({{string.Join(", ", Digest.Of("crashed"u8).Bytes.ToArray())}})
        fn unused() {
        """;

    // Healthy where the store has that object; else ready, and a crash at once or once the store has the other.
    static string CrashAtReady(bool waits) => $$"""
          let length = stack(8)
          if u64(host.object(address(healthy), length)) != 0 {
            host.log("healthy", 7)
            return 0
          }
          host.ready()
          {{(waits ? "while u64(host.object(address(crash), length)) == 0 bound 4294967295 { let woken = host.wait(length, load(u32, length), 1000000) }" : "")}}
          return load(u32, ptr(u64(8)))
        }
        const healthy: [u8; 32] = ({{string.Join(", ", Digest.Of(Healthy).Bytes.ToArray())}})
        const crash: [u8; 32] = ({{string.Join(", ", Digest.Of(Crash).Bytes.ToArray())}})
        fn unused() {
        """;

    /// <summary>
    /// The first install (spec/release.md §4): the stub of a digest pinned out of band is fetched and checked, accepts the
    /// channel's head under its compiled-in root, writes the record and is kept under stubs/; the selector then runs it.
    /// A head whose stub for this platform is not the pinned digest, and a digest the channel lacks, are refused, and
    /// nothing is written.
    /// </summary>
    [Law("stub/first-install", Slow = true)]
    public static void FirstInstall() => FirstInstallAsync().GetAwaiter().GetResult();

    static async Task FirstInstallAsync() {
        var (a, b) = (StubA, StubB);
        var (store, m1, server, at) = await Installed("first-install", "  host.log(\"release 1\", 9)\n  return 0", "", "", a);
        await using (server) {
            foreach (var d in Directory.GetDirectories(store)) {
                Directory.Delete(d, recursive: true);
            }
            var serverStore = new Channel.Store(Path.Combine(Path.GetDirectoryName(store)!, "server"));
            await serverStore.PutAsync(b.Bytes);
            Says(Select("install", store, at, "test", b.Hex), 1, "refused: the head's stub for this platform is not the pinned digest\nrefused: the first install's head was not accepted\n", "a pinned digest the head does not name");
            Assert.True(!File.Exists(Path.Combine(store, "install")) && !Directory.Exists(Path.Combine(store, "stubs")), "nothing written: no record, no stubs");
            Says(Select("install", store, at, "test", Hex(Digest.Of("no such stub"u8.ToArray()))), 1, "refused: the channel gave no stub for the pinned digest\n", "a digest the channel lacks");
            Says(Select("install", store, at, "test", a.Hex), 0, $"installed head 1 {Hex(m1.Name)}\ninstalled stub {a.Hex}\n", "the first install");
            var r = RecordOf(store);
            Assert.Equal((a.Hex, m1.Name, 1ul, new string('0', 64)), (r.Active.ToString(), r.Manifest, r.Sequence, r.Trial.ToString()), "the record the first install wrote");
            Assert.Bytes(a.Bytes, File.ReadAllBytes(Path.Combine(store, "stubs", a.Hex, Windows ? "puck.exe" : "puck")), "the installed stub");
            Says(Select(store, at), 0, "release 1\n", "the selector runs the installed stub");
        }
    }

    /// <summary>A node plan of one image whose pools are code and scratch (the rest 0), as M3 declares them.</summary>
    static byte[] PooledPlan(byte[] image, ulong code, ulong scratch) {
        var budget = new Budget(0, 0, 0, 0, 0, 0, 64 * 1024, 0, Seq<TimeTarget>.Empty) {
            MaxWorlds = 16,
            MaxRetiring = 2,
            Pools = new NodePool[] { new("code", code), new("gpu", 0), new("scratch", scratch), new("staging", 0), new("worlds", 0) },
        };
        return (NodePlan(new[] { new CodeEntry(Digest.Of(image), Seq<CodeSlot>.Empty) }, 0) with { Budget = budget }).Encode();
    }

    /// <summary>The stub's committed bytes from outside, sampled until it exits: private commit on Windows, private resident on Linux.</summary>
    static List<long> Sampled(params string[] args) {
        using var p = Start(args);
        return Sampled(p, () => OperatingSystem.IsWindows() ? p.PrivateMemorySize64 : PrivateResident(p.Id));
    }

    /// <summary>What a process holds, read every few milliseconds until it ends or can no longer be read. It must end with 0.</summary>
    static List<long> Sampled(Process p, Func<long> held) {
        var output = p.StandardOutput.ReadToEndAsync();
        var samples = new List<long>();
        while (!p.WaitForExit(5)) {
            try {
                p.Refresh();
                samples.Add(held());
            } catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) {
                break;
            }
        }
        // It may be past reading and not yet ended.
        Assert.True(p.WaitForExit(120_000), "the measured run ends within two minutes");
        Assert.Equal(0, p.ExitCode, $"the measured run's exit code: {output.GetAwaiter().GetResult()}");
        return samples;
    }

    /// <summary>
    /// A process that is ending has no memory to read some time before it has an exit code. Here it is unreadable 200 ms before: both
    /// systems' <c>sort</c> reads until its input closes.
    /// </summary>
    [Law("stub/sampled-to-the-end")]
    public static void SampledToTheEnd() {
        using var p = Process.Start(new ProcessStartInfo("sort") { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false })!;
        var reads = 0;
        var samples = Sampled(p, () => {
            if (++reads < 3) {
                return reads;
            }
            _ = Task.Delay(200).ContinueWith(_ => p.StandardInput.Close(), TaskScheduler.Default);
            throw new IOException("its memory is gone");
        });
        Assert.Equal((3, "1 2", 0), (reads, string.Join(' ', samples), p.ExitCode), "two samples, then the end is waited for");
    }

    static long PrivateResident(int pid) {
        long kb = 0;
        foreach (var line in File.ReadLines($"/proc/{pid}/smaps_rollup")) {
            if (line.StartsWith("Private_Clean:", StringComparison.Ordinal) || line.StartsWith("Private_Dirty:", StringComparison.Ordinal)) {
                kb += long.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1], System.Globalization.CultureInfo.InvariantCulture);
            }
        }
        return kb * 1024;
    }

    /// <summary>
    /// M3 for the stub: a long run's whole-process committed bytes stay inside the plan's declared pools plus the stub's
    /// own fixed overhead. The overhead is a node that reserves nothing and waits; the long run commits its whole scratch
    /// pool, keeps a worker calling quiescent, and maps, calls and unmaps a world plan 2,000 times. Its peak stays within
    /// the overhead and the declared pools, and its last quarter is no higher than its first: nothing grows.
    /// </summary>
    [Law("stub/committed", Slow = true)]
    public static void Committed() {
        const ulong CodePool = 2 << 20, ScratchPool = 4 << 20;
        var a = Compile("module WorldA\nexport fn seven() -> u32 {\n  let s = stack(64)\n  store(u32, s, 7)\n  return load(u32, s)\n}\n");
        var b = Compile("module WorldB\nexport fn eight() -> u32 { return 8 }\n");
        var (imageA, imageB) = (ImageOf(a, "WorldA"), ImageOf(b, "WorldB"));
        var world = WorldPlan(imageA, imageB);
        var idle = ImageOf(Compile("""
            module Idle
            export fn run(host: Host, arena: ptr, boot: ptr) -> u32 {
              host.seal()
              host.wait(arena + 8, 0, 1500000000)
              return 0
            }
            """), "Idle");
        var busy = ImageOf(Compile($$"""
            module Busy
            foreign puck { fn probe() -> u32 }
            const world: [u8; 32] = ({{Table(Digest.Of(world))}})
            export fn run(host: Host, arena: ptr, boot: ptr) -> u32 {
              let scratch = host.reserve(2, 4194304)
              if u64(scratch) == 0 or host.commit(scratch, 4194304) != 0 { return 9 }
              for i in 0..1024 {
                store(u64, scratch + u64(i) * 4096, u64(i))
              }
              host.seal()
              if host.thread(1, 0, 65536) == 0 { return 8 }
              let handle = stack(8)
              for round in 0..2000 {
                if host.map(address(world), handle) != 0 { return 7 }
                if probe(host.export(load(u64, handle), 2, 0)) != 7 { return 6 }
                host.unmap(load(u64, handle))
                host.quiescent()
                if round % 50 == 0 { host.wait(arena + 8, 0, 2000000) }
              }
              exchange(u32, arena + 16, 1)
              host.wait(arena + 8, 0, 50000000)
              return 0
            }
            export fn worker(host: Host, arena: ptr, argument: u64) -> u32 {
              for i in 0..100000 {
                if add(u32, arena + 16, 0) == 1 { break }
                host.quiescent()
                host.wait(arena + 8, 0, 1000000)
              }
              return 0
            }
            """), "Busy");
        var store = Path.Combine(Fresh("committed"), "store");
        var (idlePlan, busyPlan) = (PooledPlan(idle, CodePool, ScratchPool), PooledPlan(busy, CodePool, ScratchPool));
        foreach (var x in new[] { imageA, imageB, world, idle, busy, idlePlan, busyPlan, Empty.Encode() }) {
            Put(store, x);
        }
        var overhead = Sampled("plan", store, Hex(Digest.Of(idlePlan))).Max();
        var run = Sampled("plan", store, Hex(Digest.Of(busyPlan)));
        Assert.True(run.Count >= 8, $"the long run was sampled {run.Count} times");
        var peak = run.Max();
        var quarter = run.Count / 4;
        var (early, late) = (run.Skip(quarter / 2).Take(quarter).Max(), run.Skip(run.Count - quarter).Max());
        const long Declared = (long)(CodePool + ScratchPool);
        Console.WriteLine($"stub/committed: fixed overhead {overhead / 1024} KiB; long run peak {peak / 1024} KiB over {run.Count} samples; declared pools {Declared / 1024} KiB (code {CodePool / 1024}, scratch {ScratchPool / 1024}); first quarter {early / 1024} KiB, last {late / 1024} KiB");
        Assert.True(peak <= overhead + Declared, $"the peak {peak} is within the overhead {overhead} and the declared pools {Declared}");
        Assert.True(late <= early + (64 << 10), $"nothing grows: the last quarter's {late} against the first's {early}");
    }

    /// <summary>
    /// Two threads of a node log at once, 4,000 short lines and 100 past a page each, and every line comes out whole, whatever the other
    /// writes meanwhile (spec/abi.md §5, entry 0).
    /// </summary>
    [Law("stub/log-lines-are-whole", Slow = true)]
    public static void LogLines() {
        const string One = "the platform thread says where it is and what it saw", Two = "a worker counts";
        var talk = ImageOf(Compile($$"""
            module Talk
            fn say(host: Host, line: ptr, count: u64, long: ptr) {
              for i in 0..4000 {
                host.log(line, count)
                if i % 40 == 0 { host.log(long, 10000) }
              }
            }
            export fn run(host: Host, arena: ptr, boot: ptr) -> u32 {
              let long = host.reserve(2, 65536)
              if u64(long) == 0 or host.commit(long, 65536) != 0 { return 9 }
              for i in 0..10000 {
                store(u8, long + u64(i), u8(65 + i / 1000))
                store(u8, long + 32768 + u64(i), u8(97 + i / 1000))
              }
              host.seal()
              if host.thread(1, u64(long + 32768), 65536) == 0 { return 8 }
              say(host, "{{One}}", {{One.Length}}, long)
              while load(u32, arena + 16) == 0 bound 100000 { host.wait(arena + 8, 0, 1000000) }
              host.log(long, 4095)
              host.log(long, 4096)
              host.log(long, 0)
              return 0
            }
            export fn worker(host: Host, arena: ptr, long: u64) -> u32 {
              say(host, "{{Two}}", {{Two.Length}}, ptr(long))
              exchange(u32, arena + 16, 1)
              return 0
            }
            """), "Talk");
        var store = Path.Combine(Fresh("log-lines"), "store");
        var plan = PooledPlan(talk, 2 << 20, 4 << 20);
        foreach (var x in new[] { talk, plan, Empty.Encode() }) {
            Put(store, x);
        }
        var ran = Run("plan", store, Hex(Digest.Of(plan)));
        Assert.Equal(0, ran.Exit, ran.Output[..Math.Min(ran.Output.Length, 400)]);
        static string Long(char first, int length) => string.Concat(Enumerable.Range(0, 10).Select(i => new string((char)(first + i), 1000)))[..length];
        var want = new Dictionary<string, int>(StringComparer.Ordinal) { [One] = 4000, [Two] = 4000, [Long('A', 10000)] = 100, [Long('a', 10000)] = 100, [Long('A', 4095)] = 1, [Long('A', 4096)] = 1, [""] = 2 };
        var lines = ran.Output.ReplaceLineEndings("\n").Split('\n');
        var broken = lines.Where(l => !want.ContainsKey(l)).ToList();
        Assert.True(broken.Count == 0, $"{broken.Count} broken lines of {lines.Length}; the first: '{broken.FirstOrDefault()?[..Math.Min(broken[0].Length, 120)]}'");
        foreach (var (line, count) in want) {
            Assert.Equal(count, lines.Count(l => l == line), $"lines of {line.Length} bytes that begin '{line[..Math.Min(line.Length, 20)]}'");  // the empty one, and what follows the last newline
        }
    }

    /// <summary>A store with a release whose manifest names the world plan given for family slice, and a node that keeps its boot record.</summary>
    static (string Store, byte[][] Put, string Head) PlayStore(string name, byte[] worldPlan) {
        var n = Nodes.Make();
        var store = Path.Combine(Fresh(name), "store");
        n.PutAll(store);
        Put(store, worldPlan);
        var zero = new string('0', 64);
        var platform = Windows ? "win" : "linux";
        var manifest = Encoding.ASCII.GetBytes($"puck-release 1\nchannel test\nsequence 3\nparent {zero}\nstub linux {zero} 0\nstub win {zero} 0\nnode {platform} {Hex(n.FirstName)} {n.First.Length}\nworld slice {Hex(Digest.Of(worldPlan))} {worldPlan.Length}\nsigner {zero}\nsignature ecdsa-p384-sha384 {new string('0', 192)}\n");
        Put(store, manifest);
        var head = $"puck-install 1\nchannel test\nactive {Hex(Digest.Of("the active stub"u8.ToArray()))}\nprevious {zero}\ntrial {zero}\nattempts 0\nmanifest {Hex(Digest.Of(manifest))}\nsequence 3\n";
        File.WriteAllText(Path.Combine(store, "install"), InstallRecord.Sealed(head));
        return (store, [n.First, n.Second, n.FirstImage, n.SecondImage, n.LibImage, manifest, worldPlan], head);
    }

    static byte[] Recorded(Digest world, int ticks, bool withSwitch = false) => new Recording(world, Enumerable.Range(1, ticks).Select(t =>
        TickInput.Empty((ulong)t) with { Commands = new[] { new Command(0, [1, 0, 2, 0, 0, 0]) }, Switch = withSwitch && t == 2 ? Plans.Constant.Hash : null }).ToArray()).Encode();

    /// <summary>
    /// A replay's boot world (spec/release.md §4, abi.md §1): 'puck run <store> --play slice <recording> --switch ...' puts
    /// the recording, the WorldId it carries and the scheduled switches in the slice's boot world, in place of a world the
    /// record would make; the record is untouched, so the next plain run is the installed world again.
    /// </summary>
    [Law("stub/play-boot", Slow = true)]
    public static void PlayBoot() {
        var worldPlan = WorldPlan(Encoding.ASCII.GetBytes("a"), Encoding.ASCII.GetBytes("b"));
        var (store, put, head) = PlayStore("play-boot", worldPlan);
        var recordedIn = WorldId.Make(Digest.Of(Convert.FromHexString(Releases.Root)), "slice", new byte[16]);
        var recording = Recorded(recordedIn, 3);
        Put(store, recording);
        var (planA, planB) = (Plans.Constant.Encode(), Plans.Slice.Encode());
        Put(store, planA);
        Put(store, planB);
        Says(Run("run", store, "--play", "slice", Hex(Digest.Of(recording)), "--switch", "5", Hex(Digest.Of(planA)), "--switch", "9", Hex(Digest.Of(planB))), 0, Ran2, "puck run --play with two switches");
        var first = Kept(store, [.. put, recording, planA, planB]).Single(b => b.NodePlan == Nodes.Make().FirstName);
        var w = first.Worlds.Single();
        Assert.Equal(("slice", Digest.Of(worldPlan), recordedIn, Digest.Of(recording)), (w.Family, w.Plan, w.World, w.Recording), "the slice's boot world: the manifest's plan, the recording's WorldId, the recording");
        Assert.Equal("5 9", string.Join(' ', w.Switches.Select(s => s.Tick)), "the scheduled switches' ticks");
        Assert.Equal((Digest.Of(planA), Digest.Of(planB)), (w.Switches[0].Plan, w.Switches[1].Plan), "and their plans");
        Assert.Equal(InstallRecord.Sealed(head), File.ReadAllText(Path.Combine(store, "install")), "the record is untouched: no world line");
    }

    /// <summary>A replay is refused before run (spec/release.md §4): a recording the store lacks, a switch's plan it lacks,
    /// a recording holding a switch (INP21), a family the manifest has no plan for, and --switch without --play.</summary>
    [Law("stub/play-refusals", Slow = true)]
    public static void PlayRefusals() {
        var worldPlan = WorldPlan(Encoding.ASCII.GetBytes("a"), Encoding.ASCII.GetBytes("b"));
        var (store, _, head) = PlayStore("play-refusals", worldPlan);
        var world = WorldId.Make(Digest.Of(Convert.FromHexString(Releases.Root)), "slice", new byte[16]);
        var recording = Recorded(world, 3);
        var absent = Hex(Digest.Of(recording));
        Says(Run("run", store, "--play", "slice", absent), 1, $"refused: the recording {absent} is not in the store\n", "a recording the store lacks");
        Put(store, recording);
        var plan = Hex(Digest.Of(Plans.Constant.Encode()));
        Says(Run("run", store, "--play", "slice", absent, "--switch", "5", plan), 1, $"refused: the switch at tick 5 names plan {plan}, which is not in the store\n", "a switch's plan the store lacks");
        var switched = Recorded(world, 3, withSwitch: true);
        Put(store, switched);
        Says(Run("run", store, "--play", "slice", Hex(Digest.Of(switched))), 1, "refused INP21: the recording holds a switch; a recording holds commands only, so name the switch with --switch\n", "a recording holding a switch");
        Says(Run("run", store, "--play", "zone", absent), 1, "refused: the manifest names no world plan for the played family\n", "a family the manifest has no plan for");
        Assert.Equal(2, Run("run", store, "--switch", "5", plan).Exit, "--switch without --play is a usage error");
        Assert.Equal(2, Run("run", store, "--from", plan).Exit, "--from without --play is a usage error");
        var checkpoint = new Checkpoint(world, 0, 1, default, Digest.Of(worldPlan), default, Digest.Of("absent snapshot"u8));
        void RefuseFrom(byte[] bytes, string message) {
            Put(store, bytes);
            Says(Run("run", store, "--play", "slice", absent, "--from", Hex(Digest.Of(bytes))), 1, message + "\n", "refused before run");
        }
        Says(Run("run", store, "--play", "slice", absent, "--from", plan), 1, $"refused: the checkpoint {plan} is not in the store, verified\n", "missing checkpoint");
        RefuseFrom(checkpoint.Encode()[..^1], "refused INP01: the checkpoint is not 175 bytes from its tag, puck.checkpoint.v2");
        RefuseFrom(NodeLaws.Before(checkpoint), "refused INP01: the checkpoint is not 175 bytes from its tag, puck.checkpoint.v2");
        RefuseFrom((checkpoint with { World = Slice.World }).Encode(), "refused: the checkpoint is another world's than the recording's; resume a replay from a checkpoint of its world");
        RefuseFrom((checkpoint with { Plan = Plans.Constant.Hash }).Encode(), $"refused: the checkpoint's plan {plan} is not in the store");
        RefuseFrom(checkpoint.Encode(), $"refused: the checkpoint's snapshot {checkpoint.Snapshot} is not in the store");
        Assert.Equal(InstallRecord.Sealed(head), File.ReadAllText(Path.Combine(store, "install")), "the record is untouched by every refusal");
    }

    /// <summary>
    /// The golden trace's recording played through the real stub: the node composed for this OS, the slice composed by
    /// puckc, 'puck run <store> --play slice <recording>'. The node's per-tick lines (world slice <id>: tick <t> chain <hex>
    /// state <hex>) equal NodeLaws.Model over the same real composed plans, and with '--switch 301 <the constant edit>'
    /// they follow the model's switch. slice-trace.txt stays the spec's vector over stand-in plans: it pins the chain and
    /// hash formulas, which node/golden-trace checks in process; real plan hashes move with every compiler change, so the
    /// real stub is checked against the model, and M2 across machines compares the machines with each other and with it.
    /// </summary>
    [Law("stub/play-trace", Slow = true, Within = 120)]   // 600 ticks at 60 a second, twice: 20 s
    public static void PlayTrace() {
        var (first, constant) = (Slices.First.Worlds.Single(), Slices.Constant.Worlds.Single());
        var root = Path.Combine(Fresh("play-trace"), "store");
        foreach (var (key, bytes) in MappedModules.Node.Value.Products.Concat(Slices.First.Products).Concat(Slices.Constant.Products)) {
            Put(root, bytes);
        }
        Put(root, constant.Plan.Encode());
        Install(root, NodeLaws.Product.Plan, first.Plan);
        var recording = NodeLaws.Record(Slice.World, Trace.Ticks);
        var tape = recording.Encode();
        Put(root, tape);
        var id = Hex(Slice.World)[..8];
        var said = "";
        List<string> Ticks(params string[] extra) {
            using var turn = Desktop.Turn();
            (var ticks, said) = Played(root, id, [Hex(Digest.Of(tape)), .. extra]);
            return ticks;
        }
        string Line(NodeLaws.Seen s) => $"world slice {id}: tick {s.Tick} chain {s.Chain} state {s.State}";
        var plain = Ticks();
        (string, string)[] made = [("node plan", NodeLaws.Product.Plan.Hash.ToString()), ("stub", Hex(Digest.Of(File.ReadAllBytes(Linked.Value)))), ("recording", Hex(Digest.Of(tape)))];
        List<string> Model(params NodeLaws.Leg[] legs) => [.. NodeLaws.Model(Slice.World, recording, legs).Skip(1).Select(Line)];
        M2.Held($"slice-{first.Plan.Hash}", "stub/play-trace", Model(new NodeLaws.Leg(0, first, "0.004")), plain, said, [("world plan", first.Plan.Hash.ToString()), .. made]);
        var switched = Ticks("--switch", Trace.SwitchAt.ToString(System.Globalization.CultureInfo.InvariantCulture), Hex(constant.Plan.Hash));
        M2.Held($"slice-{first.Plan.Hash}-switch{Trace.SwitchAt}-{constant.Plan.Hash}", "stub/play-trace", Model(new NodeLaws.Leg(0, first, "0.004"), new NodeLaws.Leg(Trace.SwitchAt, constant, "0.006")), switched, said,
            [("world plan", first.Plan.Hash.ToString()), ("switch", $"{Trace.SwitchAt} {constant.Plan.Hash}"), .. made]);
    }

    /// <summary>Puts a release of a node and the slice's world in a store, and the install record that has it.</summary>
    internal static void Install(string root, Plan node, Plan world) {
        Put(root, node.Encode());
        Put(root, world.Encode());
        var zero = new string('0', 64);
        var manifest = Encoding.ASCII.GetBytes($"puck-release 1\nchannel test\nsequence 1\nparent {zero}\nstub linux {zero} 0\nstub win {zero} 0\nnode {(Windows ? "win" : "linux")} {node.Hash} {node.Encode().Length}\nworld slice {world.Hash} {world.Encode().Length}\nsigner {zero}\nsignature ecdsa-p384-sha384 {new string('0', 192)}\n");
        Put(root, manifest);
        File.WriteAllText(Path.Combine(root, "install"), InstallRecord.Sealed($"puck-install 1\nchannel test\nactive {Hex(Digest.Of("the active stub"u8.ToArray()))}\nprevious {zero}\ntrial {zero}\nattempts 0\nmanifest {Hex(Digest.Of(manifest))}\nsequence 1\n"));
    }

    /// <summary>
    /// 'puck run &lt;store&gt; --play slice' with these options, until the node says the recording is played: its tick lines of the world, and the first of what else it said.
    /// </summary>
    internal static (List<string> Ticks, string Said) Played(string root, string id, string[] options) {
        using var p = Start(["run", root, "--play", "slice", .. options]);
        List<string> ticks = [], others = [];
        try {
            while (true) {
                var line = p.StandardOutput.ReadLineAsync();
                if (!line.Wait(TimeSpan.FromSeconds(20)) || line.Result is not { } text) {
                    break;
                }
                (text.StartsWith($"world slice {id}: tick ", StringComparison.Ordinal) ? ticks : others).Add(text);
                if (text.Contains("its recording is played", StringComparison.Ordinal)) {
                    break;
                }
            }
        } finally {
            if (p.HasExited) {
                others.Add($"(the stub exited {p.ExitCode})");
            }
            p.Kill(true);
            p.WaitForExit(10_000);
        }
        return (ticks, string.Join(" | ", others.Take(8)));
    }

    static Ran RunExe(string path, params string[] args) {
        var start = new ProcessStartInfo(path) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath() };
        foreach (var a in args) {
            start.ArgumentList.Add(a);
        }
        using var p = Launched(start);
        var output = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(120_000)) {
            p.Kill(true);
            throw new LawFailure($"{path} did not exit within two minutes");
        }
        return new Ran(p.ExitCode, output.GetAwaiter().GetResult());
    }

    /// <summary>
    /// The selector's defaults for a player's install (spec/release.md §4): with no arguments it takes its own directory as
    /// the store, and the stub takes the record's server, so a shortcut that carries no launch options updates and runs.
    /// </summary>
    [Law("stub/selector-defaults", Slow = true)]
    public static void SelectorDefaults() => SelectorDefaultsAsync().GetAwaiter().GetResult();

    static async Task SelectorDefaultsAsync() {
        var a = StubA;
        var (store, m1, server, at) = await Installed("selector-defaults", "  host.log(\"release 1\", 9)\n  return 0", a.Hex, new string('0', 64), a);
        await using (server) {
            var install = Path.Combine(store, "install");
            File.WriteAllText(install, InstallRecord.Sealed(File.ReadAllText(install).Replace("channel test\n", $"channel test\nserver {at}\n", StringComparison.Ordinal)));
            var placed = Path.Combine(store, Windows ? "selector.exe" : "selector");
            File.Copy(Selector, placed);
            if (!OperatingSystem.IsWindows()) {
                File.SetUnixFileMode(placed, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            Says(RunExe(placed), 0, "release 1\n", "no arguments, nothing new: the installed release");
            await using var client = new ChannelClient("127.0.0.1", int.Parse(at.Split(':')[1], System.Globalization.CultureInfo.InvariantCulture));
            var image = ImageOf(Compile("module Node2\nexport fn run(host: Host, arena: ptr, boot: ptr) -> u32 {\n  host.log(\"release 2\", 9)\n  return 0\n}\n"), "Node2");
            var m2 = await new Publisher(client, "test", Releases.Cert, Releases.SignerSecret).PublishAsync(new Release(
                [(Windows ? "win" : "linux", a.Bytes)], [(Windows ? "win" : "linux", NodePlan(new[] { new CodeEntry(Digest.Of(image), Seq<CodeSlot>.Empty) }, 0, Os).Encode())], [], [image]));
            Says(RunExe(placed), 0, $"accepted head 2 {Hex(m2.Name)}\nrelease 2\n", "no arguments: the record's server gives the next head");
            var r = RecordOf(store);
            Assert.Equal((m2.Name, at), (r.Manifest, r.Server), "the record names head 2 and keeps its server");
        }
    }

    /// <summary>
    /// A player's whole install is one command (spec/release.md §4): 'selector setup <dir> <server> <channel> <digest>'
    /// places the selector in <dir>, runs the first install there with the record naming the server, and the placed
    /// selector then runs the game with no arguments.
    /// </summary>
    [Law("stub/selector-setup", Slow = true)]
    public static void SelectorSetup() => SelectorSetupAsync().GetAwaiter().GetResult();

    static async Task SelectorSetupAsync() {
        var a = StubA;
        var (_, m1, server, at) = await Installed("selector-setup-server", "  host.log(\"release 1\", 9)\n  return 0", "", "", a);
        await using (server) {
            var dir = Path.Combine(Fresh("selector-setup"), "game");
            Says(Select("setup", dir, at, "test", a.Hex), 0, $"installed head 1 {Hex(m1.Name)}\ninstalled stub {a.Hex}\nset up {dir}: run its selector with no arguments\n", "selector setup");
            var placed = Path.Combine(dir, Windows ? "selector.exe" : "selector");
            Assert.Bytes(File.ReadAllBytes(Selector), File.ReadAllBytes(placed), "the selector placed in the directory");
            var r = RecordOf(dir);
            Assert.Equal((a.Hex, m1.Name, at), (r.Active.ToString(), r.Manifest, r.Server), "the record: the stub, the head and the server");
            Says(RunExe(placed), 0, "release 1\n", "the placed selector, with no arguments, runs the game");
        }
    }

    /// <summary>
    /// The map refuses before anything runs (spec/image.md §5): bytes that are not an image, an object that does not hash to
    /// its name, a slot paired with the wrong kind (PKM21), a target of another interface (PKM22) or signature (PKM23);
    /// Formats' Binding.Check refuses the same plans.
    /// </summary>
    [Law("stub/map-refusals", Slow = true)]
    public static void MapRefusals() {
        var n = Nodes.Make();
        var store = Path.Combine(Fresh("refusals"), "store");
        n.PutAll(store);
        var junk = new byte[200];
        new Random(3).NextBytes(junk);
        Put(store, junk);
        Says(Run("image", store, Hex(Digest.Of(junk))), 1, "refused PKM02\n", "bytes without the magic");
        var tampered = (byte[])n.LibImage.Clone();
        var lib = Hex(Digest.Of(tampered));
        File.WriteAllBytes(Path.Combine(store, "objects", lib), [.. tampered.Take(tampered.Length - 1), (byte)(tampered[^1] ^ 1)]);
        Says(Run("image", store, lib), 1, "refused PKM20\n", "an object that does not hash to its name");
        Put(store, n.LibImage);
        Plan With(params CodeEntry[] code) => n.FirstPlan with { Code = code };
        var first = Digest.Of(n.FirstImage);
        var libName = Digest.Of(n.LibImage);
        var second = Digest.Of(n.SecondImage);
        var signature = (byte[])n.FirstImage.Clone();
        signature[Pkm.HeaderSize + 32] ^= 1;  // import 0's signature
        Put(store, signature);
        var images = new Dictionary<Digest, Pkm> { [Digest.Of(signature)] = Pkm.Decode(signature) };
        Pkm Image(Digest d) => images.TryGetValue(d, out var p) ? p : n.Images(d);
        foreach (var (code, plan) in new[] {
            ("PKM21", With(new CodeEntry(first, new[] { CodeSlot.DataCell, new CodeSlot(1, 0) }), new CodeEntry(libName, Seq<CodeSlot>.Empty))),
            ("PKM22", With(new CodeEntry(first, new[] { new CodeSlot(1, 0), CodeSlot.DataCell }), new CodeEntry(second, Seq<CodeSlot>.Empty))),
            ("PKM23", With(new CodeEntry(Digest.Of(signature), new[] { new CodeSlot(1, 0), CodeSlot.DataCell }), new CodeEntry(libName, Seq<CodeSlot>.Empty))),
        }) {
            Assert.Refuses(code, () => Binding.Check(plan, Image), $"Formats refuses the {code} plan");
            var bytes = plan.Encode();
            Put(store, bytes);
            Says(Run("plan", store, Hex(Digest.Of(bytes))), 1, $"refused {code}\n", $"the stub refuses the {code} plan, and nothing ran");
        }
    }

    /// <summary>
    /// The stub's checks of an image before it maps one (src/stub/pkm.puck) refuse each image vector with the code
    /// Formats' reader gives, in the reader's order: bad magic in fewer than the header's 96 bytes is PKM02, not PKM01.
    /// </summary>
    [Law("stub/pkm-check")]
    public static void PkmCheck() {
        var c = new Session().Compile([Files.Read(Src, Path.Combine(Src, "stub", "pkm.puck"))], false);
        using var m = new MappedModules(c, "Pkm");
        var dir = Path.Combine(Paths.Vectors, "image");
        foreach (var file in Directory.GetFiles(dir, "*.hex").Order(StringComparer.Ordinal)) {
            var bytes = Formats.Hex.ReadVector(File.ReadAllText(file));
            uint want = 0;
            try {
                Pkm.Decode(bytes);
            } catch (Refusal r) {
                want = uint.Parse(r.Code[3..], System.Globalization.CultureInfo.InvariantCulture);
            }
            using var image = new Room(bytes);
            Assert.Equal(want, (uint)m.Call("Pkm", "check", image, bytes.Length), $"image/{Path.GetFileNameWithoutExtension(file)}: the stub's refusal is the reader's");
        }
    }

    /// <summary>
    /// The store (spec/channel.md §4): a put streams a file in while it hashes it and renames it into place; a read verifies;
    /// bytes changed on disk are refused; a put killed mid-write leaves no visible object.
    /// </summary>
    [Law("stub/cas", Slow = true)]
    public static void Cas() {
        var dir = Fresh("cas");
        var store = Path.Combine(dir, "store");
        var file = Path.Combine(dir, "three-mib");
        var bytes = new byte[3 << 20];
        new Random(11).NextBytes(bytes);
        File.WriteAllBytes(file, bytes);
        var name = Hex(Digest.Of(bytes));
        Says(Run("put", store, file), 0, $"put {name} {bytes.Length}\n", "puck put of 3 MiB");
        Says(Run("put", store, file), 0, $"put {name} {bytes.Length}\n", "a second put of the same bytes");
        Assert.Bytes(SHA256.HashData(File.ReadAllBytes(Path.Combine(store, "objects", name))), Digest.Of(bytes).Bytes, "the object's bytes");
        Assert.Equal(0, Directory.GetFiles(Path.Combine(store, "tmp")).Length, "nothing left in tmp");
        Says(Run("get", store, name), 0, $"object {name} {bytes.Length} verified\n", "puck get");
        var path = Path.Combine(store, "objects", name);
        var changed = File.ReadAllBytes(path);
        changed[12345] ^= 0x40;
        File.WriteAllBytes(path, changed);
        Says(Run("get", store, name), 1, $"refused PKM20: the bytes of {name} do not hash to it\n", "bytes changed on disk");
        Says(Run("put", store, file), 0, $"put {name} {bytes.Length}\n", "rewrite over the corrupt object");
        Says(Run("get", store, name), 0, $"object {name} {bytes.Length} verified\n", "the store repaired the object");
        File.Delete(path);
        Says(Run("get", store, name), 1, "absent\n", "an object the store lacks");

        // A store whose tmp is a file cannot write: the refusal names the operation, the path and the OS's error.
        var broken = Path.Combine(dir, "broken");
        Directory.CreateDirectory(Path.Combine(broken, "objects"));
        File.WriteAllText(Path.Combine(broken, "tmp"), "not a directory");
        var refused = Run("put", broken, file);
        Assert.Equal(1, refused.Exit, "a put into a broken store");
        Assert.True(Regex.IsMatch(refused.Output, @"^refused: the store's write failed \(create .*broken/tmp/puck-[0-9a-f]{32}: OS error [1-9][0-9]*\)\n$"), $"it names the operation, the path and the OS's error: {refused.Output}");

        var big = Path.Combine(dir, "big");
        string bigName;
        using (var w = File.Create(big))
        using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256)) {
            var part = new byte[1 << 20];
            for (var i = 0; i < 384; i++) {
                part[0] = (byte)i;
                w.Write(part);
                hash.AppendData(part);
            }
            bigName = Convert.ToHexStringLower(hash.GetHashAndReset());
        }
        using var p = Start("put", store, big);
        var tmp = Path.Combine(store, "tmp");
        var started = Stopwatch.StartNew();
        while (!(Directory.Exists(tmp) && Directory.GetFiles(tmp).Any(f => new FileInfo(f).Length > 0)) && started.Elapsed < TimeSpan.FromSeconds(30)) {
            Thread.Sleep(5);
        }
        var midway = !p.HasExited;
        p.Kill(true);
        p.WaitForExit();
        Assert.True(midway, "the put was killed while it was writing");
        Assert.True(!File.Exists(Path.Combine(store, "objects", bigName)), "a put killed mid-write leaves no visible object");
        Says(Run("get", store, bigName), 1, "absent\n", "the interrupted object is absent");
    }

    static async Task<string> Serve(Func<string, string> respond, Func<int, string> run) {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var stub = Task.Run(() => run(port));
        using var client = await listener.AcceptTcpClientAsync();
        var stream = client.GetStream();
        var head = new StringBuilder();
        var one = new byte[1];
        while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal) && await stream.ReadAsync(one) == 1) {
            head.Append((char)one[0]);
        }
        await stream.WriteAsync(Encoding.ASCII.GetBytes(respond(head.ToString())));
        client.Client.Shutdown(SocketShutdown.Send);
        return await stub;
    }

    /// <summary>
    /// What a person gives <c>puck head</c> is a channel's name, of 32 characters at most (REL05), and the 64 of a manifest's: a known name that is not
    /// one is refused as usage, and neither is copied. A longer one ran past its buffer into the path beside it, so the stub asked the server for another path.
    /// </summary>
    [Law("stub/head-arguments", Slow = true)]
    public static void HeadArguments() {
        using var server = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var at = server.LocalEndpoint.ToString()!;
        // Asks, and gives the request line the server met, or none.
        (int Exit, string Line) Ask(string channel, string known) {
            using var p = Start("head", at, channel, known, "0");
            var met = server.AcceptTcpClientAsync();
            var ended = p.WaitForExitAsync();
            var line = "";
            if (Task.WaitAny([met, ended], 20_000) == 0) {
                using var c = met.Result;
                line = new StreamReader(c.GetStream(), Encoding.ASCII).ReadLine() ?? "";
            }
            Assert.True(p.WaitForExit(20_000), "puck head ends");
            return (p.ExitCode, line);
        }
        var name = new string('a', 64);
        Assert.Equal((1, "GET /c/test/head HTTP/1.1"), Ask("test", name), "a channel and a name: the server hangs up, so it is refused, but its path is the channel's");
        foreach (var (channel, known, exit, what) in new[] {
            ("test", name + new string('b', 200), 2, "a known name of 264 characters"), ("test", name[1..], 2, "one of 63"),
            (new string('c', 33), name, 1, "a channel of 33 characters"), (new string('c', 900), name, 1, "one of 900"),
        }) {
            Assert.Equal((exit, ""), Ask(channel, known), $"{what} is refused before a word is sent");
        }
    }

    /// <summary>
    /// The channel client (spec/channel.md) against puck-channel's server: objects by hash, whole and by ranges (206 and its
    /// Content-Range checked), a single range and an unsatisfiable one, an absent object, the head, its long-poll's 304 and
    /// a change seen while it waits; against a server that misbehaves, the reader's refusals CHN01 to CHN04 and CHN07, and
    /// bytes that do not hash to their name, with nothing kept.
    /// </summary>
    [Law("stub/http", Slow = true)]
    public static void Http() => HttpAsync().GetAwaiter().GetResult();

    static async Task HttpAsync() {
        var dir = Fresh("http");
        var serverStore = new Channel.Store(Path.Combine(dir, "server"));
        var mine = Path.Combine(dir, "store");
        var bytes = new byte[300_000];
        new Random(5).NextBytes(bytes);
        var name = Hex(Digest.Of(bytes));
        await serverStore.PutAsync(bytes);
        await using var server = new ChannelServer(serverStore, Releases.Root, () => 1_800_000_000);
        var at = $"127.0.0.1:{server.Start(new IPEndPoint(IPAddress.Loopback, 0)).Port}";
        Says(Run("fetch", mine, at, name), 0, $"fetched {name}\n", "a whole object");
        Assert.Bytes(bytes, File.ReadAllBytes(Path.Combine(mine, "objects", name)), "the fetched object");
        File.Delete(Path.Combine(mine, "objects", name));
        Says(Run("fetch", mine, at, name, "65536"), 0, $"fetched {name}\n", "the object in 64 KiB ranges");
        Assert.Bytes(bytes, File.ReadAllBytes(Path.Combine(mine, "objects", name)), "the object fetched by ranges");
        Says(Run("range", at, name, "1000", "1999"), 0, $"206 bytes 1000-1999/300000 {Hex(Digest.Of(bytes.AsSpan(1000, 1000).ToArray()))}\n", "one range");
        Says(Run("range", at, name, "400000", "400010"), 1, "status 416\n", "an unsatisfiable range");
        var absent = Hex(Digest.Of("absent"u8.ToArray()));
        Says(Run("fetch", mine, at, absent), 1, "status 404\n", "an object the server lacks");
        Assert.True(!File.Exists(Path.Combine(mine, "objects", absent)), "nothing kept for it");

        Says(Run("head", at, "test"), 1, "status 404\n", "a channel with no head");
        await using var client = new ChannelClient("127.0.0.1", int.Parse(at.Split(':')[1], System.Globalization.CultureInfo.InvariantCulture));
        var publisher = new Publisher(client, "test", Releases.Cert, Releases.SignerSecret);
        Release R(int k) => new([("linux", Encoding.ASCII.GetBytes($"stub linux {k}")), ("win", Encoding.ASCII.GetBytes($"stub win {k}"))],
            [("linux", Encoding.ASCII.GetBytes($"node linux {k}")), ("win", Encoding.ASCII.GetBytes($"node win {k}"))], [("slice", Encoding.ASCII.GetBytes($"world slice {k}"))], []);
        var m1 = await publisher.PublishAsync(R(1));
        var m1Name = Hex(m1.Name);
        var m1Length = Encoding.ASCII.GetByteCount(m1.Text);
        Says(Run("head", at, "test"), 0, $"200 {m1Name} {m1Length} {m1Name}\n", "the head: its ETag is its name, and its bytes hash to it");
        var waited = Stopwatch.StartNew();
        Says(Run("head", at, "test", m1Name, "1"), 0, $"304 {m1Name}\n", "the long-poll, when nothing changes");
        Assert.True(waited.Elapsed >= TimeSpan.FromSeconds(0.9), $"the server held the long-poll for its wait ({waited.Elapsed.TotalSeconds:0.00} s)");
        using (var poll = Start("head", at, "test", m1Name, "25")) {
            var output = poll.StandardOutput.ReadToEndAsync();
            await Task.Delay(500);
            var m2 = await publisher.PublishAsync(R(2));
            Assert.True(poll.WaitForExit(20_000), "the long-poll returned when the head changed");
            Assert.Equal($"200 {Hex(m2.Name)} {Encoding.ASCII.GetByteCount(m2.Text)} {Hex(m2.Name)}\n", await output, "the long-poll's new head");
        }

        string Fetch(int port) {
            var r = Run("fetch", mine, $"127.0.0.1:{port}", name);
            return $"{r.Exit} {r.Output}";
        }
        File.Delete(Path.Combine(mine, "objects", name));
        foreach (var (what, response, said) in new[] {
            ("a body cut short", "HTTP/1.1 200 OK\r\nContent-Length: 100\r\n\r\nabc", "refused CHN01"),
            ("a head cut short", "HTTP/1.1 200 OK\r\nContent-Le", "refused CHN01"),
            ("HTTP/1.0", "HTTP/1.0 200 OK\r\nContent-Length: 0\r\n\r\n", "refused CHN02"),
            ("a header line without a colon", "HTTP/1.1 200 OK\r\nbroken\r\nContent-Length: 0\r\n\r\n", "refused CHN03"),
            ("a chunked body", "HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n0\r\n\r\n", "refused CHN04"),
            ("a body without a length", "HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\n\r\nabc", "refused CHN04"),
            ("a header block over 8 KiB", $"HTTP/1.1 200 OK\r\nX-Long: {new string('a', 9000)}\r\nContent-Length: 0\r\n\r\n", "refused CHN07"),
            ("bytes of another name", "HTTP/1.1 200 OK\r\nContent-Length: 5\r\n\r\nhello", "refused PKM20: the bytes do not hash to their name, so nothing was kept"),
        }) {
            var got = await Serve(head => response, Fetch);
            Assert.Equal($"1 {said}\n", got, what);
            Assert.True(!File.Exists(Path.Combine(mine, "objects", name)), $"{what}: nothing kept");
            Assert.Equal(0, Directory.GetFiles(Path.Combine(mine, "tmp")).Length, $"{what}: nothing left in tmp");
        }
        var request = "";
        await Serve(head => { request = head; return "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\n\r\n"; }, Fetch);
        Assert.Equal($"GET /o/{name} HTTP/1.1\r\nHost: 127.0.0.1:", request[..(request.IndexOf("Host: ", StringComparison.Ordinal) + 16)], "the request line and Host the stub sends");
        RangeIntoLargeBuffer(at, Digest.Of(bytes).Bytes.ToArray(), bytes[1000..1005]);
    }

    static unsafe void RangeIntoLargeBuffer(string at, byte[] digest, byte[] expected) {
        var merged = Compiler.X64.Linker.Merge(StubCode.AllModules);
        using var code = Native.Load(merged, ["Http.range"], merged.Externals.Where(e => e.Library.Length > 0)
            .ToDictionary(e => e.Name, e => System.Runtime.InteropServices.NativeLibrary.GetExport(System.Runtime.InteropServices.NativeLibrary.Load(e.Library), e.Symbol)));
        var (server, into, info) = (Encoding.ASCII.GetBytes(at + "\0"), new byte[16], new byte[128]);
        fixed (byte* s = server, d = digest, b = into, r = info) {
            Assert.Equal(0L, code.Call("Http.range", (nint)s, (nint)d, 1000L, 1004L, (nint)b, 1L << 32, (nint)r), "a small body fits a capacity of 4 GiB");
        }
        Assert.Bytes(expected, into[..expected.Length], "the ranged bytes read into it");
    }
}
