using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>Leaves of a module what is called, puts small functions into those that call them (<c>src/compiler/inliner.puck</c>), and tells the others what every call hands over.</summary>
/// <remarks>
/// Imported functions that travel (<see cref="ModuleProduct.Travels"/>) are put in like local ones. Other imports stay calls, so the plan can bind them. Entry points keep their names and signatures.
/// </remarks>
public static class Inliner {
    /// <summary>Returns the module reachable from <paramref name="roots"/> after inlining eligible calls and verifying the result.</summary>
    /// <param name="keep">Functions (as <c>Module.name</c> without a generic specialization suffix) whose calls are not inlined so recorded call and branch statistics stay in their own bodies.</param>
    public static Module Run(Module m, IReadOnlyList<string> roots, Func<string, bool>? keep = null) {
        m = Reached(Versions.Made(m), roots);
        HashSet<string> kept = [.. roots, .. m.Functions.SelectMany(f => Bodies.Own.Of(f).Sites.Addressed)];
        var made = Rows.Inlined(m, f => (kept.Contains(f.Name) ? Rows.Says.Kept : 0) | (Stays(f) ? Rows.Says.Stays : 0));
        var done = ArgumentRanges.Run(Reached(made, roots), kept);
        Verifier.Verify(done);
        return done;

        // A recording build keeps each call of these, so that their one body notes them all.
        bool Stays(Function f) {
            var named = (f.Name.Contains('.') ? f.Name : m.Name + "." + f.Name).Split('\'')[0];
            return (CallRecords.Recorded?.Records(m.Name, f.Name) == true || keep?.Invoke(named) == true) && CallRecords.Recording.Keepable(f);
        }
    }

    /// <summary>Returns whether <paramref name="f"/> passes or returns a <c>u64x4</c>, which would be scalarized across a call boundary and must be inlined.</summary>
    static bool InParts(Function f) => f.Params.Select(p => p.Type).Concat(f.Results).Any(t => t is { Kind: Kind.U64, Lanes: 4 });

    /// <summary>Rejects a module that still contains a direct call to a local function passing or returning <c>u64x4</c>.</summary>
    public static void Refuse(Module m) {
        foreach (var f in m.Functions) {
            if (Rewrite.All(f.Body).OfType<Call>().FirstOrDefault(c => m.Functions.FirstOrDefault(g => g.Name == c.Callee) is { } g && InParts(g)) is { } call) {
                // The Inliner reads the body as it was; cleanup can remove a dead stack buffer before Refuse runs.
                throw new Refusal("R013", $"`{f.Name}` calls `{call.Callee}`, which passes or returns `u64x4` and must be inlined. {(Rewrite.All(m.Functions.First(g => g.Name == call.Callee).Body).Any(i => i is Pir.Stack)
                    ? "Move `stack(...)` to the caller and pass its address." : "Remove `stack(...)` or reduce combined cost below 2048 operations.")}");
            }
        }
    }

    /// <summary>Returns the slice of <paramref name="m"/> containing only functions reachable from <paramref name="roots"/> and the tables, cells, and externals they reference.</summary>
    public static Module Reached(Module m, IEnumerable<string> roots) {
        var all = m.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var waiting = new Stack<string>(roots);
        while (waiting.TryPop(out var name)) {
            if (reached.Add(name) && all.TryGetValue(name, out var f)) {
                foreach (var symbol in Bodies.Own.Of(f).Uses) {
                    waiting.Push(symbol);
                }
            }
        }
        return m with {
            PushBlocks = Seq<PushBlock>.Empty,
            Functions = m.Functions.Where(f => reached.Contains(f.Name)).ToArray(),
            Tables = m.Tables.Where(t => reached.Contains(t.Name)).ToArray(),
            Cells = m.Cells.Where(reached.Contains).ToArray(),
            Externals = m.Externals.Where(e => reached.Contains(e.Name)).ToArray(),
        };
    }
}
