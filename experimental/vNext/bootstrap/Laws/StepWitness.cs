using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// Holds the numbers handed over by Witnesses in the Puck checker. Every operand has passed its own check before
/// being used here. In particular the answer of a narrow instruction is never evidence for its own width. Compute
/// again from its inputs, in whole numbers or rationals, and require both the claim and the bits to agree.
/// </summary>
sealed class StepWitness {
    // Pir.Op and Formulas.Op in src/compiler. Other operations (parameters, loads, joins, ...) just hand over a value.
    enum Op {
        Formula, Constant, Add, Subtract, Multiply, Divide, Remainder, Min, Max, And, Or, Xor, Left, Right,
        Negate = 30, Abs, Root, WholeRoot, Equal = 45, Unequal, Less, AtMost, Greater, AtLeast, Select = 52,
        Convert = 64, Round, Floor, Narrow, Wrap, Raw, Prove, Vector, Extract, Insert, Load,
        Call = 88, Branch = 91, Loop, Stored = 201, Guard, Sum, Difference, Order, Index,
        Turns, Continues, Present, Linear,
    }
    enum Form { Number, Read, Add, Subtract, Multiply, Negate, Abs, Min, Max, Select, Lanes }
    enum Rounding { Nearest, Floor, Root }

    public long Held { get; private set; }
    /// <summary>How often each rule gave a range to a value that could have left it, and how many of those values were its least and its greatest.</summary>
    public Dictionary<string, (long Tried, long Low, long High)> Rules { get; } = new(StringComparer.Ordinal);
    readonly record struct Limits(BigInteger Low, BigInteger High, bool Nonzero, bool Ends);
    sealed record Part(Form Op, int Lanes, Exact Unit, Limits Range, Part[] Parts, int Input);
    sealed record Formula(Op Compare, Rounding How, Mode Mode, Part Of, Part? By, Part? Other);

    /// <summary>Reads the words written in witnesses.puck once, outside the interpreter loop.</summary>
    public sealed class Claim {
        readonly int site;
        readonly Op op;
        readonly Mode mode;
        readonly Kind kind;
        readonly int width;
        readonly int[] widths;
        readonly Limits limits;
        readonly Kind[] inputs;
        readonly Formula? formula;
        readonly BigInteger plus;
        readonly BigInteger[]? coefficients;
        readonly bool conditional;

        public Claim(ulong[] words, int at) {
            int Word() => checked((int)words[at++]);
            BigInteger Wide(int count = PType.WideWords) {
                var n = new BigInteger((long)words[at + count - 1]);
                for (var i = count - 2; i >= 0; i--) n = (n << 64) | words[at + i];
                at += count;
                return n;
            }
            Limits Span() {
                var count = Word();
                return new(Wide(count), Wide(count), Word() != 0, Word() != 0);
            }
            (Kind, int) Type() {
                var type = Word();
                return ((Kind)(type & byte.MaxValue), type >= 1 << 16 ? 1 - at : Math.Max(PType.WideWords, type >> 8));
            }
            site = Word();
            op = (Op)Word();
            if (op == Op.Linear) {
                conditional = Word() != 0;
                plus = Wide();
                List<Kind> kinds = [];
                List<int> sizes = [];
                List<BigInteger> times = [];
                for (var n = Wide(); !n.IsZero; n = Wide()) {
                    var (type, size) = Type();
                    if ((int)type == 0) {
                        plus += n * Wide();
                        continue;
                    }
                    kinds.Add(type);
                    sizes.Add(size);
                    times.Add(n);
                }
                inputs = [.. kinds];
                widths = [.. sizes];
                coefficients = [.. times];
                return;
            }
            mode = (Mode)Word();
            (kind, width) = Type();
            limits = Span();
            inputs = new Kind[Word()];
            widths = new int[inputs.Length];
            for (var i = 0; i < inputs.Length; i++) (inputs[i], widths[i]) = Type();
            if (op != Op.Formula) return;
            var read = 0;
            Part Read() {
                var what = (Form)Word();
                var parts = new Part[Word()];
                var lanes = Word();
                var unit = new Exact(Wide(), Wide());
                var span = Span();
                var input = what is Form.Read or Form.Select ? read++ : -1;
                for (var i = 0; i < parts.Length; i++) parts[i] = Read();
                return new(what, lanes, unit, span, parts, input);
            }
            var compare = (Op)Word();
            var how = (Rounding)Word();
            var ending = (Mode)Word();
            var divides = Word() != 0;
            formula = new(compare, how, ending, Read(), divides ? Read() : null, compare != Op.Formula ? Read() : null);
            if (read != inputs.Length) throw new LawFailure($"formula at {site} reads {read} inputs but has {inputs.Length}");
        }

