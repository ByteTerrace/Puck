using System.Numerics;
using System.Text;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// Every form an instruction has in CPU code: each operation, mode, scalar kind, number of lanes, broadcast and conversion that the verifier
/// takes, found by asking it, with its operands in registers and with either a constant; a compare as a value and as the branch it is held back
/// for. Each is a function over memory, run as emitted code and by the reference interpreter on operands at and around the edges of its types.
/// The random programs (<see cref="X64Programs"/>) test how instructions lie together; this says that none was left out.
/// </summary>
public static unsafe class X64Forms {
    const int Place = 64, Result = 3 * Place, Bytes = 4 * Place;

    /// <summary>An instruction <c>%r = ...</c> over operands x, y, z. <see cref="Fit"/> is what a proof would have to say of them.</summary>
    sealed record Form(string Name, string Line, PType Type, PType[] Operands, Fit Fit) {
        /// <summary>The operand written as a constant, or -1.</summary>
        public int Fixed { get; init; } = -1;
        public bool Branches { get; init; }
    }

    /// <summary>What the operands must be for the instruction to have a meaning: anything, or what the front end would prove.</summary>
    enum Fit { Any, Exact, Divisor, Count, Twin, Whole }

    static readonly PType[] Kinds = [.. Enum.GetValues<Kind>().Where(k => k is not (Kind.Ptr or Kind.F16)).Select(PType.Of)];
    static string Word(Enum e) => e.ToString().ToLowerInvariant();

    static IEnumerable<Form> All() {
        foreach (var e in Kinds) {
            for (var lanes = 1; lanes <= 4; lanes++) {
                var t = e with { Lanes = lanes };
                (PType, PType)[] shapes = lanes == 1 ? [(t, t)] : [(t, t), (t, e), (e, t)];
                foreach (var op in Enum.GetValues<Arith>()) {
                    foreach (var mode in Enum.GetValues<Mode>()) {
                        var word = Word(op) + (mode == Mode.Proved ? "" : "." + Word(mode));
                        var fit = op is Arith.Div or Arith.Rem && !e.IsFloat ? Fit.Divisor : op is Arith.Shl or Arith.Shr ? Fit.Count : mode == Mode.Proved && e.IsInt && op is Arith.Add or Arith.Sub or Arith.Mul ? Fit.Exact : Fit.Any;
                        foreach (var (a, b) in shapes) {
                            yield return new($"{word} {a}, {b}", $"{word} %x, %y", t, [a, b], fit);
                        }
                    }
                }
                foreach (var op in Enum.GetValues<UnaryOp>()) {
                    yield return new($"{Word(op)} {t}", $"{Word(op)} %x", t, [t], e.IsInt && op is UnaryOp.Neg or UnaryOp.Abs ? Fit.Twin : Fit.Any);
                }
                foreach (var op in Enum.GetValues<Cmp>()) {
                    yield return new($"{Word(op)} {t}", $"{Word(op)} %x, %y", PType.Bool, [t, t], Fit.Any);
                    yield return new($"if {Word(op)} {t}", $"{Word(op)} %x, %y", PType.Bool, [t, t], Fit.Any) { Branches = true };
                }
                yield return new($"select {t}", "select %x, %y, %z", t, [PType.Bool, t, t], Fit.Any);
                yield return new($"clamp {t}", "clamp %x, %y, %z", t, [t, t, t], Fit.Any);
                foreach (var op in Enum.GetValues<ConvertOp>()) {
                    foreach (var source in Kinds.Select(k => k with { Lanes = lanes })) {
                        yield return new($"{Word(op)} {source} to {t}", $"{Word(op)} {t}, %x", t, [source], op is ConvertOp.Round or ConvertOp.Floor ? Fit.Whole : Fit.Any);
                    }
                }
                if (lanes > 1) {
                    for (var lane = 0; lane < lanes; lane++) {
                        yield return new($"extract {t}, {lane}", $"extract %x, {lane}", e, [t], Fit.Any);
                        yield return new($"insert {t}, {lane}", $"insert %x, {lane}, %y", t, [t, e], Fit.Any);
                    }
                }
            }
        }
        foreach (var (word, wide) in new[] { (Kind.U64, Kind.U128), (Kind.I64, Kind.I128) }) {
            yield return new($"mul.wide {Word(word)}", "mul.wide %x, %y", PType.Of(wide), [PType.Of(word), PType.Of(word)], Fit.Any);
        }
    }

