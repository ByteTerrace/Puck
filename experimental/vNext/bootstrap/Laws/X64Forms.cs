using System.Numerics;
using System.Text;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

// Differential test for individual CPU PIR instruction forms accepted by Verifier.
// Try arithmetic, comparison, select, clamp, conversion and lane templates on edge-biased inputs.
// Compare results in memory with the PIR interpreter, treating all NaNs as equal. Test comparisons both as
// values and branches. By default try 12 cases per variant, skipping FIX04. Excludes ptr and float16 operands,
// atomics and general control flow. X64Programs tests combinations.
public static unsafe class X64Forms {
    const int Place = 64, Result = 3 * Place, Bytes = 4 * Place;

    // Instruction template %r = ... over operands x, y, z; Fit specifies required preconditions.
    sealed record Form(string Name, string Line, PType Type, PType[] Operands, Fit Fit) {
        // Operand index emitted as a constant, or -1 to load all operands from memory.
        public int Fixed { get; init; } = -1;
        public bool Branches { get; init; }
    }

    // Precondition category required by the verifier or front end for the instruction.
    enum Fit { Any, Exact, Divisor, Count, Room, Twin, Whole }

    static readonly PType[] Kinds = [.. Enum.GetValues<Kind>().Where(k => k is not (Kind.Ptr or Kind.Float16 or Kind.Open) && !k.IsWide).Select(PType.Of)];
    static string Word(Enum e) => e.ToString().ToLowerInvariant();

