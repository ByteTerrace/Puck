using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>Node plans from source (spec/lang.md §7, spec/plan.md §2): the vectors' bytes, and an arena that migrates as a world's does.</summary>
public static class NodePlanLaws {
    internal static string Fixture => File.ReadAllText(Path.Combine(Paths.Root, "bootstrap", "Compiler", "fixtures", "node", "node.puck")).ReplaceLineEndings("\n");

    static Compiled Compile(Session session, string text) {
        var c = session.Compile([new Source("node.puck", text)], true);
        Assert.True(c.Succeeded, $"the node composes:\n{string.Join("\n", c.Diagnostics)}");
        return c;
    }

    /// <summary>
    /// The fixture's two nodes against spec/vectors/plan, byte for byte. The vectors name stand-ins for the two images, and
    /// the model's 64 KiB for the stack; every other byte is the composer's.
    /// </summary>
    [LawSource]
    public static IEnumerable<Law> Vectors() {
        foreach (var (node, vector, image) in new[] { ("Windows", "node-win", "image os.win"), ("Linux", "node-linux", "image os.linux") }) {
            yield return new Law($"products/plan-{vector}", () => {
                var made = Compile(new Session(), Fixture);
                var plan = made.Worlds.Single(w => w.World == node).Plan;
                Assert.Equal((made.Modules["os"].Image, made.Modules["sched"].Image), (plan.Code[0].Image, plan.Code[1].Image), "the code table: os, then sched, which calls it");
                Assert.True(plan.Budget.StackBytes > 64 * 1024, $"the stack is proved, {plan.Budget.StackBytes} bytes: the host's 64 KiB (spec/budget.md §2) and our own frames");
                var named = plan with {
                    Code = new[] { new CodeEntry(Slice.StandIn(image), plan.Code[0].Slots), new CodeEntry(Slice.StandIn("image sched"), plan.Code[1].Slots) },
                    Budget = plan.Budget with { StackBytes = 64 * 1024 },
                };
                Assert.Equal(Plans.Named(vector), named, $"the composed plan's records against plan/{vector}");
                Assert.Bytes(Hex.ReadVector(File.ReadAllText(Path.Combine(Paths.Vectors, "plan", $"{vector}.hex"))), named.Encode(), $"the composed plan against spec/vectors/plan/{vector}.hex");
            });
        }
    }

    /// <summary>An edit to the node's own state: its arena's migration is derived, and carries what the node kept.</summary>
    [Law("products/node-migrates")]
    public static void Migrates() {
        var session = new Session();
        var text = Fixture.Replace("  generation: u64 = 0\n", "  generation: u64 = 0\n  table: [Entry; 3] = 0\n", StringComparison.Ordinal)
            .Replace("cell context\n", "cell context\nstruct Entry { id: [u8; 4] ticks: u32 }\n", StringComparison.Ordinal);
        var first = Compile(session, text).Worlds.Single(w => w.World == "Windows");
        session.Accept(first);
        var edited = text.Replace("  worlds: u32 = 0\n", "  started: u32 = 7\n  worlds: u32 = 0\n", StringComparison.Ordinal).Replace("ticks: u32 }", "ticks: u64 }", StringComparison.Ordinal);
        var second = Compile(session, edited).Worlds.Single(w => w.World == "Windows");
        var program = second.Plan.Migrations.Single();
        Assert.Equal(first.Plan.ArenaDigest, program.From, "the migration is from the running node's arena");
        var old = Arena.Genesis(first.Plan, first.Layout, Slice.World);
        var at = (int)first.Plan.Blocks[1].Offset;
        new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 9, 0, 0, 0, 0, 0, 0, 0, 1, 2, 3, 4, 250, 255, 0, 0, 5, 6, 7, 8, 11, 0, 0, 0 }.CopyTo(old, at);
        var next = Arena.Migrate(program.Program, old, second.Plan, d => second.Layouts.TryGetValue(d, out var l) ? l : first.Layout(d), Slice.World, 1).AsSpan((int)second.Plan.Blocks[1].Offset);
        Assert.Bytes([7, 0, 0, 0, 3, 0, 0, 0, 9, 0, 0, 0, 0, 0, 0, 0, 1, 2, 3, 4, 0, 0, 0, 0, 250, 255, 0, 0, 0, 0, 0, 0, 5, 6, 7, 8, 0, 0, 0, 0, 11], next[..41].ToArray(), "the new field's default, the numbers, and each entry with its ticks widened");
    }

    /// <summary>The world table's length and the plan's limit are one number; a pool beyond the usual five goes through as data.</summary>
    [Law("products/node-table")]
    public static void Table() {
        var text = Fixture.Replace("  worlds: u32 = 0\n", "  worlds: [Entry; 4] = 0\n", StringComparison.Ordinal).Replace("cell context\n", "cell context\nstruct Entry { id: [u8; 32] ticks: u64 }\n", StringComparison.Ordinal)
            .Replace("  node.worlds = load(u32, boot + 88)\n", "", StringComparison.Ordinal).Replace("code 16 MiB,", "audio 2 MiB, code 16 MiB,", StringComparison.Ordinal);
        var c = new Session().Compile([new Source("node.puck", text)], true);
        Assert.Equal("W011", string.Join(' ', c.Diagnostics.Select(d => d.Code)), $"16 worlds in a table of 4:\n{string.Join("\n", c.Diagnostics)}");
        Assert.True(Diagnostics.Apply(c.Diagnostics[0].Source, c.Diagnostics).Contains("worlds 4\n", StringComparison.Ordinal), "the fix takes the table's length");
        var made = Compile(new Session(), text.Replace("worlds 16\n", "worlds 4\n", StringComparison.Ordinal));
        Assert.Equal(4u, made.Worlds[0].Plan.Budget.MaxWorlds, "the fix's limit");
        Assert.Equal("audio code gpu scratch staging worlds", string.Join(' ', made.Worlds[0].Plan.Budget.Pools.Select(p => p.Name)), "the pools, sorted");
    }

    /// <summary>A node's head is written and read back beside a world's, so the next compose migrates from it.</summary>
    [Law("products/node-resumes")]
    public static void Resumes() {
        var directory = Directory.CreateTempSubdirectory("puckc-node-").FullName;
        try {
            var made = Compile(new Session(), Fixture);
            Files.Write(directory, made);
            foreach (var w in made.Worlds) {
                Assert.Equal(w.Plan, Files.Load(directory, w.World)!.Plan, $"the head of {w.World}");
            }
        } finally {
            Directory.Delete(directory, true);
        }
    }
}
