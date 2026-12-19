using System.Diagnostics;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

public static partial class StubLaws {
    static readonly bool Windows = OperatingSystem.IsWindows();
    internal static string Src => Path.Combine(Paths.Root, "src");

    static string SystemSources => Path.Combine(Src, "stub", Windows ? "win" : "linux");
    internal static IEnumerable<string> Sources =>
        new[] { Path.Combine(Src, "std"), Path.Combine(Src, "stub"), SystemSources }
            .SelectMany(dir => Directory.GetFiles(dir, "*.puck")).Order(StringComparer.Ordinal)
            .Where(f => Path.GetFileName(f) != "root.puck").Append(Path.Combine(Src, "stub", "test-root", "root.puck"));

    static string[] Released(string description) =>
        ["--platform", .. Windows ? new[] { "windows", "--subsystem", "gui", "--product", "Puck", "--company", "ByteTerrace", "--version", "0.0.1.0", "--description", description } : ["linux"]];

    static readonly Lazy<string> Linked = new(() => Link("program", "puck", [.. Sources, .. Released("Puck")]));
    static readonly Lazy<string> Selector = new(() => Link("selector-program", "selector", [
        Path.Combine(Src, "std"), Path.Combine(Src, "stub", "gates.puck"), Path.Combine(Src, "stub", "cas.puck"),
        Path.Combine(Src, "stub", "http.puck"), SystemSources, Path.Combine(Src, "selector"), .. Released("Puck launcher")]));

    internal static string LinkProgram(string name, string source) {
        var file = Path.Combine(Fresh(name), "program.puck");
        File.WriteAllText(file, source);
        return Link(name, "program", [Path.Combine(Src, "std"), Path.Combine(Src, "stub", "gates.puck"), SystemSources, file, "--platform", Windows ? "windows" : "linux"]);
    }

    static string Link(string directory, string name, string[] args) {
        var path = Path.Combine(Fresh(directory), Windows ? name + ".exe" : name);
        Assert.Equal(0, Compiler.Program.Main(["link", .. args, "--out", path]), $"puckc link of {name}");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    // A folder with letters of two alphabets in its name, and in it files with the names of Windows' libraries that none of our programs may load.
    static string Fresh(string name) {
        var dir = Scratch.Fresh(Path.Combine("stub", name, "Ā漢"));
        foreach (var d in new[] { "winmm", "bcrypt", "wintrust", "user32", "vulkan-1", "xinput1_4" }) File.WriteAllText(Path.Combine(dir, d + ".dll"), "not a library");
        return dir;
    }
    internal sealed record Ran(int Exit, string Output);
    static Ran Run(params string[] args) => RunProgram(Linked.Value, args);
    static Ran Select(params string[] args) => RunProgram(Selector.Value, args);

    internal static Process Start(params string[] args) => Start(Linked.Value, args);

    static Process Start(string path, string[] args) =>
        Process.Start(new ProcessStartInfo(path, args) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;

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

    internal static readonly LayoutDescriptor Empty = new(LayoutRule.State, new StructType());

    // A node plan: entry block 1 at arena offset 64 runs code entry 0's export run.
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

    // A world plan of two code entries whose instances name them crosswise: instance 1 is entry 1, instance 2 entry 0.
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

    static InstallRecord RecordOf(string store) {
        using var reader = new StreamReader(new FileStream(Path.Combine(store, "install"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return InstallRecord.Parse(reader.ReadToEnd());
    }
    static (string Hex, byte[] Bytes) StubA => (Hex(Digest.Of(File.ReadAllBytes(Linked.Value))), File.ReadAllBytes(Linked.Value));
}
