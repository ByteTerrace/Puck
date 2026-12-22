using System.Numerics;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// Tries each rule of <c>src/compiler/rules.puck</c> by itself: makes its left side for each type, with drawn constants, ranges and ways to write it, lets the pass put the
/// right side there, and runs both in the interpreter on drawn values with the ends of the ranges among them. A rule that never held fails too.
/// </summary>
static class RuleLaws {
    static readonly Kind[] Kinds = [Kind.Bool, Kind.I8, Kind.U8, Kind.I16, Kind.U16, Kind.I32, Kind.U32, Kind.I64, Kind.U64, Kind.I128, Kind.U128, Kind.Fixed64, Kind.Fixed32, Kind.Unit64, Kind.Float32];
    /// <summary>How often each rule is made for each type, and how many inputs each of these gets.</summary>
    const int Tries = 80, Inputs = 12;

    public static void Check() => Check(1);

    public static void Check(int seed) {
        var text = File.ReadAllText(Path.Combine(Paths.Root, "src", "compiler", "rules.puck"));
        var from = text.IndexOf("\"\"\"\n", StringComparison.Ordinal) + 4;
        var rows = text[from..text.IndexOf("\"\"\"", from, StringComparison.Ordinal)].Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var said = new string[rows.Length];
        Parallel.For(0, rows.Length, k => {
            try {
                said[k] = Tried(rows[k], new Random(seed * 1000 + k));
            } catch (Exception e) {
                said[k] = $"! {rows[k]}\n    {e}";
            }
        });
        Console.WriteLine($"x86/rules: seed {seed}, {rows.Length} rules\n{string.Join('\n', said)}");
        Assert.True(!said.Any(s => s.StartsWith('!')), string.Join('\n', said.Where(s => s.StartsWith('!'))));
    }

    static string Tried(string row, Random rng) {
        var (rules, terms) = Front.Rule(row);
        var (held, answers) = (new List<string>(), 0);
        foreach (var kind in Kinds) {
            var times = 0;
            for (var n = 0; n < Tries; n++) {
                var made = new Made(terms, PType.Of(kind), rng);
                if (made.Whole() is not { } f) continue;
                var module = new Module("", [], [f]);
                var after = Rows.Numbered(module, f, rules: rules);
                if (Same(after, Rows.Numbered(module, f, rules: Nothing.Value))) continue;
                times++;
                for (var i = 0; i < Inputs; i++) {
                    BigInteger[][] args = [.. made.Ranges.Select(r => new[] { Drawn(r, rng) })];
                    BigInteger before;
                    try {
                        before = new Interpreter(module, []).Call("f", args)[0][0];
                    } catch (Exception e) when (e is Refusal or OverflowException) {
                        continue;  // The left side claims something that does not hold for these values, and so says nothing about them.
                    }
                    string now;
                    try {
                        now = new Interpreter(new Module("", [], [after]), []).Call("f", args)[0][0].ToString();
                    } catch (Refusal e) {
                        now = e.Message;
                    }
                    if (now != before.ToString()) return $"! {row}\n    {kind.Name}: {string.Join(", ", args.Select(a => a[0]))} gave {before} and gives {now}\n{Printer.Print(module)}{Printer.Print(new Module("", [], [after]))}";
                    answers++;
                }
            }
            if (times > 0) held.Add($"{kind.Name} {times}");
        }
        return held.Count == 0 || answers == 0 ? $"! {row}\n    it never held" : $"{row}\n    {answers:N0} answers; {string.Join(", ", held)}";
    }

    /// <summary>No rule at all, to see what the pass does without one.</summary>
    static readonly Lazy<nint> Nothing = new(() => Front.Rule("x + 1 + 1 + 1 + 1 => x when 1 == 2").Rules);

    static bool Same(Function a, Function b) => Printer.Print(new Module("", [], [a])) == Printer.Print(new Module("", [], [b]));

    static BigInteger Drawn((PType Type, BigInteger Low, BigInteger High) r, Random rng) {
        if (r.Type.IsFloat) return BitConverter.SingleToUInt32Bits((float)(rng.NextDouble() * 100 - 50));
        var all = r.High - r.Low;
        return rng.Next(4) switch {
            0 => r.Low + BigInteger.Min(all, rng.Next(3)),
            1 => r.High - BigInteger.Min(all, rng.Next(3)),
            2 => BigInteger.Clamp(rng.Next(-9, 200), r.Low, r.High),
            _ => r.Low + (BigInteger)rng.NextInt64() * rng.NextInt64() * 4 % (all + 1),
        };
    }

    /// <summary>The left side of a rule as a function of its letters.</summary>
    sealed class Made(Front.Term[] terms, PType type, Random rng) {
        public List<(PType Type, BigInteger Low, BigInteger High)> Ranges { get; } = [];
        readonly List<Value> parameters = [];
        readonly List<Instr> body = [];
        readonly Dictionary<long, Value> letters = [];
        int count;

        public Function? Whole() {
            foreach (var wanted in new[] { type, PType.Bool, terms.Any(t => t.Op == 69) ? PType.Of(Kind.I64) : type }) {
                parameters.Clear(); body.Clear(); letters.Clear(); Ranges.Clear();
                if (Of(1, wanted) is not { } result || letters.Values.All(v => v.Type != type)) continue;
                body.Add(new Return(new[] { result }));
                return new("f", new Pir.Binding?[parameters.Count], new[] { result.Type }, new Pir.Binding?[1], Effect.Pure, Stage.None, null, new(parameters.ToArray(), body.ToArray()), Seq<int>.Empty);
            }
            return null;
        }