        static BigInteger Scale(Kind k) => k.IsFixed ? FormulaJudge.Steps(k).N : 1;
        static BigInteger Cut(BigInteger n, Kind k, Mode how) {
            if (how == Mode.Wrap) {
                var modulus = BigInteger.One << (8 * k.Size);
                n &= modulus - 1;
                return (k.IsSigned || k.IsFixed) && 2 * n >= modulus ? n - modulus : n;
            }
            if (k.IsFixed) return FormulaJudge.Held(k, n);
            if (how != Mode.Sat) return n;
            var half = BigInteger.One << (8 * k.Size - 1);
            return k.IsSigned ? BigInteger.Clamp(n, -half, half - 1) : BigInteger.Clamp(n, 0, 2 * half - 1);
        }

        static BigInteger[] Take(Kind k, int words, BigInteger[][] args, ref int at) {
            if (!k.IsWide) return args[at++];
            var n = args[at + words - 1][0];
            if (k.IsSigned && n > long.MaxValue) n -= BigInteger.One << 64;
            for (var i = words - 2; i >= 0; i--) n = (n << 64) | args[at + i][0];
            at += words;
            return [n];
        }

        void Check(StepWitness w, Limits range, BigInteger n, Form? part = null) {
            w.Held++;
            if (range.Low != range.High) {
                var rule = $"{(kind.IsFixed ? $"{kind} " : "")}{part?.ToString() ?? op.ToString()}{(part is null && mode != Mode.Proved ? $" ({mode})" : "")}".ToLowerInvariant();
                var (tried, low, high) = w.Rules.GetValueOrDefault(rule);
                w.Rules[rule] = (tried + 1, low + (n == range.Low ? 1 : 0), high + (n == range.High ? 1 : 0));
            }
            if (n < range.Low || n > range.High && !(kind == Kind.U256 && !range.Ends && range.High == (BigInteger.One << 255) - 1) || range.Nonzero && n.IsZero) {
                throw new RangeWitness.Underclaim($"step of node {site}, {part?.ToString() ?? op.ToString()} of {kind} is {n}, outside {range.Low}..={range.High}{(range.Nonzero ? " without zero" : "")}");
            }
        }

        // A plan counts steps of its own unit, even when neither the step nor the count fits in a machine word.
        Exact Evaluate(StepWitness w, Part p, BigInteger[][] args, int lane) {
            lane %= p.Lanes;
            Exact Get(int n) => Evaluate(w, p.Parts[n], args, lane);
            Exact Join() {
                var at = lane;
                foreach (var item in p.Parts) {
                    if (at < item.Lanes) return Evaluate(w, item, args, at);
                    at -= item.Lanes;
                }
                throw new LawFailure($"no lane {lane} in formula at {site}");
            }
            Exact Limit() {
                var a = Get(0);
                var b = Get(1);
                return a.Compare(b) < 0 == (p.Op == Form.Min) ? a : b;
            }
            var x = p.Op switch {
                Form.Number => p.Range.Low * p.Unit,
                Form.Read => new Exact(args[p.Input][lane], Scale(inputs[p.Input])),
                Form.Add => Get(0) + Get(1), Form.Subtract => Get(0) - Get(1), Form.Multiply => Get(0) * Get(1),
                Form.Negate => 0 - Get(0), Form.Abs => Get(0).Abs,
                Form.Min or Form.Max => Limit(),
                Form.Select => Get(args[p.Input][0].IsZero ? 1 : 0),
                Form.Lanes => Join(),
            };
            var count = x / p.Unit;
            if (!count.D.IsOne) throw new RangeWitness.Underclaim($"node {site}, {p.Op} takes {count.N}/{count.D} steps of {p.Unit}");
            Check(w, p.Range, count.N, p.Op);
            return x;
        }

