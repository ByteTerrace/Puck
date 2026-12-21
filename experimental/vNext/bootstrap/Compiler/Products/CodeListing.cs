using System.Globalization;
using Puck.Compiler.X64;

namespace Puck.Compiler;

/// <summary>
/// <c>puckc ask Module.function --code [--upper]</c>: a standard function's machine code for the low end as the price board compiles it, or
/// for the upper end, one instruction a line with its latency and µops on the core it is priced on, under the source statement it came from
/// with that statement's usual cycles. Where the worlds' records name the function, how often they call it, what share of runs took each
/// recorded question, how many turns each recorded loop took, and so each statement's nanoseconds a tick (spec/budget.md §2).
/// </summary>
public static class CodeListing {
    /// <summary>Turns charged to a loop whose length nothing gives.</summary>
    const ulong Taken = 100;

    /// <param name="upper">
    /// For the upper end: compiled for <see cref="Tier.Upper"/> alone, with the std functions it calls written in, and priced on
    /// <see cref="Zen4.Core"/>. Otherwise for the low end, as the price board compiles it, priced on <see cref="Zen2.Core"/>.
    /// </param>
    public static IReadOnlyList<Diagnostic> Say(string home, string asked, bool upper, Action<string> say) {
        var (tier, core, end) = upper ? (Tier.Upper, Zen4.Core, "upper") : (Tier.Low, Zen2.Core, "low");
        var made = new Session().Compile([.. Files.Find([Programs.Standard!]).Select(f => Files.Read(home, f))], true);
        if (made.All.Count > 0) return made.All;
        var dot = asked.IndexOf('.');
        if (dot < 0 || !made.Modules.TryGetValue(asked[..dot], out var m) || m.Machine is null) {
            say($"No standard module in `{asked}`: ask for Module.function, as Bits.spread2 or Wholes.align_up'u64");
            return [];
        }
        var name = asked[(dot + 1)..];
        MachineCode Alone(string f) => Linker.Compile(Inliner.Run(Bodies.Linked(m.Pir!, [f], n => made.Modules.GetValueOrDefault(n)?.Pir), [f]), [f], false, tier: tier);
        // A function for several types is priced, as the board prices it, by the version asked for (align_up'u64) or by its widest that fits 64 bits.
        var (code, function) = (m.Machine, name);
        if (m.Interface.Generics.FirstOrDefault(g => g.Name == name.Split('\'')[0]) is { } generic) {
            var versions = generic.Versions.ToList();
            var chosen = name.Contains('\'') ? versions.FirstOrDefault(v => v.As.Name == name)
                : versions.Where(v => Pir.PType.Of(v.Choice.Kind).Width <= 64).DefaultIfEmpty(versions[0]).MaxBy(v => Pir.PType.Of(v.Choice.Kind).Width);
            if (chosen.As is null) {
                say($"`{asked}` names no version of {m.Name}.{generic.Name}: {string.Join(", ", versions.Select(v => $"{m.Name}.{v.As.Name}"))}");
                return [];
            }
            function = chosen.As.Name;
            code = Alone(function);
        } else if (code.Functions.All(f => f.Name != name)) {
            say($"{m.Name} has no function `{name}` with code: {string.Join(", ", code.Functions.Select(f => f.Name).Where(n => !n.Contains(' ')).Order(StringComparer.Ordinal))}");
            return [];
        } else if (upper) {
            code = Alone(function);
        }
        var placed = code.Function(function);
        // A loop of unknown length is taken as 100 turns, as the board takes 100 elements.
        var cost = new Cost(code, core) { Elements = Taken, Others = e => made.Modules.TryGetValue(e.Library, out var x) && x.Machine is { } c ? new Cost(c, core) { Elements = Taken } : null };
        var (usual, longest) = Prices.Priced(made.Modules, m, code, function, core);
        var spent = cost.Lines(function);
        var instructions = new List<Instruction>();
        for (var at = placed.Offset; at < placed.Offset + placed.Size; at = instructions[^1].Next) {
            instructions.Add(Instruction.Read(code.Text, at));
        }
        say($"{m.Name}.{function} for the {end} end ({core.Name}), compiled {(upper ? "for it alone" : "alone as the price board compiles it")}: {placed.Size} bytes, " +
            $"{instructions.Count} instructions; usually {usual} ns, at the longest {longest} ns{(cost.IsUnknown ? $" (below, a loop of unknown length takes {Taken} turns)" : "")}");

        // The worlds' records: calls a tick, and each recorded question and loop on the statement where it stands.
        var source = m.Symbol!.Source;
        var statements = placed.Lines.Select(l => l.Statement).Where(s => s > 0).Distinct().Order().ToArray();
        int Statement(int mark) => statements.LastOrDefault(s => s <= mark, statements.FirstOrDefault());
        var notes = new Dictionary<int, List<string>>();
        double? calls = null;
        if (CallRecords.Pooled(home).TryGetValue($"{m.Name}.{function}", out var pool) && pool.Ticks > 0 && m.Pir!.Functions.FirstOrDefault(f => f.Name == function) is { } pir) {
            calls = (double)pool.Calls / pool.Ticks;
            var bottom = CallRecords.Base(pir);
            foreach (var (at, (held, asks)) in pool.Asks) {
                (notes.TryGetValue(Statement(bottom + at), out var n) ? n : notes[Statement(bottom + at)] = []).Add($"asked {asks}, held {(asks == 0 ? 0 : (double)held / asks):0.00}");
            }
            foreach (var (at, (turns, runs)) in pool.Loops) {
                (notes.TryGetValue(Statement(bottom + at), out var n) ? n : notes[Statement(bottom + at)] = []).Add($"turns {(runs == 0 ? 0 : (double)turns / runs):0.0} a run");
            }
            // Their calls, run again through the function, price it as the board's line by the worlds does.
            var standard = made.Modules.Values.Where(x => x.Symbol?.Source.Standard == true).Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
            if (Usuals.Departures(m, function, made.Modules, pool, standard, core, tier) is { Count: > 0 } departed) {
                say($"The worlds call it {calls:0.00} times a tick; its replay parts from their run, so the records do not price it: {string.Join("; ", departed)}");
            } else if (Usuals.Worlds(m, function, made.Modules, pool.Names, pool.Tuples, pool.Written, core, tier) is { Alone.Why: null } by) {
                var call = by.Alone.Usual / 1e3;
                say($"The worlds call it {calls:0.00} times a tick, {call:0.0} ns a call as their calls run: {calls * call:0.00} ns a tick");
            } else {
                say($"The worlds call it {calls:0.00} times a tick");
            }
        } else {
            say("No world's records call it.");
        }

        // Each run of instructions under the statement it came from.
        // Statements that emit nothing share an offset with the one after them, whose code follows.
        var lines = placed.Lines.GroupBy(l => l.At).ToDictionary(g => g.Key, g => g.Last().Statement);
        int? now = null;
        if (!lines.ContainsKey(0)) say("\nentry");
        foreach (var i in instructions) {
            if (lines.TryGetValue(i.At - placed.Offset, out var statement) && statement != now) {
                now = statement;
                var (line, column) = source.Position(statement);
                var text = source.Text[statement..].Split('\n')[0].Trim();
                var cycles = spent.GetValueOrDefault(statement);
                var heat = calls is { } c && !cost.IsUnknown ? $", {c * cycles / core.Gigahertz:0.00} ns a tick" : "";
                var said = notes.TryGetValue(statement, out var n) ? "; " + string.Join("; ", n) : "";
                say($"\n{source.Path}:{line}  {(text.Length > 60 ? text[..57] + "..." : text)}  ({cycles:0.0} cycles usually{heat}{said})");
            }
            var t = core.Of(i);
            var named = code.Fixups.FirstOrDefault(x => x.At >= i.At && x.At < i.Next) is { Target.Name: { } target } fix && fix.Next == i.Next ? target : null;
            var printed = Listing.Text(i, code.Text, placed.Offset, _ => named);
            say(string.Create(CultureInfo.InvariantCulture, $"  {i.At - placed.Offset:x4}  {printed,-44}  {t.Latency,2} cycles  {t.Counts} uop{(t.Counts == 1 ? "" : "s")}{(t.Holds > 1 ? $", holds {t.Holds}" : "")}"));
        }
        return [];
    }
}
