using System.Diagnostics;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

public static partial class StubLaws {
    static readonly bool Windows = OperatingSystem.IsWindows();
    internal static string Src => Path.Combine(Paths.Root, "src");

    static string SystemSources => Path.Combine(Src, "stub", Windows ? "win" : "linux");
    internal static IEnumerable<string> Sources => Players.StubSources(Paths.Root);

    static string[] Released(string description) =>
        ["--platform", .. Windows ? new[] { "windows", "--subsystem", "gui", "--product", "Puck", "--company", "ByteTerrace", "--version", "0.0.1.0", "--description", description } : ["linux"]];

    static readonly Lazy<string> Linked = new(() => Link("program", "puck", [.. Sources, .. Released("Puck")]));
    static readonly Lazy<string> Selector = new(() => Link("selector-program", "selector", [
        Path.Combine(Src, "std"), Path.Combine(Src, "stub", "gates.puck"), Path.Combine(Src, "stub", "faults.puck"), Path.Combine(Src, "stub", "cas.puck"),
        Path.Combine(Src, "stub", "http.puck"), Path.Combine(Src, "stub", "installs.puck"), Path.Combine(Src, "stub", "terminal.puck"), SystemSources, Path.Combine(Src, "selector"), .. Released("Puck launcher")]));

    internal static string LinkProgram(string name, string source) {
        var file = Path.Combine(Fresh(name), "program.puck");
        File.WriteAllText(file, source);
        return Link(name, "program", [Path.Combine(Src, "std"), Path.Combine(Src, "stub", "gates.puck"), Path.Combine(Src, "stub", "faults.puck"), SystemSources, file, "--platform", Windows ? "windows" : "linux"]);
    }

    static string Link(string directory, string name, string[] args) {
        var path = Path.Combine(Fresh(directory), Windows ? name + ".exe" : name);
        Assert.Equal(0, Compiler.Program.Run(["link", .. args, "--out", path]), $"puckc link failed for {name}");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    static string Fresh(string name) => Scratch.Fresh(Path.Combine("stub", name));
    internal sealed record Ran(int Exit, string Output);
    static Ran Run(params string[] args) => RunProgram(Linked.Value, args);
    static Ran Select(params string[] args) => RunProgram(Selector.Value, args);

    /// <summary>Links the launcher, for a law that is not to take the time itself.</summary>
    internal static void Make() => _ = Linked.Value;
    internal static Process Start(params string[] args) => Start(Linked.Value, args);

    /// <summary>Starts a program that ends with the laws, so that a law past its time leaves no window open.</summary>
    static Process Start(string path, string[] args) =>
        Process.Start(MachineTrials.Along(new ProcessStartInfo(path, args) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true }))!;

