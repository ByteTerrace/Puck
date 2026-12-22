using System.Globalization;
using System.Numerics;
using Puck.Compiler.X64;

namespace Puck.Compiler;

/// <summary>
/// Implements <c>puckc ask Module.function --code [--upper]</c>, printing disassembly with per-instruction latency, µops, and per-statement usual cycles.
/// </summary>
/// <remarks>
/// Baseline target uses Zen 2 (<see cref="Zen2.Core"/>); <c>--upper</c> uses Zen 4 (<see cref="Zen4.Core"/>). When world call records include the function, prints call rate, branch true/evaluated ratios, loop iterations per entry, and estimated ns/tick (<c>spec/budget.md §2</c>).
/// </remarks>
public static class CodeListing {
    /// <summary>Assumed iteration count for loops whose trip count is statically unknown.</summary>
    const ulong Taken = Cost.Few;

    /// <param name="upper">
    /// True to compile standalone for <see cref="Tier.Upper"/> with standard callees inlined and estimate on <see cref="Zen4.Core"/>; false to compile for <see cref="Tier.Low"/> and estimate on <see cref="Zen2.Core"/>.
    /// </param>
    /// <param name="paths">The program whose function is asked for, or <see langword="null"/> for the standard library alone.</param>
    public static IReadOnlyList<Diagnostic> Say(string home, string asked, bool upper, Action<string> say, IReadOnlyList<string>? paths = null) {
        var (tier, core, end) = upper ? (Tier.Upper, Zen4.Core, "upper target") : (Tier.Low, Zen2.Core, "baseline target");
        var files = Files.Find(paths ?? [Programs.Standard!]);
        var root = paths is null ? home : Files.Root(files);
        var made = new Session().Compile([.. files.Select(f => Files.Read(root, f))], true);
        if (made.All.Count > 0) return made.All;
        var dot = asked.IndexOf('.');
        if (dot < 0 || !made.Modules.TryGetValue(asked[..dot], out var m) || m.Machine is null) {
            say($"No {(paths is null ? "standard " : "")}module found in `{asked}`. Specify `Module.function`, for example `Bits.spread2` or `Integers.align_up'u64`{(paths is null ? ", and the paths of a program for a function of its own" : "")}.");
            return [];
        }
        var name = asked[(dot + 1)..];
        MachineCode Alone(string f) => Linker.Compile(Inliner.Run(Bodies.Linked(m.Pir!, [f], n => made.Modules.GetValueOrDefault(n)?.Pir), [f]), [f], false, tier: tier);
        // For generic functions, select the requested specialization or the widest fitting 64 bits.
        var (code, function) = (m.Machine, name);
        if (m.Interface.Generics.FirstOrDefault(g => g.Name == name.Split('\'')[0]) is { } generic) {
            var versions = generic.Versions.ToList();
            var chosen = name.Contains('\'') ? versions.FirstOrDefault(v => v.As.Name == name)
                : versions.Where(v => Pir.PType.Of(v.Choice.Kind).Width <= 64).DefaultIfEmpty(versions[0]).MaxBy(v => Pir.PType.Of(v.Choice.Kind).Width);
            if (chosen.As is null) {
                say($"`{asked}` does not match any specialization of `{m.Name}.{generic.Name}`. Available: {string.Join(", ", versions.Select(v => $"`{m.Name}.{v.As.Name}`"))}.");
                return [];
            }
            function = chosen.As.Name;
            code = Alone(function);
        } else if (code.Functions.All(f => f.Name != name)) {
            say($"Module `{m.Name}` has no compiled function `{name}`. Available: {string.Join(", ", code.Functions.Select(f => f.Name).Where(n => !n.Contains(' ')).Order(StringComparer.Ordinal))}.");
            return [];
        } else if (upper) {
            code = Alone(function);
        }
        var placed = code.Function(function);
        // Callees in other modules are still estimated from their baseline-target (Tier.Low) code even under --upper.
        var cost = new Cost(code, core) { Elements = Taken, Others = e => made.Modules.TryGetValue(e.Library, out var x) && x.Machine is { } c ? new Cost(c, core) { Elements = Taken } : null };
        var (usual, longest) = Prices.Priced(made.Modules, m, code, function, core);
        var spent = cost.Lines(function);
        var instructions = Instruction.All(code.Text, placed.Offset, placed.Offset + placed.Size);
        say($"{m.Name}.{function} for the {end} ({core.Name}), compiled {(upper ? "standalone for this target" : "standalone as in timing baselines")}: {placed.Size} {(placed.Size == 1 ? "byte" : "bytes")}, " +
            $"{instructions.Count} {(instructions.Count == 1 ? "instruction" : "instructions")}; usual {usual} ns, longest {longest} ns{(cost.IsUnknown ? $" (below, loops with unknown trip counts assume {Taken} iterations)" : "")}");

        // Attach recorded calls per tick, branch ratios, and loop iterations to source statements.
        // A version of a function of another module, such as `Maps.put'u32'u32`, says places in that one's source.
        var (whose, plain) = function.Split('\'')[0] is var bare && bare.IndexOf('.') is > 0 and var stop && made.Modules.TryGetValue(bare[..stop], out var maker) ? (maker, bare[(stop + 1)..]) : (m, bare);
        var source = whose.Symbol!.Source;
        var statements = placed.Lines.Select(l => l.Statement).Where(s => s > 0).Distinct().Order().ToArray();
        int Statement(int mark) => statements.LastOrDefault(s => s <= mark, statements.FirstOrDefault());
        var notes = new Dictionary<int, List<string>>();
        double? calls = null;
        var pooled = CallRecords.Pooled(home);
        if (pooled.TryGetValue($"{m.Name}.{function}", out var pool) && pool.Ticks > 0 && m.Pir!.Functions.FirstOrDefault(f => f.Name == function) is { } pir) {
            calls = (double)pool.Calls / pool.Ticks;
            var bottom = CallRecords.Base(pir);
            foreach (var ((what, at), each) in pool.Counts.OrderBy(c => c.Key)) {
                (notes.TryGetValue(Statement(bottom + at), out var n) ? n : notes[Statement(bottom + at)] = []).AddRange(each.Select(c => what switch {
                    CallRecords.What.Ask => $"evaluated {c.Whole}, true {c.Mean:0.00}",
                    CallRecords.What.Loop => $"iterations {c.Mean:0.0}/run",
                    _ => $"quotient {c.Mean:0.0} bits",
                }));
            }
            var call = Usuals.Worlds(m, function, made.Modules, pooled, core, tier).Alone / 1e3;
            say($"Worlds call `{m.Name}.{function}` {calls:0.00} times/tick, {call:0.0} ns/call by the branches and turns that they took ({calls * call:0.00} ns/tick)");
        } else {
            say($"No world call records call `{m.Name}.{function}`.");
        }

        var constants = Constants(made.Modules, whose, plain);
        // Statements that emit no instructions share an offset with the following statement.
        var lines = placed.Lines.GroupBy(l => l.At).ToDictionary(g => g.Key, g => g.Last().Statement);
        int? now = null;
        if (!lines.ContainsKey(0)) say("\nentry");
        foreach (var i in instructions) {
            if (lines.TryGetValue(i.At - placed.Offset, out var statement) && statement != now) {
                now = statement;
                var (line, column) = source.Position(statement);
                var text = source.Text[statement..].Split('\n')[0].Trim();
                var cycles = spent.GetValueOrDefault(statement);
                var heat = calls is { } c && !cost.IsUnknown ? $", {c * cycles / core.Gigahertz:0.00} ns/tick" : "";
                var said = notes.TryGetValue(statement, out var n) ? "; " + string.Join("; ", n) : "";
                say($"\n{source.Path}:{line}  {(text.Length > 60 ? text[..57] + "..." : text)}  ({cycles:0.0} usual cycles{heat}{said})");
            }
            var t = core.Of(i);
            var named = code.Fixups.FirstOrDefault(x => x.At >= i.At && x.At < i.Next) is { Target.Name: { } target } fix && fix.Next == i.Next ? target : null;
            var printed = Listing.Text(i, code.Text, placed.Offset, named);
            // Execution units (t.Places) are not yet printed alongside latency, uops, and holding cycles.
            // The number in the instruction, by the name that the source gives it.
            var known = Listing.Immediate(i) is > 0 and var bytes ? string.Join(", ", constants.Where(c => Holds(i.Immediate, bytes, c.Value)).Select(c => c.Said)) : "";
            say(string.Create(CultureInfo.InvariantCulture, $"  {i.At - placed.Offset:x4}  {printed,-44}  {t.Latency,2} cycles  {t.Counts} uop{(t.Counts == 1 ? "" : "s")}{(t.Holds > 1 ? $", holds {t.Holds}" : "")}{(known.Length > 0 ? $"  ; {known}" : "")}"));
        }
        return [];
    }