        Value Fresh(PType t) => new($"v{count++}", t);

        Value Put(Func<Value, Instr> make, PType t) {
            var v = Fresh(t);
            body.Add(make(v));
            return v;
        }

        static (BigInteger Low, BigInteger High) Ends(PType t) => t.Kind == Kind.Bool ? (0, 1) : t.IsInt ? (Compiler.Range.Of(t).Low, Compiler.Range.Of(t).High) : (-(BigInteger.One << t.Width - 1) + 1, (BigInteger.One << t.Width - 1) - 1);

        Value Constant(PType t, BigInteger v) => Put(r => new Const(r, new[] { Literals.Bits(t, v) }), t);

        /// <summary>A constant that rules ask for: small, a power of two or beside one, or a run of ones.</summary>
        BigInteger Number(PType t) {
            var (low, high) = Ends(t);
            var one = rng.Next(5) switch {
                0 => rng.Next(-1, 4),
                1 => rng.Next(-9, 70),
                2 => t.IsFixed ? BigInteger.One << Fixed.Bits(t.Kind) : (BigInteger.One << rng.Next(t.Width)) - rng.Next(2),
                3 => -(BigInteger.One << rng.Next(t.Width)),
                _ => Drawn((t, low, high), rng),
            };
            return one < low || one > high ? rng.Next(2) : one;
        }

        /// <summary>The value of the term <paramref name="k"/> in the type <paramref name="t"/>, or null if it is none of that type.</summary>
        Value? Of(uint k, PType t) {
            var term = terms[k];
            uint Part(int nth) {
                var at = k + 1;
                while (nth-- > 0) at += terms[at].Size;
                return at;
            }
            const byte Step = 0, Type = 1, Letter = 2, Fixed = 3, Written = 4;
            switch (term.Is) {
                case Letter or Fixed: {
                    if (letters.TryGetValue(term.Number, out var known)) return known.Type == t ? known : null;
                    if (term.Is == Fixed) return t.IsFloat ? null : letters[term.Number] = Constant(t, Number(t));
                    var p = Fresh(t);
                    parameters.Add(p);
                    var ends = t.IsFloat ? (0, 0) : Ends(t);
                    if (!t.IsInt || t.Width > 64 || rng.Next(3) == 0) {
                        Ranges.Add((t, ends.Item1, ends.Item2));
                        return letters[term.Number] = p;
                    }
                    var (a, b) = (Number(t), Number(t));
                    Ranges.Add((t, BigInteger.Min(a, b), BigInteger.Max(a, b)));
                    return letters[term.Number] = Put(v => new Prove(v, p, BigInteger.Min(a, b), BigInteger.Max(a, b), !Ranges[^1].Low.IsZero && !Ranges[^1].High.IsZero && Ranges[^1].Low.Sign == Ranges[^1].High.Sign), t);
                }
                case Written: return t.IsFloat || term.Number < Ends(t).Low || term.Number > Ends(t).High ? null : Constant(t, term.Number);
                case Type: {
                    if (t.Kind != (Kind)term.Kind || Of(Part(0), type) is not { } x || !x.Type.IsInt || x.Type == t) return null;
                    return Put(v => new Conversion(v, ConvertOp.Convert, x), t);
                }
                case Step: break;
                default: return null;
            }
            var op = term.Op;
            if (op == 69) return t.Kind == Kind.I64 && Of(Part(0), PType.Fixed64) is { } bits ? Put(v => new Conversion(v, ConvertOp.Raw, bits), t) : null;
            if (op == 52) return Of(Part(0), PType.Bool) is { } s && Of(Part(1), t) is { } yes && Of(Part(2), t) is { } no ? Put(v => new Select(v, s, yes, no), t) : null;
            if (op == 53) return !t.IsFloat && t.Kind != Kind.Bool && Of(Part(0), t) is { } x0 && Of(Part(1), t) is { } lo && Of(Part(2), t) is { } hi ? Put(v => new Clamp(v, x0, lo, hi), t) : null;
            if (op is >= 45 and <= 50) {
                if (t.Kind != Kind.Bool || Of(Part(0), type) is not { } x || Of(Part(1), type) is not { } y || type.Kind == Kind.Bool && op > 46) return null;
                return Put(v => rng.Next(2) == 0 ? new Compare(v, (Cmp)(op - 45), x, y) : new Compare(v, ((Cmp)(op - 45)).Mirrored, y, x), t);
            }
            if (Of(Part(0), t) is not { } a0) return null;
            if (op >= 30) return t.Kind == Kind.Bool != (op == 34) && t.IsFloat ? null : Put(v => new Unary(v, (UnaryOp)(op - 30), a0), t);
            if (Of(Part(1), t) is not { } b0 || t.Kind == Kind.Bool && op is (< 9 or > 11) || !t.IsInt && t.Kind != Kind.Bool && op > 8 || t.IsFloat || op is (14 or 15) && t.Kind is not (Kind.U16 or Kind.U32 or Kind.U64)) return null;
            if (op is 2 or 4 or >= 7 and <= 11 && rng.Next(2) == 0) (a0, b0) = (b0, a0);
            return Put(v => new Binary(v, (Arith)(op - 2), op is 2 or 3 or 4 && t.IsInt ? (Mode)rng.Next(3) : op == 12 && rng.Next(2) == 0 ? Mode.Wrap : Mode.Proved, a0, b0), t);
        }
    }
}
