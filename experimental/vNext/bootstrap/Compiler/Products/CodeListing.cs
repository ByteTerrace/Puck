using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Puck.Compiler.X64;
using Puck.Formats;

namespace Puck.Compiler;

/// <summary>
/// Implements <c>puckc ask Module.function --code [--upper]</c>, printing disassembly with per-instruction latency, µops, and per-statement usual cycles.
/// </summary>
/// <remarks>
/// Baseline target uses Zen 2 (<see cref="Zen2.Core"/>); <c>--upper</c> uses Zen 4 (<see cref="Zen4.Core"/>). When world call records include the function, prints call rate, branch true/evaluated ratios, loop iterations per entry, and estimated ns/tick (<c>spec/budget.md §2</c>).
/// </remarks>
public static class CodeListing {
    /// <summary>The machine code of a function with all that it calls and nothing else.</summary>
    static MachineCode Alone(IReadOnlyDictionary<string, ModuleProduct> modules, ModuleProduct of, string function, Tier tier) =>
        Linker.Compile(Inliner.Run(Bodies.Linked(of.Pir!, [function], n => modules.GetValueOrDefault(n)?.Pir), [function]), [function], false, tier: tier);

    /// <summary>Names the machine code of a function with all that it calls, their tables included, by 12 digits of its SHA-256. A time that was measured holds for as long as this is the same: a row of
    /// <c>spec/best.txt</c> has it beside its number.</summary>
    public static string Identity(IReadOnlyDictionary<string, ModuleProduct> modules, ModuleProduct of, string function, Tier tier) =>
        Alone(modules, of, function, tier) is var code ? $"{Digest.Of([.. code.Text, .. code.Tables])}"[..12] : "";

    /// <param name="upper">
    /// True to compile standalone for <see cref="Tier.Upper"/> with standard callees inlined and estimate on <see cref="Zen4.Core"/>; false to compile for <see cref="Tier.Low"/> and estimate on <see cref="Zen2.Core"/>.
    /// </param>
    /// <param name="paths">The program whose function is asked for, or <see langword="null"/> for the standard library alone.</param>
    public static IReadOnlyList<Diagnostic> Say(string home, string asked, bool upper, Action<string> say, IReadOnlyList<string>? paths = null) {
        var (tier, core, end) = upper ? (Tier.Upper, Zen4.Core, "upper target") : (Tier.Low, Zen2.Core, "baseline target");
        var files = Files.Find(paths ?? [Programs.Standard!]);
        var root = paths is null ? home : Files.Root(files);
        var (all, dot, standard) = (files.Select(f => Files.Read(root, f)).ToList(), asked.IndexOf('.'), new Session());
        // A link in a comment can lead to a module that the function does not need.
        var session = new Session { Beyond = name => all.Find(s => Regex.IsMatch(s.Text, $@"(?m)^(raw )?(module|interface) {name}\b")) ?? standard.Beyond(name) };
        var made = session.Compile(Files.Needed(all, asked[..Math.Max(dot, 0)]), true);
        if (made.All.Count > 0) return made.All;
        if (dot < 0 || !made.Modules.TryGetValue(asked[..dot], out var m) || m.Machine is null) {
            say($"No {(paths is null ? "standard " : "")}module found in `{asked}`. Specify `Module.function`, for example `Bits.spread2` or `Integers.align_up'u64`{(paths is null ? ", and the paths of a program for a function of its own" : "")}.");
            return [];
        }
        var name = asked[(dot + 1)..];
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
            code = Alone(made.Modules, m, function, tier);
        } else if (code.Functions.All(f => f.Name != name)) {
            say($"Module `{m.Name}` has no compiled function `{name}`. Available: {string.Join(", ", code.Functions.Select(f => f.Name).Where(n => !n.Contains(' ')).Order(StringComparer.Ordinal))}.");
            return [];
        } else if (upper) {
            code = Alone(made.Modules, m, function, tier);
        }
        var placed = code.Function(function);
        // The functions of the node and of the compiler run in no tick and have loops in calls in loops, where each loop multiplies the work of the estimate: a tenth more or less is near enough there.
        var watched = m.Source!.Standard || all.Exists(s => Regex.IsMatch(s.Text, @"(?m)^world ")) ? 32 : 8;
        var cost = Cost.Of(code, core, made.Modules, tier, Cost.Few, watched: watched);
        var spent = cost.Lines(function);
        var (usual, longest) = Prices.Priced(made.Modules, m, code, function, core, watched);
        static string Said(CallTime time) => time.Text(n => string.Create(CultureInfo.InvariantCulture, $"{n:0.0} ns"));
        var instructions = Instruction.All(code.Text, placed.Offset, placed.Offset + placed.Size);
        say($"{m.Name}.{function} for the {end} ({core.Name}), compiled {(upper ? "standalone for this target" : "standalone as in timing baselines")}: {placed.Size} {(placed.Size == 1 ? "byte" : "bytes")}, " +
            $"{instructions.Count} {(instructions.Count == 1 ? "instruction" : "instructions")}; usual {Said(usual)}, longest {Said(longest)}{(cost.IsUnknown ? $" (below, loops with unknown trip counts assume {Cost.Few} iterations)" : "")}; its code with what it calls is {Identity(made.Modules, m, function, tier)}");