    static bool Stands(Form f) {
        var proofs = f.Operands.Select((_, i) => Proof(f, i)).ToArray();
        var head = string.Join(", ", f.Operands.Select((o, i) => $"%{"xyz"[i]}{(proofs[i] is null ? "" : "0")}: {o}"));
        try {
            Verifier.Verify(Parser.Parse($"module form\nfn @f({head}) -> ({f.Type}) effect node {{\n{string.Concat(proofs)}  %r = {f.Line}\n  return %r\n}}\n"));
            return true;
        } catch (Refusal) {
            return false;
        }
    }

    static (BigInteger Low, BigInteger High) Limits(PType e) => e.Kind switch {
        Kind.Bool => (0, 1),
        Kind.Fixed or Kind.Fixed32 => Formats.Fixed.Max(e.Kind == Kind.Fixed ? FixedType.Fixed : FixedType.Fixed32) is var most ? (-most, most) : default,
        Kind.Snorm16 => (short.MinValue, short.MaxValue),
        _ => (Int.MinOf(Enum.Parse<IntType>(e.Kind.ToString())), Int.MaxOf(Enum.Parse<IntType>(e.Kind.ToString()))),
    };

    static string Spelled(PType e, BigInteger v) => Literals.Print(e, Literals.Bits(e, v));

    /// <summary>The line that proves an operand, read as <c>%x0</c>, what its instruction asks for; null where it asks for nothing.</summary>
    static string? Proof(Form f, int operand) {
        var (name, e) = ("xyz"[operand], f.Operands[operand].Element);
        if (f.Fit == Fit.Divisor) {
            var (low, high) = Limits(e);
            return operand == 1 ? $"  %{name} = prove %{name}0, {Spelled(e, low)}, {Spelled(e, high)}, nonzero\n" : $"  %{name} = prove %{name}0, {Spelled(e, e is { IsInt: true, IsSigned: true } ? low + 1 : low)}, {Spelled(e, high)}\n";
        }
        return f.Fit == Fit.Count && operand == 1 && e.IsInt ? $"  %{name} = prove %{name}0, 0, {e.Width - 1}\n" : null;
    }

    static readonly BigInteger[] Near = [0, 1, 2, 3, 7, 10, 255, 256, 32767, 65535, 65536];

    /// <summary>A value of a scalar type: an end, one a little inside it, a small one, a power of two or beside it, or any.</summary>
    static BigInteger Any(Random rng, PType e) {
        var (low, high) = Limits(e);
        var v = rng.Next(6) switch {
            0 => low + rng.Next(3), 1 => high - rng.Next(3), 2 => Near[rng.Next(Near.Length)] * (rng.Next(2) == 0 ? 1 : -1),
            3 => ((BigInteger.One << rng.Next(e.Width)) + rng.Next(-1, 2)) * (rng.Next(2) == 0 ? 1 : -1),
            _ => new BigInteger(rng.NextInt64()) * (rng.Next(2) == 0 ? 1 : new BigInteger(rng.NextInt64())) >> rng.Next(e.Width),
        };
        return v < low ? low + (BigInteger.Abs(v) % (high - low + 1)) : v > high ? high - (v % (high - low + 1)) : v;
    }

    static BigInteger From(Random rng, BigInteger low, BigInteger high) {
        if (low >= high) {
            return low;
        }
        var width = high - low + 1;
        return rng.Next(3) switch { 0 => low, 1 => high, _ => low + (((new BigInteger(rng.NextInt64()) << 64) + rng.NextInt64()) % width) };
    }

    /// <summary>The last operand that gives the instruction an exact result in its type, at the ends of what does as often as not.</summary>
    static BigInteger Exactly(Random rng, Arith op, PType e, BigInteger a) {
        var (low, high) = Limits(e);
        static BigInteger Down(BigInteger n, BigInteger d) => BigInteger.DivRem(n, d, out var r) is var q && r.Sign * d.Sign < 0 ? q - 1 : q;
        var (from, to) = op switch {
            Arith.Add => (low - a, high - a),
            Arith.Sub => (a - high, a - low),
            _ => a.IsZero ? (low, high) : a.Sign > 0 ? (-Down(-low, a), Down(high, a)) : (-Down(-high, a), Down(low, a)),
        };
        return From(rng, BigInteger.Max(low, from), BigInteger.Min(high, to));
    }

