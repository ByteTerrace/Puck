using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>The rules of <c>src/compiler/rules.puck</c>, asked for each operation with the operations that make its operands.</summary>
public sealed partial class Values {
    /// <summary>How many operations lie one above the other in the largest rule, and the room for what is around one and for what a rule makes.</summary>
    const int Deep = 4, Around = 40, Room = Around + 24;

    /// <summary>The <c>Pir.Op</c> of an operation that a rule can read, or 0.</summary>
    static int OpOf(Instr i) => i switch {
        Binary b => 2 + (int)b.Op, Unary u => 30 + (int)u.Op, Compare c => 45 + (int)c.Op, Select => 52, Clamp => 53, Conversion c => 64 + (int)c.Op, _ => 0,
    };

    static Instr Made(in Front.Node n, Value to, Func<uint, Value> of) => n.Op switch {
        1 => new Const(to, new[] { Literals.Bits(to.Type, n.Low) }),
        < 16 => new Binary(to, (Arith)(n.Op - 2), (Mode)n.Mode, of(n.A), of(n.B)),
        < 45 => new Unary(to, (UnaryOp)(n.Op - 30), of(n.A)),
        < 52 => new Compare(to, (Cmp)(n.Op - 45), of(n.A), of(n.B)),
        52 => new Select(to, of(n.A), of(n.B), of(n.C)),
        53 => new Clamp(to, of(n.A), of(n.B), of(n.C)),
        _ => new Conversion(to, (ConvertOp)(n.Op - 64), of(n.A)),
    };

    int nested;

    /// <summary>What <see cref="Places"/> looks for, and where it was found: each time the operations it is made of, the outermost last.</summary>
    (nint Rule, Front.Term[] Terms, List<Instr[]> Found)? asked;

    /// <summary>
    /// The places in <paramref name="f"/> of the expression in <paramref name="asked"/> (<see cref="Front.Rule"/>), and the function that their values are named in. Values that
    /// are equal have one name there, and no rule was applied.
    /// </summary>
    public static (Function In, List<Instr[]> Found) Places(Module module, Function f, (nint Rules, Front.Term[] Terms) asked) {
        var v = new Values(module) { asked = (asked.Rules, asked.Terms, []) };
        var made = f with { Body = v.Make(f.Body, 0) };
        return (made, [.. v.asked.Value.Found.DistinctBy(p => p[^1].Defines.First().Name)]);
    }

    /// <summary>Puts what the first rule that holds says in the place of <paramref name="i"/>, which may lead to more rules.</summary>
    unsafe bool Rewritten(Instr i) {
        if (OpOf(i) == 0 || i.Defines.First() is not { } result || result.Type.IsVector && asked is null) return false;
        var nodes = stackalloc Front.Node[Room];
        var (values, deep, from) = (new List<Value?> { result }, new List<int> { 0 }, new Dictionary<int, Instr>());
        for (var k = 0; k < values.Count; k++) nodes[k] = Seen(k == 0 ? i : null, k);
        var given = values.Count;
        if (asked is { } question) {
            // A part comes after what it is part of, so the other way round each stands behind its operands.
            if (Front.Find(question.Rule, question.Terms, nodes, given) is { } at) question.Found.Add([.. at.Reverse().Select(k => from[k]).Distinct<Instr>(ReferenceEqualityComparer.Instance)]);
            return false;
        }
        var made = Front.Rewrite(rules, nodes, given, Room);
        if (made < 0) return false;
        if (++nested > 100) throw new InvalidOperationException($"the rules of src/compiler/rules.puck go round in a circle at {i}");
        for (var k = 0; k <= made; k++) {
            if (k < values.Count && values[k] is not null) continue;
            var to = k == made ? result : Fresh(PType.Of((Kind)nodes[k].Kind));
            uses.TryAdd(to.Name, 1);
            Add(Made(nodes[k], to, n => values[(int)n]!));
            if (k < values.Count) values[k] = Of(to); else values.Add(Of(to));
        }
        nested--;
        if (made < given) now[result.Name] = values[made]!;
        return true;

        uint Put(Value? v, int level) {
            values.Add(v);
            deep.Add(level);
            return (uint)values.Count - 1;
        }

        Front.Node Seen(Instr? root, int k) {
            if (values[k] is not { } v) return nodes[k];
            var (word, known) = (Word(v.Type), root is null ? Constant(v) : null);
            if (v.Type.IsVector && asked is null || known is { } far && (far < Int128.MinValue || far > Int128.MaxValue)) return default;
            var range = known is { } c ? Range.Exactly(c) : root is null && word ? In(v) : v.Type.Kind == Kind.Bool ? new(0, 1) : new(1, 0);
            var n = new Front.Node {
                Op = (byte)(known is null ? 0 : 1), Kind = (byte)v.Type.Kind, Once = uses.GetValueOrDefault(v.Name) == 1, NonZero = !range.IsEmpty && range.ExcludesZero, Low = (Int128)range.Low, High = (Int128)range.High,
                Same = (uint)values.FindIndex(o => o is not null && Class(o) == Class(v)),
            };
            if (known is not null || (root ?? makers.GetValueOrDefault(v.Name)) is not { } maker || deep[k] == Deep || values.Count > Around - 4 || OpOf(maker) is 0 and var op) return n;
            n.Op = (byte)(op = OpOf(maker));
            n.Mode = (byte)(maker is Binary b ? b.Mode : Mode.Proved);
            var parts = maker.Uses.ToList();
            from[k] = maker;
            // A constant is the second operand where the order says nothing, and a comparison with one leaves out no end.
            if (parts.Count == 2 && Constant(parts[0]) is not null && maker is Compare { Op: Cmp.Eq or Cmp.Ne } or Binary { Op: Arith.Add or Arith.Mul or >= Arith.Min and <= Arith.Xor }) {
                parts.Reverse();
            }
            if (asked is null && maker is Compare { Op: Cmp.Lt or Cmp.Gt } && !parts[0].Type.IsFloat && parts.FindIndex(x => Constant(x) is not null) is >= 0 and var end && Constant(parts[end])!.Value + (end == 0 == (n.Op == 47) ? 1 : -1) is var least && least >= Int128.MinValue && least <= Int128.MaxValue) {
                n.Op++;
                var by = (Int128)least;
                var own = Put(null, Deep);
                nodes[own] = new() { Op = 1, Kind = (byte)parts[end].Type.Kind, Low = by, High = by, Same = own, NonZero = by != 0 };
                (n.A, n.B) = end == 0 ? (own, Put(parts[1], deep[k] + 1)) : (Put(parts[0], deep[k] + 1), own);
                return n;
            }
            n.A = Put(parts[0], deep[k] + 1);
            if (parts.Count > 1) n.B = Put(parts[1], deep[k] + 1);
            if (parts.Count > 2) n.C = Put(parts[2], deep[k] + 1);
            return n;
        }
    }
}