        // Attach recorded calls per tick, branch ratios, and loop iterations to source statements.
        // A version of a function of another module, such as `Maps.put'u32'u32`, says places in that one's source.
        var (whose, plain) = function.Split('\'')[0] is var bare && bare.IndexOf('.') is > 0 and var stop && made.Modules.TryGetValue(bare[..stop], out var maker) ? (maker, bare[(stop + 1)..]) : (m, bare);
        var source = whose.Source!;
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
            var call = CallTime.Of(Usuals.Worlds(m, function, made.Modules, pooled, core, tier).Alone);
            say($"Worlds call `{m.Name}.{function}` {calls:0.00} times/tick, {(call.Kind == CallTime.Kinds.NoLimit ? $"{call}: a loop without a limit was not counted" : $"{Said(call)}/call by the branches and turns that they took ({calls * call.Call:0.00} ns/tick)")}");
        } else {
            say($"No world call records call `{m.Name}.{function}`.");
        }

        foreach (var line in Listed(code, placed, cost, spent, Constants(n => made.Modules.GetValueOrDefault(n) is { } s ? (s, session.NamesOf(s)) : null, whose.Name, plain), (statement, cycles) => {
            var (line, _) = source.Position(statement);
            var heat = calls is { } c && !cost.IsUnknown ? $", {c * cycles / core.Gigahertz:0.00} ns/tick" : "";
            return $"\n{source.Shown}:{line}  {First(source, statement)}  ({cycles:0.0} usual cycles{heat}{(notes.TryGetValue(statement, out var n) ? "; " + string.Join("; ", n) : "")})";
        })) say(line);
        return [];
    }

    /// <summary>The first line of a statement, without the bracket that closes the function around it.</summary>
    static string First(Source source, int statement) {
        var text = source.Text[statement..].Split('\n')[0].Trim();
        if (text.EndsWith(" }", StringComparison.Ordinal) && text.Count(c => c == '}') > text.Count(c => c == '{')) text = text[..^2];
        return text.Length > 60 ? text[..57] + "..." : text;
    }

    /// <summary>The instructions of a function with the cycles and µops of each, below the statements that they were made of.</summary>
    /// <param name="spent">The usual cycles of the statements (<see cref="Cost.Lines"/>).</param>
    /// <param name="head">The line of a statement, from where it begins and its usual cycles.</param>
    static IEnumerable<string> Listed(MachineCode code, PlacedFunction placed, Cost cost, Dictionary<int, double> spent, List<(BigInteger Value, string Said)> constants, Func<int, double, string> head) {
        // Statements that emit no instructions share an offset with the following statement.
        var lines = placed.Lines.GroupBy(l => l.At).ToDictionary(g => g.Key, g => g.Last().Statement);
        int? now = null;
        if (!lines.ContainsKey(0)) yield return "\nentry";
        foreach (var i in Instruction.All(code.Text, placed.Offset, placed.Offset + placed.Size)) {
            if (lines.TryGetValue(i.At - placed.Offset, out var statement) && statement != now) {
                now = statement;
                yield return head(statement, spent.GetValueOrDefault(statement));
            }
            var t = cost.Core.Of(i);
            var named = code.Fixups.FirstOrDefault(x => x.At >= i.At && x.At < i.Next) is { Target.Name: { } target } fix && fix.Next == i.Next ? target : null;
            // The number in the instruction, by the name that the source gives it.
            var known = Listing.Immediate(i) is > 0 and var bytes ? string.Join(", ", constants.Where(c => Holds(i.Immediate, bytes, c.Value)).Select(c => c.Said)) : "";
            yield return string.Create(CultureInfo.InvariantCulture, $"  {i.At - placed.Offset:x4}  {Listing.Text(i, placed.Offset, named),-44}  {t.Latency,2} cycles  {t.Counts} uop{(t.Counts == 1 ? "" : "s")}{(t.Holds > 1 ? $", holds {t.Holds}" : "")}{(known.Length > 0 ? $"  ; {known}" : "")}");
        }
    }

    /// <summary>The instructions of a longer leaf are not shown in the reference: with the statements that they were made of they would be longer than a screen.</summary>
    const int Screen = 40;

    /// <summary>The machine code of a function that calls nothing, folded away for its page in the reference, or an empty text where it is longer than a screen.</summary>
    internal static string Folded(ModuleProduct m, string function, Cost cost, Func<string, (ModuleProduct, IEnumerable<Reference>)?> known) {
        var placed = cost.Code.Function(function);
        var steps = Instruction.All(cost.Code.Text, placed.Offset, placed.Offset + placed.Size);
        if (steps.Count > Screen || steps.Any(i => i.IsCall)) return "";
        var cycles = cost.Time(function, false) * cost.Core.Gigahertz / 1000;
        var text = string.Join('\n', Listed(cost.Code, placed, cost, cost.Lines(function), Constants(known, m.Name, function.Split('\'')[0]), (statement, cycles) => $"; {First(m.Source!, statement)}{(cycles >= 0.05 ? $"  ({cycles:0.0} cycles)" : "")}")).TrimStart('\n');
        return string.Create(CultureInfo.InvariantCulture, $"<details>\n<summary>Machine code on {cost.Core.Name}{(function.IndexOf('\'') is > 0 and var at ? $", for `{function[(at + 1)..]}`" : "")}: {steps.Count} {(steps.Count == 1 ? "instruction" : "instructions")}, {placed.Size} {(placed.Size == 1 ? "byte" : "bytes")}, {cycles:0.0} cycles</summary>\n\n```asm\n{text}\n```\n\n</details>");
    }

    /// <summary>The longest formula that is written out beside a constant's name.</summary>
    const int MostFormula = 48;

    /// <summary>
    /// The constants of one number that <paramref name="function"/> of <paramref name="module"/> reads, by itself or in a function that it calls, since a call may
    /// stand in the code as its body: each with what it is worth and with its name as the function would write it, followed by its formula where it has one.
    /// Only these are looked for in the code. A number that no such constant is worth stays bare, and so does one that the compiler made of a constant.
    /// </summary>
    static List<(BigInteger Value, string Said)> Constants(Func<string, (ModuleProduct, IEnumerable<Reference>)?> known, string module, string function) {
        var found = new List<(BigInteger, string)>();
        var (walked, named) = (new HashSet<(string, string)>(), new HashSet<(string, string)>());
        void Walk(string of, string f) {
            if (!walked.Add((of, f)) || known(of) is not var (_, references)) return;
            foreach (var r in references.Where(r => r.Owner == f && r.Member is null)) {
                var home = r.Module.Length == 0 ? of : r.Module;
                if (r.Use == Uses.Calls) {
                    Walk(home, r.Name);
                } else if (r.Use == Uses.Reads && known(home) is var (there, _) && there.Inside.Numbers.TryGetValue(r.Name, out var worth) && named.Add((home, r.Name))) {
                    var item = there.Inside.Syntax.Nodes.FirstOrDefault(n => n.Kind == SyntaxKind.Constant && n.Declared is { } token && n.TextOf(token) == r.Name);
                    var formula = item.Tree is not null && item.Nodes is [.., var value] ? string.Join(' ', value.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) : "";
                    var name = home == module ? r.Name : $"{home}.{r.Name}";
                    found.Add((Pir.Literals.Value(worth.Type.Pir!, worth.Values[0]), formula.Length is 0 or > MostFormula || formula == there.Inside.Worth(r.Name) ? name : $"{name} = {formula}"));
                }
            }
        }
        Walk(module, function);
        return found;
    }

    /// <summary>Whether the <paramref name="bytes"/> of a number in an instruction are those of <paramref name="value"/>, which they can hold whole.</summary>
    static bool Holds(long immediate, int bytes, BigInteger value) {
        var size = BigInteger.One << (8 * bytes);
        return value >= -(size >> 1) && value < size && ((value % size) + size) % size == ((immediate % size) + size) % size;
    }
}