    static BigInteger[][] Values(Random rng, Form f) {
        BigInteger[] Lanes(PType t, Func<int, BigInteger> one) => [.. Enumerable.Range(0, t.Lanes).Select(one)];
        if (f.Operands.Any(o => o.IsFloat)) {
            return [.. f.Operands.Select(o => Lanes(o, _ => o.IsFloat ? BitConverter.SingleToUInt32Bits(Real(rng)) : Any(rng, o.Element)))];
        }
        var first = Lanes(f.Operands[0], _ => f.Fit switch {
            Fit.Twin => BigInteger.Max(Any(rng, f.Operands[0].Element), Limits(f.Operands[0].Element).Low + 1),
            Fit.Divisor when f.Operands[0].IsInt && f.Operands[0].IsSigned => BigInteger.Max(Any(rng, f.Operands[0].Element), Limits(f.Operands[0].Element).Low + 1),
            // A whole number the result's type holds, and the fractions around it.
            Fit.Whole => Limits(f.Type.Element) is var (low, high) && Limits(f.Operands[0].Element) is var (least, most) ? From(rng, BigInteger.Max(least, low * 65536), BigInteger.Min(most, (high * 65536) + 32767)) : 0,
            _ => Any(rng, f.Operands[0].Element),
        });
        var rest = f.Operands.Skip(1).Select((t, i) => Lanes(t, k => {
            var e = t.Element;
            switch (f.Fit) {
                case Fit.Divisor: return Any(rng, e) is var d && d.IsZero ? 1 : d;
                case Fit.Count: return From(rng, 0, e.Width - 1);
                case Fit.Exact: return BigInteger.Zero;
                default: return rng.Next(4) == 0 && f.Operands[0].Element == e ? first[first.Length == 1 ? 0 : k % first.Length] : Any(rng, e);  // equal operands, for the compares
            }
        })).ToArray();
        if (f.Fit == Fit.Exact) {
            var op = Enum.Parse<Arith>(f.Line[..3], true);
            // One scalar serves every lane, so the other side is chosen against it; a sum's and a product's sides may change places, a difference's may not.
            if (rest[0].Length >= first.Length) {
                var b = f.Operands[0].Lanes == f.Operands[1].Lanes || op != Arith.Sub ? first : [Any(rng, f.Operands[0].Element)];
                first = b;
                rest[0] = Lanes(f.Operands[1], k => Exactly(rng, op, f.Type.Element, first[first.Length == 1 ? 0 : k]));
            } else {
                rest[0] = [Any(rng, f.Operands[1].Element)];
                first = Lanes(f.Operands[0], _ => op == Arith.Sub ? Minuend(rng, f.Type.Element, rest[0][0]) : Exactly(rng, op, f.Type.Element, rest[0][0]));
            }
        }
        return [first, .. rest];
    }

    static BigInteger Minuend(Random rng, PType e, BigInteger b) {
        var (low, high) = Limits(e);
        return From(rng, BigInteger.Max(low, low + b), BigInteger.Min(high, high + b));
    }

    static float Real(Random rng) => rng.Next(6) switch {
        0 => new[] { 0f, -0f, 1f, -1f, float.MaxValue, float.Epsilon, float.PositiveInfinity, float.NegativeInfinity, float.NaN }[rng.Next(9)],
        1 => rng.Next(-1000, 1000) / 8f,
        _ => MathF.ScaleB((float)(rng.NextDouble() - 0.5), rng.Next(-60, 60)),
    };

