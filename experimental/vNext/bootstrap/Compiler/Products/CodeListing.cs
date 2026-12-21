using System.Globalization;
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
    public static IReadOnlyList<Diagnostic> Say(string home, string asked, bool upper, Action<string> say) {
        var (tier, core, end) = upper ? (Tier.Upper, Zen4.Core, "upper target") : (Tier.Low, Zen2.Core, "baseline target");
        var made = new Session().Compile([.. Files.Find([Programs.Standard!]).Select(f => Files.Read(home, f))], true);
        if (made.All.Count > 0) return made.All;
        var dot = asked.IndexOf('.');
        if (dot < 0 || !made.Modules.TryGetValue(asked[..dot], out var m) || m.Machine is null) {
            say($"No standard module found in `{asked}`. Specify `Module.function`, for example `Bits.spread2` or `Wholes.align_up'u64`.");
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
        var instructions = new List<Instruction>();
        for (var at = placed.Offset; at < placed.Offset + placed.Size; at = instructions[^1].Next) {
            instructions.Add(Instruction.Read(code.Text, at));
        }
        say($"{m.Name}.{function} for the {end} ({core.Name}), compiled {(upper ? "standalone for this target" : "standalone as in timing baselines")}: {placed.Size} {(placed.Size == 1 ? "byte" : "bytes")}, " +
            $"{instructions.Count} {(instructions.Count == 1 ? "instruction" : "instructions")}; usual {usual} ns, longest {longest} ns{(cost.IsUnknown ? $" (below, loops with unknown trip counts assume {Taken} iterations)" : "")}");

        // Attach recorded calls per tick, branch ratios, and loop iterations to source statements.
        var source = m.Symbol!.Source;
        var statements = placed.Lines.Select(l => l.Statement).Where(s => s > 0).Distinct().Order().ToArray();
        int Statement(int mark) => statements.LastOrDefault(s => s <= mark, statements.FirstOrDefault());
        var notes = new Dictionary<int, List<string>>();
        double? calls = null;
        if (CallRecords.Pooled(home).TryGetValue($"{m.Name}.{function}", out var pool) && pool.Ticks > 0 && m.Pir!.Functions.FirstOrDefault(f => f.Name == function) is { } pir) {
            calls = (double)pool.Calls / pool.Ticks;
            var bottom = CallRecords.Base(pir);
            foreach (var (at, (held, asks)) in pool.Asks) {
                (notes.TryGetValue(Statement(bottom + at), out var n) ? n : notes[Statement(bottom + at)] = []).Add($"evaluated {asks}, true {(asks == 0 ? 0 : (double)held / asks):0.00}");
            }
            foreach (var (at, (turns, runs)) in pool.Loops) {
                (notes.TryGetValue(Statement(bottom + at), out var n) ? n : notes[Statement(bottom + at)] = []).Add($"iterations {(runs == 0 ? 0 : (double)turns / runs):0.0}/run");
            }
            var standard = made.Modules.Values.Where(x => x.Symbol?.Source.Standard == true).Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
            if (Usuals.Departures(m, function, made.Modules, pool, standard, core, tier) is { Count: > 0 } departed) {
                say($"Worlds call `{m.Name}.{function}` {calls:0.00} times/tick; replay diverged, so recorded timing is omitted: {string.Join("; ", departed)}");
            } else if (Usuals.Worlds(m, function, made.Modules, pool.Names, pool.Tuples, pool.Written, core, tier) is { Alone.Why: null } by) {
                var call = by.Alone.Usual / 1e3;
                say($"Worlds call `{m.Name}.{function}` {calls:0.00} times/tick, {call:0.0} ns/call on replayed inputs ({calls * call:0.00} ns/tick)");
            } else {
                say($"Worlds call `{m.Name}.{function}` {calls:0.00} times/tick");
            }
        } else {
            say($"No world call records call `{m.Name}.{function}`.");
        }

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
            var printed = Listing.Text(i, code.Text, placed.Offset, _ => named);
            // Execution units (t.Places) are not yet printed alongside latency, uops, and holding cycles.
            say(string.Create(CultureInfo.InvariantCulture, $"  {i.At - placed.Offset:x4}  {printed,-44}  {t.Latency,2} cycles  {t.Counts} uop{(t.Counts == 1 ? "" : "s")}{(t.Holds > 1 ? $", holds {t.Holds}" : "")}"));
        }
        return [];
    }
}
