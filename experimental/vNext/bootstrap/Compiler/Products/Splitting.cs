using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>Decides which loops of a world's code run on several cores (<see cref="Split"/>), and how many steps are worth handing to one.</summary>
/// <remarks>
/// Another core takes a range about 0.3 µs after the loop opens if it is looking out for one, and 10 µs if it sleeps (measured on a Ryzen 7 7800X3D). So a loop has to take
/// <see cref="Least"/> for the most steps that it allows, and a range about <see cref="Range"/>. The times are those of the baseline target's core at the usual price.
/// </remarks>
public static class Splitting {
    /// <summary>The time in picoseconds that a loop takes on one core before several are worth waking, and that of one range.</summary>
    public const ulong Least = 40_000_000, Range = 5_000_000;
    /// <summary>A loop that allows more steps than this has a limit that says nothing, such as the greatest length of a view.</summary>
    public const long Most = 1 << 20;
    /// <summary>More picoseconds than an operation of PIR takes on average. A loop that is too short even so is not priced, as that takes as long as the rest of an edit.</summary>
    const ulong Slowest = 4_000;

    /// <summary>What was decided about a loop that may be long enough: <paramref name="Grain"/> steps in a range, or one core because of <paramref name="Why"/>, seen at <paramref name="Because"/>.</summary>
    /// <param name="Time">The usual picoseconds for the most steps on one core, or 0 if it was not priced.</param>
    public sealed record Decision(Function Function, Loop Loop, int Grain, ulong Time, string? Why, Instr Because);

    /// <summary>
    /// Splits the loops of the functions that <paramref name="roots"/> reach. Only the tick of a world comes to a loop often enough, and on a thread that has a team: other images stay as they are.
    /// </summary>
    public static Module Run(Module m, IReadOnlyList<string> roots, Stages stages, Pieces? pieces) {
        if (!roots.Contains("tick") || CallRecords.Recorded is not null) return m;
        if (pieces is null) return Decide(m, roots, stages, null).Made;
        // An edit asks again only about the functions that it changed, and those that call them.
        var bodies = Bodies.Of(m, _ => null);
        var kept = m.Functions.Select(f => pieces.Split(bodies[f.Name])).ToArray();
        if (kept.Contains(null)) {
            var asked = m.Functions.Where((_, k) => kept[k] is null).ToHashSet<Function>(ReferenceEqualityComparer.Instance);
            var made = Decide(m, roots, stages, pieces, asked).Made.Functions.ToArray();
            for (var k = 0; k < kept.Length; k++) {
                if (kept[k] is not null) continue;
                var steps = $"{m.Functions[k].Name}{Split.Suffix}";
                kept[k] = [made[k], .. made[kept.Length..].Where(f => f.Name.StartsWith(steps, StringComparison.Ordinal))];
                pieces.Split(bodies[m.Functions[k].Name], kept[k]!);
            }
        }
        return kept.All(k => k!.Length == 1) ? m : m with { Functions = kept.Select((made, k) => made!.Length == 1 ? m.Functions[k] : made[0]).Concat(kept.SelectMany(k => k![1..])).ToArray() };
    }

    /// <summary>Splits the loops that are worth it, and says what was decided about each long one.</summary>
    /// <param name="only">The functions whose loops are asked about, or null for all.</param>
    public static (Module Made, IReadOnlyList<Decision> Decisions) Decide(Module m, IReadOnlyList<string> roots, Stages stages, Pieces? pieces, HashSet<Function>? only = null) {
        var functions = m.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
        var weights = new Dictionary<string, ulong>(StringComparer.Ordinal);
        var decisions = new List<Decision>();
        var free = new Dictionary<Loop, (Function Function, Apart.Free Free)>(ReferenceEqualityComparer.Instance);
        var (apart, counts) = (Apart.Asked(m, faults: true), new Dictionary<Function, Func<Loop, bool>>(ReferenceEqualityComparer.Instance));
        // First as if each were worth it, to have the functions of their steps to price.
        var tried = Split.Run(m, (f, l) => {
            if (only?.Contains(f) == false || l.Bound is 0 or > Most || Times(Weight(l.Body), (ulong)l.Bound * Slowest) < Least) return null;
            if (!(counts.TryGetValue(f, out var known) ? known : counts[f] = Split.Counts(f))(l)) return null;
            switch (apart(f, l)) {
                case Apart.Free one:
                    free[l] = (f, one);
                    return (one, 1);
                case Apart.Not not:
                    decisions.Add(new(f, l, 0, 0, not.Why, not.Because));
                    return null;
                default: return null;
            }
        });
        var grains = new Dictionary<Loop, int>(ReferenceEqualityComparer.Instance);
        var cpu = tried.Loops.Any(l => l.Steps is not null) ? Inliner.Run(tried.Made, roots, pieces: pieces) : m;
        foreach (var (loop, steps, why) in tried.Loops) {
            var time = steps is null ? 0 : Time(cpu, steps, loop.Bound, stages, pieces);
            if (steps is not null && time < Least) continue;
            if (steps is not null) grains[loop] = (int)Math.Max(1, (Range * (ulong)loop.Bound + time - 1) / time);
            decisions.Add(new(free[loop].Function, loop, grains.GetValueOrDefault(loop), time, why, loop));
        }
        return (grains.Count == 0 ? m : Split.Run(m, (f, l) => grains.TryGetValue(l, out var grain) ? (free[l].Free, grain) : null).Made, decisions);

        static ulong Times(ulong a, ulong b) => (ulong)UInt128.Min((UInt128)a * b, ulong.MaxValue);

        // The operations of a region for the most turns of its loops, with those of the functions that it calls.
        ulong Weight(Region r) => r.Body.Aggregate(0UL, (sum, i) => Pipeline.Saturated(sum, i switch {
            Loop l => Times(l.Bound == 0 ? ulong.MaxValue : (ulong)l.Bound, Weight(l.Body)),
            If x => Math.Max(Weight(x.Then), x.Else is null ? 0 : Weight(x.Else)),
            Call c when functions.TryGetValue(c.Callee, out var f) => weights.TryGetValue(c.Callee, out var known) ? known : weights[c.Callee] = Weight(f.Body),
            _ => Cost.Own(i),
        }));
    }

    /// <summary>The usual picoseconds of all <paramref name="count"/> steps, as one call that says how many there are. A loop inside a step counts for its limit, unless that says nothing.</summary>
    static ulong Time(Module cpu, string steps, long count, Stages stages, Pieces? pieces) {
        var name = steps + FunctionSymbol.Made + "all";
        Value context = new("context", PType.Ptr), zero = new("zero", PType.U32), end = new("end", PType.U32), left = new("left", PType.U32);
        var all = new Function(name, new Pir.Binding?[] { null }, Pir.Split.Results, new Pir.Binding?[] { null }, cpu.Functions.First(f => f.Name == steps).Effect, Stage.None, null, new(new[] { context }, new Instr[] {
            new Const(zero, new UInt128[] { 0 }), new Const(end, new[] { (UInt128)count }), new Call(new[] { left }, steps, new[] { context, zero, end, zero }), new Return(new[] { left }),
        }), Seq<int>.Empty);
        // Both images split the same loops, so that they have the same functions: the end that every processor has decides.
        var code = Linker.Both(cpu with { Functions = cpu.Functions.Append(all).ToArray() }, [name], stages, pieces).Low;
        ulong Priced() => new Cost(code, Zen2.Core) { Elements = Cost.Few }.About(name);
        return pieces is null ? Priced() : pieces.Price(Digest.Of(Records.Of(new Tiered<MachineCode>(code))), Priced);
    }
}