    /// <summary>What a form of floats gives: IEEE 754 to the nearest, as .NET's own; the lesser and the greater as minss and maxss.</summary>
    static BigInteger[] Floating(Form f, BigInteger[][] v) {
        var head = f.Line.Split(' ')[0];
        float R(int operand, int k) => BitConverter.UInt32BitsToSingle((uint)v[operand][v[operand].Length == 1 ? 0 : k]);
        static BigInteger Bits(float x) => BitConverter.SingleToUInt32Bits(x);
        float Nearest(BigInteger n) {
            var m = BigInteger.Abs(n);
            var shift = (int)Math.Max(0, (long)m.GetBitLength() - 24);
            var (q, r, half) = (m >> shift, m & ((BigInteger.One << shift) - 1), shift == 0 ? BigInteger.One : BigInteger.One << (shift - 1));
            q += r > half || (r == half && !q.IsEven) ? 1 : 0;
            return n.Sign * (float)(int)q * MathF.ScaleB(1, shift);
        }
        return [.. Enumerable.Range(0, f.Type.Lanes).Select(k => head switch {
            "add" => Bits(R(0, k) + R(1, k)), "sub" => Bits(R(0, k) - R(1, k)), "mul" => Bits(R(0, k) * R(1, k)), "div" => Bits(R(0, k) / R(1, k)),
            "min" => Bits(R(0, k) < R(1, k) ? R(0, k) : R(1, k)), "max" => Bits(R(0, k) > R(1, k) ? R(0, k) : R(1, k)),
            "neg" => Bits(-R(0, k)), "abs" => Bits(MathF.Abs(R(0, k))),
            "eq" => R(0, k) == R(1, k) ? 1 : 0, "ne" => R(0, k) != R(1, k) ? 1 : 0, "lt" => R(0, k) < R(1, k) ? 1 : 0, "le" => R(0, k) <= R(1, k) ? 1 : 0, "gt" => R(0, k) > R(1, k) ? 1 : 0, "ge" => R(0, k) >= R(1, k) ? 1 : 0,
            "select" => v[0][0].IsZero ? v[2][k] : v[1][k],
            "clamp" => (R(0, k) > R(1, k) ? R(0, k) : R(1, k)) is var up ? Bits(up < R(2, k) ? up : R(2, k)) : 0,
            "extract" => v[0][int.Parse(f.Line[^1..])],
            "insert" => k == int.Parse(f.Line.Split(", ")[1]) ? v[1][0] : v[0][k],
            "convert" when f.Operands[0].IsInt => Bits(Nearest(v[0][k])),
            "convert" when f.Operands[0].IsFixed => Bits(Nearest(v[0][k]) / 65536),
            "convert" when f.Operands[0].Kind == Kind.Snorm16 => Bits(MathF.Max((float)v[0][k] / 32767f, -1f)),
            _ => throw new NotSupportedException(f.Name),
        })];
    }

    /// <summary>The forms that stand, each with no constant and with each operand as one.</summary>
    static readonly Lazy<List<Form>> Standing = new(() => {
        // What no scalar of a kind has, no vector of it has either, which spares the verifier most of its refusals.
        var none = new HashSet<string>(StringComparer.Ordinal);
        var stands = new List<Form>();
        foreach (var f in All()) {
            var scalar = System.Text.RegularExpressions.Regex.Replace(f.Name, "vec[2-4]<(\\w+)>", "$1");
            if (none.Contains(scalar)) {
                continue;
            }
            if (Stands(f)) {
                stands.Add(f);
            } else if (f.Name == scalar) {
                none.Add(scalar);
            }
        }
        return stands;
    });

    static string Function(Form f, int number, BigInteger[][] constants) {
        var sb = new StringBuilder($"\nfn @f{number}(%self: ptr) -> () effect node {{\n");
        for (var i = 0; i < f.Operands.Length; i++) {
            var t = f.Operands[i];
            var name = "xyz"[i];
            if (f.Fixed == i) {
                var lanes = constants[i].Select(v => t.IsFloat ? Literals.Print(t.Element, (UInt128)v) : Spelled(t.Element, v)).ToArray();
                sb.Append($"  %{name} = const {t} {(t.IsVector ? $"({string.Join(", ", lanes)})" : lanes[0])}\n");
                continue;
            }
            var proof = Proof(f, i);
            sb.Append($"  %{name}{(proof is null ? "" : "0")} = load {t}, %self + {i * Place}\n{proof}");
        }
        sb.Append($"  %{(f.Branches ? "c" : "r")} = {f.Line}\n");
        if (f.Branches) {
            sb.Append("  %r = if %c -> (bool) {\n    %yes = const bool true\n    yield %yes\n  } else {\n    %no = const bool false\n    yield %no\n  }\n");
        }
        return sb.Append($"  store %r, %self + {Result}\n  return\n}}\n").ToString();
    }

