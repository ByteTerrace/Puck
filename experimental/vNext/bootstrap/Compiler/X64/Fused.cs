using System.Runtime.CompilerServices;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler.X64;

public sealed partial class Selector {
    /// <summary>
    /// What selection makes one instruction of, though it is written with several: a shuffle, which is a <see cref="Construct"/> of lane reads, and a product of two halves,
    /// whose operands are cut to their low 32 bits first.
    /// The second result holds the instructions that nothing else uses.
    /// </summary>
    internal static (Dictionary<Instr, (string What, List<Value> Uses, List<Instr> With)> Fused, HashSet<Instr> Hidden) Fused(Function f) {
        var all = Rewrite.All(f.Body).ToList();
        var constants = ConstantsOf(f);
        var makes = new Dictionary<string, Instr>(StringComparer.Ordinal);
        foreach (var i in all) foreach (var d in i.Defines) makes[d.Name] = i;
        Instr? Maker(Value v) => makes.GetValueOrDefault(Behind(f, v).Name);
        bool Every(Value v, Func<UInt128, bool> holds) => constants.TryGetValue(Behind(f, v).Name, out var c) && c.Lanes.All(holds);
        var fused = new Dictionary<Instr, (string, List<Value>, List<Instr>)>(ReferenceEqualityComparer.Instance);
        // The operand behind the masks, "low" or "high" for the half that is taken of it, or null where nothing says that it is below 2^32.
        (Value Of, string Half)? Half(Value v, List<Instr> with) {
            if (Every(v, x => x <= uint.MaxValue)) return (v, "constant");
            var masked = false;
            while (Maker(v) is Binary { Op: Arith.And, B.Type.IsVector: false } b && Every(b.B, x => x == uint.MaxValue)) {
                with.Insert(0, b);
                (v, masked) = (b.A, true);
            }
            if (masked) return (v, "low");
            if (Maker(v) is not Binary { Op: Arith.Shr, B.Type.IsVector: false } s || !Every(s.B, x => x >= 32 && x < 64)) return null;
            with.Insert(0, s);
            return (s.A, "high");
        }
        foreach (var i in all) {
            var with = new List<Instr>();
            if (i is Construct c && c.Parts.Select(Maker).OfType<Extract>().ToList() is var parts && parts.Count == c.Parts.Count && parts.All(e => e.Vector.Type == c.Result.Type) && parts.DistinctBy(e => e.Vector.Name).ToList() is { Count: <= 2 } from) {
                fused.Add(i, ($"shuffle {c.Result.Type} {string.Join(" ", parts.Select(e => $"{from.FindIndex(x => x.Vector.Name == e.Vector.Name)}.{e.Lane}"))}", [.. from.Select(e => e.Vector)], [.. parts.Distinct()]));
            } else if (i is Binary { Op: Arith.Mul, Result.Type: { Kind: Kind.U64, IsVector: true } } m && m.Mode != Mode.Sat && Half(m.A, with) is { } x && Half(m.B, with) is { } y && with.Count > 0) {
                fused.Add(i, ($"halves {x.Half} {y.Half} {m.Result.Type}", [x.Of, y.Of], [.. with.Distinct()]));
            }
        }
        var (kept, hidden) = (new HashSet<string>(StringComparer.Ordinal), new HashSet<Instr>(ReferenceEqualityComparer.Instance));
        var absorbed = fused.Values.SelectMany(x => x.Item3).ToHashSet<Instr>(ReferenceEqualityComparer.Instance);
        // Backwards, so the users of an instruction come before it.
        foreach (var i in Enumerable.Reverse(all)) {
            if (absorbed.Contains(i) && !i.Defines.Any(d => kept.Contains(d.Name))) hidden.Add(i);
            else if (i is not Prove) kept.UnionWith((fused.TryGetValue(i, out var x) ? x.Item2 : i.Uses).Select(u => Behind(f, u).Name));
        }
        return (fused, hidden);
    }

    static readonly ConditionalWeakTable<Function, Dictionary<string, Const>> constantsOf = [];
    internal static Dictionary<string, Const> ConstantsOf(Function f) => constantsOf.GetValue(f, static f => Rewrite.All(f.Body).OfType<Const>().ToDictionary(c => c.Result.Name, StringComparer.Ordinal));
    static readonly ConditionalWeakTable<Function, Dictionary<string, Value>> provedOf = [];
    /// <summary>The value that <paramref name="v"/> stands for, behind what is proved about it.</summary>
    internal static Value Behind(Function f, Value v) {
        var proved = provedOf.GetValue(f, static f => Rewrite.All(f.Body).OfType<Prove>().ToDictionary(p => p.Result.Name, p => p.A, StringComparer.Ordinal));
        while (proved.TryGetValue(v.Name, out var before)) v = before;
        return v;
    }
}