        BigInteger End(StepWitness w, Formula f, BigInteger[][] args, int lane) {
            var x = Evaluate(w, f.Of, args, lane);
            if (f.Other is { } other) {
                var order = x.Compare(Evaluate(w, other, args, lane));
                return f.Compare switch {
                    Op.Equal => order == 0, Op.Unequal => order != 0, Op.Less => order < 0, Op.AtMost => order <= 0,
                    Op.Greater => order > 0, Op.AtLeast => order >= 0, _ => throw new LawFailure($"no comparison {f.Compare}"),
                } ? 1 : 0;
            }
            if (f.By is { } by) x /= Evaluate(w, by, args, lane);
            var scale = Scale(kind);
            return Cut(f.How switch {
                Rounding.Floor => Exact.Floor(x * scale), Rounding.Nearest => Exact.Nearest(x * scale),
                Rounding.Root => Exact.NearestRoot(x * scale * scale),
            }, kind, f.Mode);
        }

        BigInteger Calculate(BigInteger a, BigInteger b) {
            if (op is Op.Convert or Op.Round or Op.Floor or Op.Narrow or Op.Wrap) {
                var x = new Exact(a * Scale(kind), Scale(inputs[0]));
                return Cut(op == Op.Floor ? Exact.Floor(x) : Exact.Nearest(x), kind, op == Op.Wrap ? Mode.Wrap : op == Op.Narrow ? Mode.Sat : Mode.Proved);
            }
            return Cut(op switch {
                Op.Add => a + b, Op.Subtract => a - b,
                Op.Multiply => kind.IsFixed ? Exact.Nearest(new Exact(a * b * Scale(kind), Scale(inputs[0]) * Scale(inputs[1]))) : a * b,
                Op.Divide => kind.IsFixed ? Exact.Nearest(new Exact(a * Scale(kind), b)) : a / b,
                Op.Remainder => a % b, Op.Left => a << (int)b, Op.Right => a >> (int)b,
                Op.Min => BigInteger.Min(a, b), Op.Max => BigInteger.Max(a, b),
                Op.Negate => -a, Op.Abs => BigInteger.Abs(a),
                _ => throw new LawFailure($"no arithmetic for {op}"),
            }, kind, mode);
        }

        public void Hold(StepWitness w, BigInteger[][] given, Dictionary<int, BigInteger[]>? reads) {
            var at = 0;
            if (coefficients is not null) {
                if (conditional && given[at++][0].IsZero) return;
                var sum = plus;
                for (var i = 0; i < inputs.Length; i++) sum += coefficients[i] * Take(inputs[i], widths[i], given, ref at).Single();
                w.Held++;
                if (sum.Sign > 0) throw new RangeWitness.Underclaim($"node {site}, the sum in the where clause exceeds zero by {sum}");
                return;
            }
            var made = Take(kind, width, given, ref at);
            BigInteger[][] args = inputs.Length == 0 ? [] : new BigInteger[inputs.Length][];
            for (var i = 0; i < inputs.Length; i++) {
                args[i] = widths[i] < 0 ? reads?.GetValueOrDefault(-widths[i]) ?? [] : Take(inputs[i], widths[i], given, ref at);
            }
            if (at != given.Length) throw new LawFailure($"node {site} expected {at} arguments and got {given.Length}");
            for (var i = 0; i < made.Length; i++) {
                BigInteger Arg(int n) => n < args.Length ? args[n][i % args[n].Length] : 0;
                if (op is Op.Present or Op.Continues) {
                    // A view uses the reserved length -1 instead of a separate present bit.
                    var absent = op == Op.Continues ? !Arg(0).IsZero : inputs[0] == Kind.Bool ? Arg(0).IsZero : Arg(0) == ulong.MaxValue;
                    if (!absent) Check(w, limits, made[i]);
                    continue;
                }
                if (op >= Op.Stored) {
                    Check(w, limits, op == Op.Sum ? made[i] + Arg(0) : made[i] - Arg(0));
                    continue;
                }
                var x = formula is not null ? End(w, formula, args, i) : args.Length == 0 ? made[i] : Calculate(Arg(0), Arg(1));
                Check(w, limits, x);
                if (x != made[i]) throw new RangeWitness.Underclaim($"node {site}, {op} of {kind} gives {x} and PIR gives {made[i]}");
            }
        }
    }
}