    internal static Ran RunProgram(string path, params string[] args) {
        using var p = Start(path, args);
        var output = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(60_000)) {
            p.Kill(true);
            throw new LawFailure($"{path} {string.Join(' ', args)} did not exit within a minute");
        }
        return new Ran(p.ExitCode, output.GetAwaiter().GetResult());
    }

    static void Says(Ran ran, int exit, string output, string what) {
        Assert.Equal(output, ran.Output, what);
        Assert.Equal(exit, ran.Exit, $"{what}: exit code");
    }

    /// <summary>Checks that the selector rolls back an unpromoted trial launcher, runs the active launcher, or falls back to the previous launcher when active is missing.</summary>
    internal static void WayBack() => WayBackAsync().GetAwaiter().GetResult();

    static async Task WayBackAsync() {
        foreach (var (reached, previous) in new[] { (false, true), (true, true), (true, false) }) {
            await using var channel = new TestChannel();
            channel.Release(1, StubA.Bytes, worlds: [("cave", WorldPlan([1], [2]))]);
            var store = StoreAt($"way-back-{reached}-{previous}", channel, StubA);
            var old = InstallRecord.Of(store);
            var record = old with { Server = reached ? channel.At : "", Active = Named("a launcher that nothing has"), Previous = previous ? old.Active : Digest.Zero };
            record.Write(store);
            var ran = Select(store.Replace('\\', '/'));
            var what = $"the channel {(reached ? "answers" : "is not there")}, {(previous ? "a" : "no")} previous launcher";
            Assert.True(previous ? ran.Exit == 0 && ran.Output.Contains("running the previous one", StringComparison.Ordinal) && ran.Output.Contains("release 1", StringComparison.Ordinal)
                : ran.Exit == 1 && ran.Output.Contains("is missing or damaged", StringComparison.Ordinal), $"{what}: exit {ran.Exit}: {ran.Output}");
            Assert.Equal(record.Active, InstallRecord.Of(store).Active, $"{what}: the launcher that the record wants");
        }
        await using (var channel = new TestChannel()) {
            channel.Release(1, StubA.Bytes);
            var store = StoreAt("way-back-trial", channel, StubA);
            byte[] staged = [.. StubA.Bytes, 0]; // the same program under another name
            var next = channel.Release(2, staged); // its node ends at once, so nothing promotes the launcher
            foreach (var b in channel.Objects) Put(store, b);
            PutStub(store, (Hex(Digest.Of(staged)), staged));
            var old = InstallRecord.Of(store);
            (old with { Trial = Digest.Of(staged), Tried = next.Name, TriedSequence = next.Sequence }).Write(store);
            foreach (var trial in new[] { $"release 2\nrolled back the trial stub {Hex(Digest.Of(staged))}\n", "" }) {
                Says(Select(store.Replace('\\', '/')), 0, trial + "head 2 was tried and rolled back; running the installed release\nrelease 1\n", "a start with a launcher that was on trial");
                var now = InstallRecord.Of(store);
                Assert.Equal((old.Active, Digest.Zero, 0u, next.Name), (now.Active, now.Trial, now.Attempts, now.Tried), "active, trial, attempts and tried after the trial");
            }
        }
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

    internal static readonly LayoutDescriptor Empty = new(LayoutRule.State, new StructType());

    // Builds a node plan where entry block 1 at arena offset 64 executes code entry 0's run export.
    internal static Plan NodePlan(Seq<CodeEntry> code, uint runOrdinal, PlanOs os) {
        var blocks = new Block[] {
            new("_world", Seq<string>.Empty, Empty.Hash, 0, 0, Block.None, Block.None, Block.None, Seq<uint>.Empty),
            new("node", Seq<string>.Empty, Empty.Hash, 64, 64, 0, Block.None, Block.None, Seq<uint>.Empty),
        };
        var budget = new Budget(0, 0, 0, 0, 0, 64 * 1024, 0, Seq<TimeTarget>.Empty) {
            MaxWorlds = 16,
            MaxRetiring = 2,
            Pools = new NodePool[] { new("code", 16 << 20), new("scratch", 4 << 20) },
        };
        return new Plan(PlanKind.Node, os, "node", 60, 4096, 1, runOrdinal, code, blocks, new uint[] { 1 }, Seq<Copy>.Empty,
            Seq<Seat>.Empty, Seq<Port>.Empty, Seq<PlanExport>.Empty, Seq<MigrationEntry>.Empty, 0, Seq<Copy>.Empty, Seq<TargetProgram>.Empty, budget);
    }

    // Builds a world plan with crossed code indices (instance 1 uses entry 1, instance 2 uses entry 0).
    internal static byte[] WorldPlan(byte[] imageA, byte[] imageB) {
        var blocks = new Block[] {
            new("_world", Seq<string>.Empty, Empty.Hash, 0, 0, Block.None, Block.None, Block.None, Seq<uint>.Empty),
            new("b", Seq<string>.Empty, Empty.Hash, 64, 64, 1, Block.None, Block.None, Seq<uint>.Empty),
            new("a", Seq<string>.Empty, Empty.Hash, 128, 64, 0, Block.None, Block.None, Seq<uint>.Empty),
        };
        var budget = new Budget(0, 0, 0, 0, 0, 64 * 1024, 0, Seq<TimeTarget>.Empty);
        return new Plan(PlanKind.World, PlanOs.Any, "probe", 60, 4096, Block.None, Block.None,
            new[] { new CodeEntry(Digest.Of(imageA), Seq<CodeSlot>.Empty), new CodeEntry(Digest.Of(imageB), Seq<CodeSlot>.Empty) }, blocks, new uint[] { 1, 2 },
            Seq<Copy>.Empty, Seq<Seat>.Empty, Seq<Port>.Empty, Seq<PlanExport>.Empty, Seq<MigrationEntry>.Empty, 0, Seq<Copy>.Empty, Seq<TargetProgram>.Empty, budget).Encode();
    }

    static (string Hex, byte[] Bytes) StubA => (Hex(Digest.Of(File.ReadAllBytes(Linked.Value))), File.ReadAllBytes(Linked.Value));
}
