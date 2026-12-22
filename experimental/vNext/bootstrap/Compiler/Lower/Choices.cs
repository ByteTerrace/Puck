using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Turns an <c>if</c> whose sides only work out a few numbers into those steps and a <see cref="Select"/> for each result (if-conversion: Allen,
/// Kennedy, Porterfield and Warren, <i>Conversion of Control Dependence to Data Dependence</i>, POPL 1983).
/// </summary>
/// <remarks>
/// Only where the data of the program decides: the processor foresees the other branches, and they cost it nothing. It runs after calls are laid in place, so a side that was a call of a short function counts by what it does. Both sides then always run: a
/// proof from one side is dropped, and a sum that was proved to fit there wraps.
/// </remarks>
public sealed class Choices {
    /// <summary>The most steps on both sides together.</summary>
    /// <remarks>Only one result may differ between the sides. With two, as in the halves of a binary search, each turn waits for the one before.</remarks>
    const int Steps = 5;

    /// <summary>The constants below 8, 16, 32 or 64 that a value of their type can be shifted by.</summary>
    readonly HashSet<string> shifts;

    Choices(Function f) => shifts = Rewrite.All(f.Body).OfType<Const>().Where(c => Whole(c.Result.Type) && c.Lanes[0] < (UInt128)c.Result.Type.Width).Select(c => c.Result.Name).ToHashSet(StringComparer.Ordinal);

    public static Function Run(Function f) => Rewrite.All(f.Body).Any(i => i is If { Results.Count: > 0, Else: not null }) ? f with { Body = new Choices(f).Of(f.Body) } : f;

    Region Of(Region r) {
        var made = new List<Instr>(r.Body.Count);
        foreach (var i in r.Body) {
            switch (i) {
                case If x:
                    x = x with { Then = Of(x.Then), Else = x.Else is null ? null : Of(x.Else) };
                    if (Chosen(x) is { } steps) made.AddRange(steps);
                    else made.Add(x);
                    break;
                case Loop l:
                    made.Add(l with { Body = Of(l.Body) });
                    break;
                default:
                    made.Add(i);
                    break;
            }
        }
        return r with { Body = made.ToArray() };
    }

    List<Instr>? Chosen(If x) {
        if (x.Answers != Answers.Guessed || x.Else is not { } other || x.Results.Count == 0 || x.Results.Any(v => !Whole(v.Type) && v.Type.Kind != Kind.Bool)) return null;
        var now = new Dictionary<string, Value>(StringComparer.Ordinal);
        var made = new List<Instr>();
        if (!Always(x.Then, now, made) || !Always(other, now, made) || made.Sum(i => (long)Cost.Own(i)) > Steps) return null;
        var chosen = 0;
        foreach (var (result, a, b) in x.Results.Zip(x.Then.Body[^1].Uses, other.Body[^1].Uses)) {
            var (then, otherwise) = (now.GetValueOrDefault(a.Name, a), now.GetValueOrDefault(b.Name, b));
            if (then.Name != otherwise.Name && ++chosen > 1) return null;
            made.Add(new Select(result, x.Cond, then, otherwise));
        }
        return made;
    }

    /// <summary>Gets whether this is one whole number of at most 64 bits.</summary>
    static bool Whole(PType t) => t is { IsInt: true, IsVector: false } && t.Width <= 64;

    /// <summary>Adds the steps of a side as they are where nothing is known of its condition. False if one may not run always.</summary>
    bool Always(Region side, Dictionary<string, Value> now, List<Instr> made) {
        foreach (var i in side.Body.Take(side.Body.Count - 1)) {
            Value Use(Value v) => now.GetValueOrDefault(v.Name, v);
            if (i is Prove p) {
                now[p.Result.Name] = Use(p.A);
                continue;
            }
            if (i.Defines.Any(d => !Whole(d.Type) && d.Type.Kind != Kind.Bool) || i is not Const && i.Uses.Any(u => !Whole(u.Type) && u.Type.Kind != Kind.Bool)) return false;
            var step = i switch {
                Const or Compare or Select or Clamp => i,
                Binary { Op: Arith.And or Arith.Or or Arith.Xor or Arith.Min or Arith.Max } => i,
                Binary { Op: Arith.Add or Arith.Sub, Mode: Mode.Proved } b => b with { Mode = Mode.Wrap },
                Binary { Op: Arith.Add or Arith.Sub, Mode: Mode.Wrap } => i,
                // The number of a shift has to be within the width on both ways.
                Binary { Op: Arith.Shl or Arith.Shr or Arith.Rotl or Arith.Rotr, Mode: not Mode.Sat } b when shifts.Contains(b.B.Name) => b.Op == Arith.Shl ? b with { Mode = Mode.Wrap } : i,
                Unary { Op: UnaryOp.Not or UnaryOp.Popcount or UnaryOp.Lzcnt or UnaryOp.Tzcnt or UnaryOp.Bswap } => i,
                Conversion { Op: ConvertOp.Wrap } => i,
                Conversion { Op: ConvertOp.Convert } c => c with { Op = ConvertOp.Wrap },
                _ => null,
            };
            if (step is null) return false;
            made.Add(Rewrite.Map(step, Use, v => v, r => r));
        }
        return true;
    }
}