    /// <summary>The longest formula that is written out beside a constant's name.</summary>
    const int MostFormula = 48;

    /// <summary>
    /// The constants of one number that <paramref name="function"/> of <paramref name="m"/> reads, by itself or in a function that it calls, since a call may
    /// stand in the code as its body: each with what it is worth and with its name as the function would write it, followed by its formula where it has one.
    /// Only these are looked for in the code. A number that no such constant is worth stays bare, and so does one that the compiler made of a constant.
    /// </summary>
    static List<(BigInteger Value, string Said)> Constants(IReadOnlyDictionary<string, ModuleProduct> modules, ModuleProduct m, string function) {
        var found = new List<(BigInteger, string)>();
        var (walked, named) = (new HashSet<(string, string)>(), new HashSet<(string, string)>());
        void Walk(ModuleProduct of, string f) {
            if (!walked.Add((of.Name, f)) || of.Symbol is not { } symbol) return;
            foreach (var r in symbol.References.Where(r => r.Owner == f && r.Member is null)) {
                if ((r.Module.Length == 0 ? of : modules.GetValueOrDefault(r.Module)) is not { Symbol: { } there } home) continue;
                if (r.Use == Uses.Calls) {
                    Walk(home, r.Name);
                } else if (r.Use == Uses.Reads && there.WorthBits.TryGetValue(r.Name, out var worth) && named.Add((home.Name, r.Name))) {
                    var item = there.Syntax.Nodes.FirstOrDefault(n => n.Kind == SyntaxKind.Constant && n.Declared is { } token && n.TextOf(token) == r.Name);
                    var formula = item.Tree is not null && item.Nodes is [.., var value] ? string.Join(' ', value.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) : "";
                    var name = home.Name == m.Name ? r.Name : $"{home.Name}.{r.Name}";
                    found.Add((Pir.Literals.Value(worth.Type, worth.Bits), formula.Length is 0 or > MostFormula || formula == there.Worth.GetValueOrDefault(r.Name) ? name : $"{name} = {formula}"));
                }
            }
        }
        Walk(m, function);
        return found;
    }

    /// <summary>Whether the <paramref name="bytes"/> of a number in an instruction are those of <paramref name="value"/>, which they can hold whole.</summary>
    static bool Holds(long immediate, int bytes, BigInteger value) {
        var size = BigInteger.One << (8 * bytes);
        return value >= -(size >> 1) && value < size && ((value % size) + size) % size == ((immediate % size) + size) % size;
    }
}