    static IEnumerable<Form> All() {
        foreach (var e in Kinds) {
            for (var lanes = 1; lanes <= 4; lanes++) {
                var t = e with { Lanes = lanes };
                (PType, PType)[] shapes = lanes == 1 ? [(t, t)] : [(t, t), (t, e), (e, t)];
                foreach (var op in Enum.GetValues<Arith>()) {
                    foreach (var mode in Enum.GetValues<Mode>()) {
                        var word = Word(op) + (mode == Mode.Proved ? "" : "." + Word(mode));
                        var fit = op is Arith.Div or Arith.Rem && !e.IsFloat ? Fit.Divisor : op == Arith.Shl && mode == Mode.Proved ? Fit.Room : op is Arith.Shl or Arith.Shr ? Fit.Count : mode == Mode.Proved && e.IsInt && op is Arith.Add or Arith.Sub or Arith.Mul ? Fit.Exact : Fit.Any;
                        foreach (var (a, b) in shapes) yield return new($"{word} {a}, {b}", $"{word} %x, %y", t, [a, b], fit);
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
        yield return new("clmul u64", "clmul %x, %y", PType.Of(Kind.U128), [PType.Of(Kind.U64), PType.Of(Kind.U64)], Fit.Any);
        yield return new("crc32", "crc32 %x, %y", PType.Of(Kind.U32), [PType.Of(Kind.U32), PType.Of(Kind.U64)], Fit.Any);
        foreach (var word in new[] { PType.U32, PType.Of(Kind.U64) }) {
            yield return new($"bits.deposit {word}", "bits.deposit %x, %y", word, [word, word], Fit.Any);
            yield return new($"bits.extract {word}", "bits.extract %x, %y", word, [word, word], Fit.Any);
        }
    }

    // A function of one form: the proofs its operands need, then the form.
    static string Text(Form f) {
        var proofs = f.Operands.Select((_, i) => Proof(f, i)).ToArray();
        var head = string.Join(", ", f.Operands.Select((o, i) => $"%{"xyz"[i]}{(proofs[i] is null ? "" : "0")}: {o}"));
        return $"module form\nfn @f({head}) -> ({f.Type}) effect node {{\n{string.Concat(proofs)}  %r = {f.Line}\n  return %r\n}}\n";
    }

    // Each form that stands, compiled alone: x86/printed reads them.
    internal static IEnumerable<(string Name, byte[] Code)> Compiled() {
        foreach (var f in All().Where(Stands)) {
            var code = Puck.Compiler.X64.Linker.Compile(Parser.Parse(Text(f)), ["f"], false);
            var at = code.Function("f");
            yield return (f.Name, code.Text[at.Offset..(at.Offset + at.Size)]);
        }
    }

    static bool Stands(Form f) {
        try {
            Verifier.Verify(Parser.Parse(Text(f)));
            return true;
        } catch (Refusal) {
            return false;
        }
    }

    static (BigInteger Low, BigInteger High) Limits(PType e) => e.Kind switch {
        Kind.Bool => (0, 1),
        Kind.Fixed64 or Kind.Fixed32 => Formats.Fixed.Max(e.Kind == Kind.Fixed64 ? Kind.Fixed64 : Kind.Fixed32) is var most ? (-most, most) : default,
        Kind.Snorm16 => (short.MinValue, short.MaxValue),
        Kind.U8 or Kind.I8 or Kind.U16 or Kind.I16 or Kind.U32 or Kind.I32 or Kind.U64 or Kind.I64 or Kind.Float16 or Kind.Float32 or Kind.U128 or Kind.I128 or Kind.U256 or Kind.I256 or Kind.Unit64 or Kind.Open or Kind.Ptr
            => (Int.MinOf(e.Kind), Int.MaxOf(e.Kind)),
    };

    static string Spelled(PType e, BigInteger v) => Literals.Print(e, Literals.Bits(e, v));

    // Returns the prove line for operand %x0/%y0/%z0, or null if no proof is required.
    static string? Proof(Form f, int operand) {
        var (name, e) = ("xyz"[operand], f.Operands[operand].Element);
        if (f.Fit == Fit.Divisor) {
            var (low, high) = Limits(e);
            return operand == 1 ? $"  %{name} = prove %{name}0, {Spelled(e, low)}, {Spelled(e, high)}, nonzero\n" : $"  %{name} = prove %{name}0, {Spelled(e, e is { IsInt: true, IsSigned: true } ? low + 1 : low)}, {Spelled(e, high)}\n";
        }
        return f.Fit is Fit.Count or Fit.Room && operand == 1 && e.IsInt ? $"  %{name} = prove %{name}0, 0, {e.Width - 1}\n" : null;
    }

    static readonly BigInteger[] Near = [0, 1, 2, 3, 7, 10, 255, 256, 32767, 65535, 65536];

    // Samples a scalar value near type bounds, small constants, powers of two, or randomly.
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
        if (low >= high) return low;
        var width = high - low + 1;
        return rng.Next(3) switch { 0 => low, 1 => high, _ => low + (((new BigInteger(rng.NextInt64()) << 64) + rng.NextInt64()) % width) };
    }

    // Samples the second operand so the operation produces an exact result without overflowing the type.
    static BigInteger Exactly(Random rng, Arith op, PType e, BigInteger a) {
        var (low, high) = Limits(e);
        static BigInteger Down(BigInteger n, BigInteger d) => BigInteger.DivRem(n, d, out var r) is var q && r.Sign * d.Sign < 0 ? q - 1 : q;
        var (from, to) = op switch {
            Arith.Add => (low - a, high - a),
            Arith.Sub => (a - high, a - low),
            Arith.Mul => a.IsZero ? (low, high) : a.Sign > 0 ? (-Down(-low, a), Down(high, a)) : (-Down(-high, a), Down(low, a)),
            Arith.Div or Arith.Rem or Arith.Min or Arith.Max or Arith.And or Arith.Or or Arith.Xor or Arith.Shl or Arith.Shr or Arith.Rotl or Arith.Rotr
                => throw new ArgumentOutOfRangeException(nameof(op), op, "only add, sub and mul are fitted to an exact result"),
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
            // Sample fixed-point inputs whose floor and nearest integer fit the target type.
            Fit.Whole => Limits(f.Type.Element) is var (low, high) && Limits(f.Operands[0].Element) is var (least, most) ? From(rng, BigInteger.Max(least, low * 65536), BigInteger.Min(most, (high * 65536) + 32767)) : 0,
            Fit.Any or Fit.Exact or Fit.Divisor or Fit.Count or Fit.Room => Any(rng, f.Operands[0].Element),
        });
        var rest = f.Operands.Skip(1).Select((t, i) => Lanes(t, k => {
            var e = t.Element;
            switch (f.Fit) {
                case Fit.Divisor: return Any(rng, e) is var d && d.IsZero ? 1 : d;
                case Fit.Count or Fit.Room: return From(rng, 0, e.Width - 1);
                case Fit.Exact: return BigInteger.Zero;
                case Fit.Any or Fit.Twin or Fit.Whole: return rng.Next(4) == 0 && f.Operands[0].Element == e ? first[first.Length == 1 ? 0 : k % first.Length] : Any(rng, e);  // duplicate operands for comparisons
                default: throw new ArgumentOutOfRangeException(nameof(f), f.Fit, "names no fit");
            }
        })).ToArray();
        if (f.Fit == Fit.Room) {
            // Keep the bits that every count of the lane leaves room for. The sign stays too.
            first = [.. first.Select((x, k) => x >> (int)(first.Length == 1 ? rest[0].Max() : rest[0][rest[0].Length == 1 ? 0 : k]))];
        }
        if (f.Fit == Fit.Exact) {
            var op = Enum.Parse<Arith>(f.Line[..3], true);
            // Choose the broadcast scalar first, then fit each opposite lane. For subtraction preserve operand order.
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
    // Test each verified form with memory inputs, then replace one operand at a time with a constant.
    // Every form is verified (vector-only operations fail scalar verification without affecting vector forms).
    static readonly Lazy<List<Form>> Standing = new(() => [.. All().AsParallel().AsOrdered().Where(Stands)]);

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
            for (var b = 0; b < size; b++) memory[at + (k * size) + b] = (byte)(bits >> (8 * b));
        }
    }

    static BigInteger[] Read(byte[] memory, PType t) {
        var size = t.Width / 8;
        return [.. Enumerable.Range(0, t.Lanes).Select(k => {
            UInt128 bits = 0;
            for (var b = size - 1; b >= 0; b--) bits = (bits << 8) | memory[Result + (k * size) + b];
            return t.IsFloat ? (BigInteger)bits : Literals.Value(t.Element, bits);
        })];
    }

    public static void Forms() => Run(11, 12);

    // Runs every accepted form and constant variant with operands drawn from seed.
    public static void Run(int seed, int cases) {
        var (standing, forms, shown) = Ran(seed, cases, _ => true);
        Console.WriteLine($"x86/forms: {standing} forms ({forms} with constant variants), {shown} cases (seed {seed})");
    }

    /// <summary>
    /// Runs accepted forms whose first word matches <paramref name="which"/> (such as <c>add</c> or <c>popcount</c>)
    /// and returns counts of forms, constant variants, and cases run. <paramref name="ran"/> receives each case's
    /// name, result type, and operand types.
    /// </summary>
    internal static (int Forms, int Variants, int Cases) Ran(int seed, int cases, Func<string, bool> which, Action<string, PType, PType[]>? ran = null) {
        var rng = new Random(seed);
        var picked = Standing.Value.Where(f => which(f.Name.Split(' ', '.')[0])).ToList();
        var forms = picked.SelectMany(f => Enumerable.Range(-1, 1 + f.Operands.Length).Select(i => f with { Fixed = i })).ToList();
        var shown = 0;
        foreach (var some in forms.Chunk(512)) {
            // PIR has no NaN literal (spec/pir.md §3).
            var constants = some.Select(f => Values(rng, f).Select((v, i) => f.Operands[i].IsFloat ? [.. v.Select(b => float.IsNaN(BitConverter.UInt32BitsToSingle((uint)b)) ? 0 : b)] : v).ToArray()).ToArray();
            var text = new StringBuilder("module forms\n");
            for (var i = 0; i < some.Length; i++) text.Append(Function(some[i], i, constants[i]));
            var module = Parser.Parse(text.ToString());
            Verifier.Verify(module);
            using var native = Native.Load(module, [.. module.Functions.Select(f => f.Name)]);
            for (var i = 0; i < some.Length; i++) {
                var f = some[i];
                for (var c = 0; c < cases; c++) {
                    var v = Values(rng, f);
                    if (f.Fixed >= 0) {
                        if (f.Fit is Fit.Exact or Fit.Room) {
                            v = constants[i];  // keep exact-fit operand pair chosen with this constant
                        }
                        v[f.Fixed] = constants[i][f.Fixed];
                    }
                    var memory = new byte[Bytes];
                    for (var o = 0; o < v.Length; o++) Write(memory, o * Place, f.Operands[o], v[o]);
                    var machine = (byte[])memory.Clone();
                    string Case() => $"{f.Name}{(f.Fixed < 0 ? "" : $", {"xyz"[f.Fixed]} a constant")} of {string.Join(" and ", v.Select((x, o) => f.Operands[o].IsFloat ? string.Join(", ", x.Select(b => BitConverter.UInt32BitsToSingle((uint)b).ToString("R"))) : string.Join(", ", x)))}, seed {seed}";
                    try {
                        new Interpreter(module, memory).Call($"f{i}", [0]);
                    } catch (Refusal r) when (r.Code == "FIX04") {
                        continue;  // crossed clamp bounds; fixed-point has no result and front end enforces order
                    } catch (Refusal r) {
                        throw new LawFailure($"{Case()}: the interpreter refuses it: {r.Message}");
                    }
                    var want = Read(memory, f.Type);
                    shown++;
                    ran?.Invoke(f.Name, f.Type, f.Operands);
                    fixed (byte* m = machine) {
                        native.Call($"f{i}", (nint)m);
                    }
                    var got = Read(machine, f.Type);
                    for (var k = 0; k < want.Length; k++) {
                        var same = want[k] == got[k] || (f.Type.IsFloat && float.IsNaN(BitConverter.UInt32BitsToSingle((uint)want[k])) && float.IsNaN(BitConverter.UInt32BitsToSingle((uint)got[k])));
                        Assert.True(same, $"{Case()}: lane {k} expected {want[k]}, got native {got[k]}");
                    }
                }
            }
        }
        return (picked.Count, forms.Count, shown);
    }
}
