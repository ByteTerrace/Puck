using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// The picoseconds of a function's longest path on the Steam Deck (spec/budget.md §2): each step as <see cref="Of(Instr)"/> has it, an if
/// its dearer arm, a loop its turns, a call the callee.
/// </summary>
public sealed class Cost {
    readonly Module module;
    readonly Function function;
    readonly Func<External, ulong> imports;
    readonly Dictionary<string, Compiler.Range> ranges = new(StringComparer.Ordinal);
    readonly HashSet<string> constants = new(StringComparer.Ordinal);

    public Cost(Module module, string function, Func<External, ulong> imports) {
        (this.module, this.function, this.imports) = (module, module.Functions.First(f => f.Name == function), imports);
        foreach (var i in Rewrite.All(this.function.Body)) {
            if (i is Prove p) {
                ranges[p.Result.Name] = new(p.Low, p.High);
            } else if (i is Const { Result.Type.IsFloat: false } c) {
                var lanes = c.Lanes.Select(l => Literals.Value(c.Result.Type.Element, l)).ToList();
                ranges[c.Result.Name] = new(lanes.Min(), lanes.Max());
                constants.Add(c.Result.Name);
            }
        }
    }

    public ulong Time => Of(function.Body);

    /// <summary>The same by the place of each line, where its statement starts.</summary>
    public Dictionary<int, ulong> Lines() {
        var lines = new Dictionary<int, ulong>();
        void Walk(Region r, ulong times, int at) {
            foreach (var i in r.Body) {
                at = i.Mark.At > 0 ? i.Mark.At : at;
                lines[at] = Add(lines.GetValueOrDefault(at), Times(times, i is Loop l ? Times(Turns(l), Turn) : i is If ? Test : Of(i)));
                if (i is Loop { Body: var body } loop) {
                    Walk(body, Times(times, Turns(loop)), at);
                } else if (i is If x) {
                    Walk(x.Else is { } other && Of(other) > Of(x.Then) ? other : x.Then, times, at);
                }
            }
        }
        Walk(function.Body, 1, 0);
        return lines;
    }

    ulong Of(Region r) => r.Body.Aggregate(0UL, (sum, i) => Add(sum, Of(i)));
    static ulong Turns(Loop l) => l.Bound == 0 ? ulong.MaxValue : (ulong)l.Bound;

    // Measured on the Deck's processor (Zen 2 at 3.5 GHz) in code this compiler made: a loop of twelve such steps in four chains side by
    // side, less an empty loop's turn; median of 25 runs of 100,000 turns, at 017c471343. One chain alone takes two to four times as long,
    // and a tick lies nearer to the four. All memory is taken as near: a load from L2 takes 3,400, from L3 10,000 and from past it 127,000.
    const ulong Turn = 145, Test = 110, Passed = 287, Load = 108, Store = 288, Simple = 73;

    ulong Of(Instr i) => i switch {
        Const or Prove or Construct or Extract or Insert or Yield or Next or Return or Offset => 0,
        If x => Add(Test, Math.Max(Of(x.Then), x.Else is null ? 0 : Of(x.Else))),
        Loop l => Times(Add(Turn, Of(l.Body)), Turns(l)),
        Call c => Add(Passed * (ulong)(1 + c.Args.Concat(c.Results).Sum(v => v.Type.Lanes)), module.Externals.FirstOrDefault(e => e.Name == c.Callee) is { } e
            ? e.Convention == Convention.Puck ? imports(e) : 0 : new Cost(module, c.Callee, imports).Time),
        CallPointer c => Passed * (ulong)(1 + c.Args.Count + c.Results.Count),
        Pir.Load or Lookup => Load * Lanes(i.Defines.First().Type),
        Pir.Store s => Store * Lanes(s.Stored.Type),
        _ => i.Defines.Take(1).Aggregate(0UL, (_, v) => Lanes(v.Type) * (v.Type.IsFloat ? Float(i) : Whole(i, v.Type.Kind))),
    };

    ulong Whole(Instr i, Kind kind) => i switch {
        Binary { Op: Arith.Mul } b when kind.IsFixed => Selector.Fits(b, RangeOf) != Operation.FixedFit.Check ? 714UL : kind == Kind.Unit64 ? 1_077UL : 1_125,
        Binary { Op: Arith.Div } when kind.IsFixed => 8_900,
        Binary { Op: Arith.Div or Arith.Rem } b => kind.Size == 16 ? 8_000UL : !constants.Contains(b.B.Name) ? 12_000UL : b.Op == Arith.Div ? 455UL : 695,
        Binary { Op: Arith.Mul } b => b.Mode == Mode.Sat ? 489UL : 262,
        MultiplyWide => 262,
        Binary { Op: Arith.Add or Arith.Sub } b => kind.IsFixed ? 274UL : b.Mode == Mode.Sat ? 365UL : Simple,
        Binary { Op: Arith.Min or Arith.Max } => 217,
        Unary { Op: UnaryOp.Sqrt or UnaryOp.Isqrt } => kind == Kind.Unit64 ? 13_000UL : 3_400,
        Unary { Op: UnaryOp.Abs } => 173,
        Clamp => 420,
        Select => 110,
        Conversion { Op: ConvertOp.Floor } => 440,
        Conversion { Op: ConvertOp.Round } => 1_090,
        Conversion { Op: ConvertOp.Convert, A.Type: var from } when kind.IsFixed && !from.IsInt => 508,
        _ => Simple,
    };

    static ulong Float(Instr i) => i switch {
        Binary { Op: Arith.Div } => 980,
        Unary { Op: UnaryOp.Sqrt } => 4_000,
        _ => 191,
    };

    Compiler.Range RangeOf(Value v) => ranges.TryGetValue(v.Name, out var r) ? r : Compiler.Range.Of(v.Type);
    static ulong Lanes(PType t) => Selector.Packed(t) ? 1UL : (ulong)t.Lanes;

    /// <summary>The steps of one instruction, by which the passes tell a body's size: one for each lane of its result, or of what it stores.</summary>
    public static ulong Own(Instr i) => i switch {
        Const or Prove or Construct or Extract or Insert or Yield or Next or Return => 0,
        Pir.Store s => (ulong)s.Stored.Type.Lanes,
        Carry or CallPointer => 1,
        _ => (ulong)i.Defines.Sum(d => d.Type.Lanes),
    };

    static ulong Add(ulong a, ulong b) => a + b < a ? ulong.MaxValue : a + b;
    static ulong Times(ulong a, ulong b) => a != 0 && b > ulong.MaxValue / a ? ulong.MaxValue : a * b;
}