    static void Write(byte[] memory, int at, PType t, BigInteger[] v) {
        var size = t.Width / 8;
        for (var k = 0; k < v.Length; k++) {
            var bits = t.IsFloat ? (UInt128)v[k] : Literals.Bits(t.Element, v[k]);
            for (var b = 0; b < size; b++) {
                memory[at + (k * size) + b] = (byte)(bits >> (8 * b));
            }
        }
    }

    static BigInteger[] Read(byte[] memory, PType t) {
        var size = t.Width / 8;
        return [.. Enumerable.Range(0, t.Lanes).Select(k => {
            UInt128 bits = 0;
            for (var b = size - 1; b >= 0; b--) {
                bits = (bits << 8) | memory[Result + (k * size) + b];
            }
            return t.IsFloat ? (BigInteger)bits : Literals.Value(t.Element, bits);
        })];
    }

    [Law("x86/forms")]
    public static void Forms() => Run(11, 24);

    /// <summary>Every form, with fresh operands from the seed.</summary>
    public static void Run(int seed, int cases) {
        var rng = new Random(seed);
        var forms = Standing.Value.SelectMany(f => Enumerable.Range(-1, 1 + f.Operands.Length).Select(i => f with { Fixed = i })).ToList();
        var shown = 0;
        foreach (var some in forms.Chunk(512)) {
            // There is no literal for a NaN (spec/pir.md §3).
            var constants = some.Select(f => Values(rng, f).Select((v, i) => f.Operands[i].IsFloat ? [.. v.Select(b => float.IsNaN(BitConverter.UInt32BitsToSingle((uint)b)) ? 0 : b)] : v).ToArray()).ToArray();
            var text = new StringBuilder("module forms\n");
            for (var i = 0; i < some.Length; i++) {
                text.Append(Function(some[i], i, constants[i]));
            }
            var module = Parser.Parse(text.ToString());
            Verifier.Verify(module);
            using var native = Native.Load(module, [.. module.Functions.Select(f => f.Name)]);
            for (var i = 0; i < some.Length; i++) {
                var f = some[i];
                for (var c = 0; c < cases; c++) {
                    var v = Values(rng, f);
                    if (f.Fixed >= 0) {
                        if (f.Fit == Fit.Exact) {
                            v = constants[i];  // what is exact beside this constant was chosen with it
                        }
                        v[f.Fixed] = constants[i][f.Fixed];
                    }
                    var memory = new byte[Bytes];
                    for (var o = 0; o < v.Length; o++) {
                        Write(memory, o * Place, f.Operands[o], v[o]);
                    }
                    var machine = (byte[])memory.Clone();
                    string Case() => $"{f.Name}{(f.Fixed < 0 ? "" : $", {"xyz"[f.Fixed]} a constant")} of {string.Join(" and ", v.Select((x, o) => f.Operands[o].IsFloat ? string.Join(", ", x.Select(b => BitConverter.UInt32BitsToSingle((uint)b).ToString("R"))) : string.Join(", ", x)))}, seed {seed}";
                    BigInteger[] want;
                    if (f.Operands.Append(f.Type).Any(o => o.IsFloat)) {
                        want = Floating(f, v);
                    } else {
                        try {
                            new Interpreter(module, memory).Call($"f{i}", [0]);
                        } catch (Refusal r) when (r.Code == "FIX04") {
                            continue;  // clamp's bounds crossed: fixed has no answer, and the front end proves them in order
                        } catch (Refusal r) {
                            throw new LawFailure($"{Case()}: the interpreter refuses it: {r.Message}");
                        }
                        want = Read(memory, f.Type);
                    }
                    shown++;
                    fixed (byte* m = machine) {
                        native.Call($"f{i}", (nint)m);
                    }
                    var got = Read(machine, f.Type);
                    for (var k = 0; k < want.Length; k++) {
                        var same = want[k] == got[k] || (f.Type.IsFloat && float.IsNaN(BitConverter.UInt32BitsToSingle((uint)want[k])) && float.IsNaN(BitConverter.UInt32BitsToSingle((uint)got[k])));
                        Assert.True(same, $"{Case()}: lane {k} is {want[k]}, and the code gives {got[k]}");
                    }
                }
            }
        }
        Console.WriteLine($"x86/forms: {Standing.Value.Count} forms, {forms.Count} with their constants, {shown} cases of seed {seed}");
    }
}
