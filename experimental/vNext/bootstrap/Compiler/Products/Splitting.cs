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
    /// <summary>The most ranges of a loop. Claiming one takes a core some 100 ns, which this holds to a few microseconds however far the price is off, and 64 still leave eight for each of eight cores.</summary>
    const long Ranges = 64;
    /// <summary>A loop that allows more steps than this has a limit that says nothing, such as the greatest length of a view.</summary>
    public const long Most = 1 << 20;
    /// <summary>
    /// The turns of a loop inside a step if nothing says how many. That is often too many: a query of moths turns ten times. But a loop taken for longer than it is loses the few
    /// microseconds that waking a helper takes, and one taken for shorter stays on one core.
    /// </summary>
    const ulong Unsaid = Cost.Few;
    /// <summary>
    /// More picoseconds than each operation takes, as <see cref="Weight"/> counts them. A loop that is too short even so is not priced, which an edit would wait for. Of 210 functions of the library, Night Shift
    /// and the pinball table that take more than 20 ns, none takes more than 410 for each, and half of them less than 80.
    /// </summary>
    const ulong Slowest = 500;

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

    /// <summary>
    /// Whether lanes may run the steps of <paramref name="l"/> once the functions that it calls stand in it: it has a known count, stores numbers of one size if any, and has no loop inside.
    /// </summary>
    static bool InLanes(Loop l) {
        if (l is not { Index: true, Results.Count: 0, Bound: <= 4096 } || Rewrite.All(l.Body).Any(i => i is Loop)) return false;
        return Rewrite.All(l.Body).OfType<Pir.Store>().Select(s => s.Stored.Type).Select(t => t.IsVector ? Kind.Ptr : t.Kind == Kind.Bool ? Kind.U8 : t.Kind).Distinct().ToList() switch {
            [] => l.Bound >= 32, [Kind.U8 or Kind.U16 or Kind.U32 or Kind.U64] and var only => l.Bound >= 32 / only[0].Size, _ => false,
        };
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
            if (!(counts.TryGetValue(f, out var known) ? known : counts[f] = Split.Counts(m, f))(l)) return null;
            switch (apart(f, l)) {
                case Apart.Free one:
                    free[l] = (f, one);
                    return (one, 1);
                case Apart.Not not:
                    decisions.Add(new(f, l, 0, 0, not.Why, not.Because));
                    return null;
                default: return null;
            }
        }, InLanes);
        var grains = new Dictionary<Loop, int>(ReferenceEqualityComparer.Instance);
        foreach (var (loop, steps, why) in tried.Loops) {
            var time = steps is null ? 0 : Time(tried.Made, steps, loop, stages, pieces);
            if (steps is not null && time < Least) continue;
            if (steps is not null) grains[loop] = (int)Math.Max((loop.Bound + Ranges - 1) / Ranges, (long)((Range * (ulong)loop.Bound + time - 1) / time));
            decisions.Add(new(free[loop].Function, loop, grains.GetValueOrDefault(loop), time, why, loop));
        }
        return (grains.Count == 0 ? m : Split.Run(m, (f, l) => grains.TryGetValue(l, out var grain) ? (free[l].Free, grain) : null).Made, decisions);

        // The operations of a region for the most turns of its loops, with those of the functions that it calls.
        ulong Weight(Region r) => r.Body.Aggregate(0UL, (sum, i) => Pipeline.Saturated(sum, i switch {
            Loop l => Times(l.Bound is 0 or > Most ? Unsaid : (ulong)l.Bound, Weight(l.Body)),
            If x => Math.Max(Weight(x.Then), x.Else is null ? 0 : Weight(x.Else)),
            Call c when functions.TryGetValue(c.Callee, out var f) => 4 + (weights.TryGetValue(c.Callee, out var known) ? known : weights[c.Callee] = Whole(f)),
            _ => Operations(i),
        }));

        // A recursive function counts for all of the calls that its limits allow. Each of those counts only itself.
        ulong Whole(Function f) {
            weights[f.Name] = 0;
            return Times(Weight(f.Body), Math.Max(1, f.Calls));
        }
    }

    /// <summary>What an instruction counts for: a wide or fixed-point product for five and a quotient or a root for forty of the plain operations.</summary>
    static ulong Operations(Instr i) {
        var (lanes, wide) = (Cost.Own(i), i.Defines.Any(d => d.Type.IsFixed || d.Type.Width > 64));
        return i switch {
            Binary { Op: Arith.Div or Arith.Rem } => lanes * (wide ? 40UL : 10),
            Unary { Op: UnaryOp.Sqrt or UnaryOp.Isqrt or UnaryOp.Direction } => lanes * 40,
            Binary { Op: Arith.Mul } when wide => lanes * 5,
            Pir.Stack s => 1 + (ulong)s.Bytes / 64,
            _ => wide ? lanes * 2 : lanes,
        };
    }

    /// <summary>The steps that a call is priced with if one alone takes less than this many picoseconds: then the call would take a good part of it.</summary>
    const int Together = 64;
    const ulong Light = 100_000;

    /// <summary>
    /// The usual picoseconds of all steps of a loop: those of one, or of a few together, times their number. A loop that may work on 32 bytes at once does so only as it is written, so that is what
    /// it takes. A loop inside a step counts for its limit, unless that says nothing.
    /// </summary>
    /// <remarks>
    /// What is put into the steps is decided for them alone, by the calls among what they reach. In the whole module it hangs on how often others call the same functions as well, and then the
    /// price, and the image with it, would not follow from the function that has the loop (<see cref="Pieces.Split(Digest)"/>).
    /// </remarks>
    static ulong Time(Module made, string steps, Loop loop, Stages stages, Pieces? pieces) {
        var written = made.Functions.Any(f => f.Name == steps + Split.Written);
        var cpu = Inliner.Run(made, [written ? steps + Split.Written : steps]);
        if (written) return Priced(cpu, steps + Split.Written);
        var one = Of(1);
        var together = (int)Math.Min(Together, loop.Bound);
        return Times(one < Light ? Of(together) / (ulong)together : one, (ulong)loop.Bound);

        ulong Of(int count) {
            var name = $"{steps}{FunctionSymbol.Made}{count}";
            Value context = new("context", PType.Ptr), zero = new("zero", PType.U32), end = new("end", PType.U32), left = new("left", PType.U32);
            return Priced(cpu with { Functions = cpu.Functions.Append(new Function(name, new Pir.Binding?[] { null }, Pir.Split.Results, new Pir.Binding?[] { null }, cpu.Functions.First(f => f.Name == steps).Effect, Stage.None, null, new(new[] { context }, new Instr[] {
                new Const(zero, new UInt128[] { 0 }), new Const(end, new[] { (UInt128)count }), new Call(new[] { left }, steps, new[] { context, zero, end, zero }), new Return(new[] { left }),
            }), Seq<int>.Empty)).ToArray() }, name);
        }

        ulong Priced(Module m, string name) {
            // Both images split the same loops, so that they have the same functions: the end that every processor has decides.
            var code = Linker.Both(m, [name], stages, pieces).Low;
            ulong About() => new Cost(code, Zen2.Core) { Elements = Unsaid }.About(name);
            return pieces is null ? About() : pieces.Price(Digest.Of(Records.Of(new Tiered<MachineCode>(code))), About);
        }
    }

    static ulong Times(ulong a, ulong b) => (ulong)UInt128.Min((UInt128)a * b, ulong.MaxValue);
}
