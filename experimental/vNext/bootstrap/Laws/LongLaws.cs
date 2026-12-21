using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Puck.Compiler;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// front/long-integers: what a program can do with an integer of more than 64 bits gives what <see cref="BigInteger"/> gives, in the interpreter and as machine code for both targets.
/// </summary>
/// <remarks>
/// Each operation is a function of its own, and one beside it runs that over a view of numbers, so that arguments, results and what lies in memory are the same
/// four words or two. The numbers are 0, 1, each power of two and its neighbours, the ends of the type, and some of whole words of zeros and ones, through which a carry runs.
/// </remarks>
static class LongLaws {
    /// <summary>What an operation gives for <c>a</c>, <c>b</c> and <c>n</c>, or null where it is not asked.</summary>
    delegate BigInteger? Right(BigInteger a, BigInteger b, int n);
    /// <param name="Body">The lines of the function, with <c>T</c> for the type.</param>
    /// <param name="Gives">The type of the result.</param>
    sealed record Operation(string Body, string Gives, Right Right);

    static readonly Kind[] Types = [Kind.U128, Kind.I128, Kind.U256, Kind.I256];
    /// <summary>How many triples each operation gets, at most.</summary>
    const int Most = 3000;
    /// <summary>Where the interpreter's memory begins.</summary>
    const int Home = 4096;

    static IEnumerable<Operation> Operations(Kind t) {
        var (low, high, width) = (Int.MinOf(t), Int.MaxOf(t), Int.Width(t));
        bool Fits(BigInteger n) => n >= low && n <= high;
        BigInteger Bits(BigInteger n) => n & ((BigInteger.One << width) - 1);
        BigInteger Wrap(BigInteger n) => Int.Wrap(t, n);
        Operation Own(string body, Right right) => new(body, "T", right);
        Operation Truth(string test, Func<BigInteger, BigInteger, bool> holds) => new($"return if {test} then 1 else 0", "u32", (a, b, _) => holds(a, b) ? 1 : 0);
        var constant = (BigInteger.One << (width - 2)) - (BigInteger.One << 64) + 5;

        foreach (var (sign, exact) in new (string, Func<BigInteger, BigInteger, BigInteger>)[] { ("+", (a, b) => a + b), ("-", (a, b) => a - b), ("*", (a, b) => a * b) }) {
            yield return Own($"return wrap(a {sign} b)", (a, b, _) => Wrap(exact(a, b)));
            yield return Own($"return sat(a {sign} b)", (a, b, _) => Int.Sat(t, exact(a, b)));
            // A number that does not fit takes the other way.
            yield return Own($"let r: T = a {sign} b else {{ return 77 }} return r", (a, b, _) => exact(a, b) is var r && Fits(r) ? r : 77);
            yield return Own($"let r: T = a {sign} 3 else {{ return 77 }} return r", (a, _, _) => exact(a, 3) is var r && Fits(r) ? r : 77);
            yield return Own($"let r: T = a {sign} {constant} else {{ return 77 }} return r", (a, _, _) => exact(a, constant) is var r && Fits(r) ? r : 77);
            // Six times a whole product would need more bits than a comparison has.
            if (sign != "*") yield return Own($"let r: T = (a {sign} b) * 6 else {{ return 77 }} return r", (a, b, _) => exact(a, b) * 6 is var r && Fits(r) ? r : 77);
            yield return Own($"return wrap(a {sign} {constant})", (a, _, _) => Wrap(exact(a, constant)));
            yield return Own($"return wrap(a {sign} u64(n))", (a, _, n) => Wrap(exact(a, n)));
        }
        yield return Own("return a & b", (a, b, _) => Wrap(Bits(a) & Bits(b)));
        yield return Own("return a | b", (a, b, _) => Wrap(Bits(a) | Bits(b)));
        yield return Own("return a ^ b", (a, b, _) => Wrap(Bits(a) ^ Bits(b)));
        yield return Own("return ~a", (a, _, _) => Wrap(~a));
        yield return Own("return a & ~b", (a, b, _) => Wrap(Bits(a) & Bits(~b)));
        yield return Own("return wrap(a << n)", (a, _, n) => Wrap(a << n));
        yield return Own("return a >> n", (a, _, n) => a >> n);
        foreach (var n in new[] { 1, 63, 64, 65, width - 1 }) {
            yield return Own($"return wrap(a << {n})", (a, _, _) => Wrap(a << n));
            yield return Own($"return a >> {n}", (a, _, _) => a >> n);
        }
        yield return Own("return min(a, b)", (a, b, _) => BigInteger.Min(a, b));
        yield return Own("return max(a, b)", (a, b, _) => BigInteger.Max(a, b));
        yield return Own($"return clamp(a, {-(t.IsSigned ? constant : 0)}, {constant})", (a, _, _) => BigInteger.Clamp(a, t.IsSigned ? -constant : 0, constant));
        yield return Own("return if a < b then a else b", (a, b, _) => BigInteger.Min(a, b));
        yield return Truth("a < b", (a, b) => a < b);
        yield return Truth("a <= b", (a, b) => a <= b);
        yield return Truth("a > b", (a, b) => a > b);
        yield return Truth("a >= b", (a, b) => a >= b);
        yield return Truth("a == b", (a, b) => a == b);
        yield return Truth("a != b", (a, b) => a != b);
        yield return Truth($"a < {constant}", (a, _) => a < constant);
        yield return Truth($"a == {constant}", (a, _) => a == constant);
        // The least number divided by -1 is one more than the greatest.
        var guard = t.IsSigned ? $"if b == 0 or a == {low} {{ return b }}" : "if b == 0 { return b }";
        BigInteger Over(BigInteger a, BigInteger b, Func<BigInteger> quotient) => b.IsZero || t.IsSigned && a == low ? b : quotient();
        yield return Own($"{guard} return a / b", (a, b, _) => Over(a, b, () => BigInteger.Divide(a, b)));
        yield return Own($"{guard} return a % b", (a, b, _) => Over(a, b, () => BigInteger.Remainder(a, b)));
        foreach (var by in new BigInteger[] { 3, 10, 1 << 20, ulong.MaxValue, constant }) {
            yield return Own($"return a / {by}", (a, _, _) => BigInteger.Divide(a, by));
            yield return Own($"return a % {by}", (a, _, _) => BigInteger.Remainder(a, by));
        }
        // Divisors of one word and of two have ways of their own.
        yield return Own("let d: u64 = wrap(b) if d == 0 { return a } return a / d", (a, b, _) => (b & ulong.MaxValue) is { IsZero: false } d ? BigInteger.Divide(a, d) : a);
        yield return Own("let d: u64 = wrap(b) if d == 0 { return a } return a % d", (a, b, _) => (b & ulong.MaxValue) is { IsZero: false } d ? BigInteger.Remainder(a, d) : a);
        if (t.IsSigned) {
            yield return Own("return wrap(-a)", (a, _, _) => Wrap(-a));
            yield return Own($"if a == {low} {{ return 0 }} return abs(a)", (a, _, _) => a == low ? 0 : BigInteger.Abs(a));
        } else {
            yield return new("return popcount(a)", "u32", (a, _, _) => Int.Ones(Kind.U128, 0) + Enumerable.Range(0, width).Count(k => !(a >> k).IsEven));
            yield return new("return lzcnt(a)", "u32", (a, _, _) => width - (int)a.GetBitLength());
            yield return new("return tzcnt(a)", "u32", (a, _, _) => a.IsZero ? width : Enumerable.Range(0, width).First(k => !(a >> k).IsEven));
        }
        yield return Own("return table[n % 3]", (_, _, n) => Table(t)[n % 3]);
        if (PType.Of(t).IsWide) {
            // Each half has laws of its own for `float32`, so the whole is held to them.
            var half = t.IsSigned ? Kind.I128 : Kind.U128;
            var part = $"clamp(a, {Int.MinOf(half)}, {Int.MaxOf(half)})";
            yield return Truth($"float32({part}) == float32({half.Name}({part}))", (_, _) => true);
            // What a number between 2^127 and 2^128 gives lies on either side of this one, and is not asked.
            var between = 3 * (BigInteger.One << 126);
            BigInteger? Beyond(BigInteger a) => a >= BigInteger.One << 128 ? 1 : a <= BigInteger.One << 127 ? 0 : null;
            yield return new($"return if float32(a) > {between}.0 then 1 else 0", "u32", (a, _, _) => Beyond(a));
            if (t.IsSigned) yield return new($"return if float32(a) < -{between}.0 then 1 else 0", "u32", (a, _, _) => Beyond(-a));
        }
        // Between the widths, each way.
        foreach (var k in new[] { Kind.U8, Kind.I16, Kind.U32, Kind.I32, Kind.U64, Kind.I64 }.Concat(Types).Where(k => k != t)) {
            var (least, most) = (Int.MinOf(k), Int.MaxOf(k));
            yield return new("return wrap(a)", k.Name, (a, _, _) => Int.Wrap(k, a));
            yield return new($"let r: {k.Name} = a else {{ return 77 }} return r", k.Name, (a, _, _) => a >= least && a <= most ? a : 77);
            yield return Own($"let part: {k.Name} = wrap(b) return wrap(part)", (_, b, _) => Wrap(Int.Wrap(k, b)));
            yield return Truth($"a < {k.Name}(clamp(b, 0, 100))", (a, b) => a < BigInteger.Clamp(b, 0, 100));
        }
    }

    static BigInteger[] Table(Kind t) => [Int.MinOf(t), 5, Int.MaxOf(t) - 1];

    /// <summary>The numbers that are tried: the edges of each word, and some whose words are all zeros, all ones or drawn.</summary>
    static List<BigInteger> Numbers(Kind t, Random rng) {
        var width = Int.Width(t);
        var powers = Enumerable.Range(1, width).Select(k => BigInteger.One << k).SelectMany(p => new[] { p - 1, p, p + 1 });
        var edges = powers.Concat([0, 1, 2, 3]).SelectMany(n => new[] { n, -n }).Concat([Int.MinOf(t), Int.MinOf(t) + 1, Int.MaxOf(t), Int.MaxOf(t) - 1]).Where(n => n >= Int.MinOf(t) && n <= Int.MaxOf(t));
        BigInteger Word() => rng.Next(4) switch { 0 => 0, 1 => ulong.MaxValue, 2 => rng.Next(4), _ => (ulong)rng.NextInt64(long.MinValue, long.MaxValue) };
        var runs = Enumerable.Range(0, 200).Select(_ => Int.Wrap(t, Enumerable.Range(0, width / 64).Aggregate(BigInteger.Zero, (n, _) => n << 64 | Word())));
        return [.. edges.Concat(runs).Distinct()];
    }

    static string Program(Kind t, IReadOnlyList<Operation> all) => Regex.Replace($"module Long\nconst table: [T; 3] = [{string.Join(", ", Table(t))}]\n" + string.Concat(all.Select((o, i) => $$"""
        fn f{{i}}(a: T, b: T, n: u32 in 0..{{Int.Width(t)}}) -> {{o.Gives}} { {{o.Body}} }
        fn g{{i}}(from: [T], by: [u32 in 0..{{Int.Width(t)}}], to: &[{{o.Gives}}]) {
          for k in 0..length(to) bound 65536 {
            let a = from[k * 2] else { return }
            let b = from[k * 2 + 1] else { return }
            let n = by[k] else { return }
            to[k] = f{{i}}(a = a, b = b, n = n)
          }
        }

        """.ReplaceLineEndings("\n"))), @"\bT\b", t.Name);

    public static void Hold() => Hold(Random.Shared.Next(1_000_000));

    public static void Hold(int seed) {
        foreach (var t in Types) {
            var wrong = Wrong(t, seed, out var tried);
            Assert.True(wrong is null, $"seed {seed}: {wrong}");
            Console.WriteLine($"front/long-integers: seed {seed}, {tried} operations of `{t.Name}` give what BigInteger gives, in the interpreter and as machine code for {(Tier.UpperRuns ? "both targets" : "ISA 1, and are made for ISA 2, which this machine does not run")}");
        }
        foreach (var t in Types) Crosses(t);
        if (Types.Contains(Kind.U256)) Planted(seed);
    }

    /// <summary>Such a number goes to a function of another module and comes back, by itself, in a struct and as an optional value, each word in a register of its own.</summary>
    static void Crosses(Kind t) {
        const string Far = "module Far export struct Pair { a: T b: u8 } export fn less(a: T, b: u64, c: T) -> T { return wrap(a - b * c) } "
            + "export fn half(a: T) -> T? { if a % 2 != 0 { return none } return a / 2 } export fn turned(p: Pair, n: u32 in 0..64) -> Pair { return Pair(a = p.a >> n, b = p.b) }\n";
        const string Near = """
            module Near
            import Far
            fn same(a: T, b: u64, c: T, n: u32 in 0..64) -> bool {
              let p = Far.turned(p = Far.Pair(a = a, b = 3), n = n)
              if p.a != a >> n or p.b != 3 or Far.less(a = a, b = b, c = c) != wrap(a - b * c) { return false }
              let h = Far.half(a = a) else { return a % 2 != 0 }
              return h * 2 == a
            }
            property(a: T, b: u64, c: T, n: u32 in 0..64) { same(a = a, b = b, c = c, n = n) }
            state { n: T = 7 }
            tick { n = Far.less(a = n, b = 3, c = 5) }
            world near { rate 60 Near() budget { cpu 64 KiB, gpu 1 MiB } }

            """;
        string Of(string text) => Regex.Replace(text.ReplaceLineEndings("\n"), @"\bT\b", t.Name);
        var made = new Session().Compile([new Source("far.puck", Of(Far)), new Source("near.puck", Of(Near))], true);
        Assert.True(made.Succeeded, $"`{t.Name}` does not cross between modules: {string.Join('\n', made.All.Take(4))}");
        Assert.True(new Trials().Try(made).FirstOrDefault() is not { } wrong, $"{new Trials().Try(made).FirstOrDefault()}");
        var words = string.Join(',', Enumerable.Repeat("u64", t.Size / sizeof(ulong)));
        Assert.Equal($"fn({words},u64,{words})->{words}", made.Modules["Far"].Interface.Exports.Single(e => e.Name == "less").Signature.Text, $"the registers of `{t.Name}`");
    }

    /// <summary>A carry that is lost between the second word and the third shows, whichever way the numbers are drawn, and so does a product that skips a word that is not zero.</summary>
    static void Planted(int seed) {
        foreach (var (plant, what) in new[] { (Plants.CarryLost, "a carry is lost between the second word and the third"), (Plants.WordSkipped, "a product leaves out the top word of a factor times the lowest of the other") }) {
            Plants.Now = plant;
            try {
                Assert.True(Wrong(Kind.U256, seed, out _) is not null, $"seed {seed}: nobody notices that {what}");
            } finally {
                Plants.Now = null;
            }
        }
    }

    /// <summary>The first answer that is not BigInteger's, or null.</summary>
    static unsafe string? Wrong(Kind t, int seed, out int tried) {
        var rng = new Random(seed);
        var all = Operations(t).ToList();
        var made = new Session().Compile([new Source("long.puck", Program(t, all))], false);
        Assert.True(made.Succeeded, $"the operations of `{t.Name}` are refused: {string.Join('\n', made.All.Take(5))}");
        tried = all.Count;
        string[] roots = [.. all.Select((_, i) => $"g{i}")];
        var code = Inliner.Run(made.Modules["Long"].Pir!, roots);
        using var low = Native.Load(code, roots, tier: Tier.Low);
        using var upper = Native.Load(code, roots, tier: Tier.Upper);
        var (numbers, width) = (Numbers(t, rng), Int.Width(t));
        // Each number stands on each side at least once.
        var few = numbers.OrderBy(_ => rng.Next()).ToList();
        var triples = numbers.Zip(few).Select(p => (A: p.First, B: p.Second)).Concat(Enumerable.Range(0, Most - numbers.Count).Select(_ => (A: numbers[rng.Next(numbers.Count)], B: numbers[rng.Next(numbers.Count)])))
            .Select((p, k) => (p.A, p.B, N: k < 3 * width ? k / 3 : rng.Next(width))).ToArray();
        for (var i = 0; i < all.Count; i++) {
            var gives = all[i].Gives == "T" ? t : Kinds.Named(all[i].Gives)!.Value;
            var cases = triples.Where(x => all[i].Right(x.A, x.B, x.N) is not null).ToArray();
            var (by, to) = (2 * cases.Length * t.Size, Measure.Round((2 * cases.Length * t.Size) + (cases.Length * sizeof(uint)), 64));
            var fresh = new byte[to + (cases.Length * gives.Size)];
            for (var k = 0; k < cases.Length; k++) {
                Int.Write(t, cases[k].A, fresh.AsSpan(2 * k * t.Size));
                Int.Write(t, cases[k].B, fresh.AsSpan(((2 * k) + 1) * t.Size));
                BinaryPrimitives.WriteInt32LittleEndian(fresh.AsSpan(by + (k * sizeof(uint))), cases[k].N);
            }
            // The interpreter is slow, and sees each number once.
            foreach (var (how, run, many) in new (string, Func<byte[], byte[]>, int)[] { ("the interpreter", Told, numbers.Count), ("ISA 1", m => Ran(low, m), cases.Length), ("ISA 2", m => Ran(upper, m), cases.Length) }) {
                if (how == "ISA 2" && !Tier.UpperRuns) continue;
                var memory = run((byte[])fresh.Clone());
                for (var k = 0; k < Math.Min(many, cases.Length); k++) {
                    var (a, b, n) = cases[k];
                    var (got, right) = (Int.Read(gives, memory.AsSpan(to + (k * gives.Size))), all[i].Right(a, b, n)!.Value);
                    if (got != right) return $"for a = {a}, b = {b}, n = {n} {how} gives {got}, BigInteger {right}: fn f(a: {t.Name}, b: {t.Name}, n: u32) -> {gives.Name} {{ {all[i].Body} }}";
                }
            }

            byte[] Told(byte[] memory) {
                new Interpreter(code, memory) { MemoryBase = Home }.Call(roots[i], [.. new BigInteger[] { Home, 2 * cases.Length, Home + by, cases.Length, Home + to, Math.Min(numbers.Count, cases.Length) }.Select(x => new[] { x })]);
                return memory;
            }
            byte[] Ran(Native native, byte[] memory) {
                var at = (byte*)NativeMemory.AlignedAlloc((nuint)memory.Length, 64);
                try {
                    memory.CopyTo(new Span<byte>(at, memory.Length));
                    native.Call(roots[i], (long)at, 2 * cases.Length, (long)(at + by), cases.Length, (long)(at + to), cases.Length);
                    new Span<byte>(at, memory.Length).CopyTo(memory);
                    return memory;
                } finally {
                    NativeMemory.AlignedFree(at);
                }
            }
        }
        return null;
    }

    // ---- in a state

    /// <summary>A world with numbers of two types in structs, an array, an optional value and a population, which fill their types tick by tick.</summary>
    static string Edition(string up, string down) => $$"""
        module Herd
        struct Part { more: {{up}} = 7 less: {{down}} = 1 }
        state {
          row: [Part; 3]
          some: {{up}}? = none
          flock: [Part; ..=9]
          turn: u32 = 0
        }
        fn next(of: Part, k: u32) -> Part {
          let more: {{up.Split(' ')[0]}} = wrap(of.more * 251 + k)
          let less: {{down.Split(' ')[0]}} = wrap(of.less * -77 - k % 9)
          return Part(more = clamp(more), less = clamp(less))
        }
        tick {
          turn = wrap(turn + 1)
          for i in 0..3 { row[i] = next(of = row[i], k = wrap(turn + i)) }
          some = if turn % 5 == 0 then none else row[0].more
          flock.add(row[turn % 3])
          for (id, part) in &flock { if id.slot % 4 == turn % 4 { flock.remove(id) } else { part = next(of = part, k = id.slot) } }
        }
        world slice {
          rate 2520
          Herd()
          budget { cpu 1 MiB, gpu 1 MiB }
        }
        """;

    /// <summary>
    /// States of numbers of every width, some with a range, are loaded by the node where the compiler loads them: a drawn number, or one beside an end of its range.
    /// </summary>
    public static void Loads() => Loads(Random.Shared.Next(1_000_000));
    public static void Loads(int seed) {
        const int layouts = 40, states = 30;
        var (rng, judge, seen) = (new Random(seed), PopulationLaws.Judge(), new int[2]);
        Kind[] kinds = [Kind.U8, Kind.I16, Kind.U32, Kind.I64, Kind.U128, Kind.I128, Kind.U256, Kind.I256];
        for (var n = 0; n < layouts; n++) {
            var fields = Enumerable.Range(0, rng.Next(1, 6)).Select(k => {
                var kind = kinds[rng.Next(kinds.Length)];
                var ends = Numbers(kind, rng).OrderBy(_ => rng.Next()).Take(2).Order().ToArray();
                LType number = new ScalarType(kind, rng.Next(3) == 0 ? null : new Bounds(ends[0], ends[1]));
                return new Field($"f{k}", rng.Next(3) == 0 ? new ArrayType(number, rng.Next(1, 4)) : number);
            }).ToArray();
            var layout = new LayoutDescriptor(LayoutRule.State, new StructType(fields));
            var (text, offsets) = (layout.Encode(), Measure.Struct(layout.Root, LayoutRule.State).Offsets);
            Assert.Equal(layout.Hash, LayoutDescriptor.Decode(text).Hash, $"seed {seed}: a layout that is read back is another: {layout.Root}");
            for (var k = 0; k < states; k++) {
                var block = new byte[layout.Size];
                foreach (var (f, at) in fields.Zip(offsets)) {
                    var (number, count) = f.Type is ArrayType a ? ((ScalarType)a.Element, a.Count) : ((ScalarType)f.Type, 1);
                    for (var i = 0; i < count; i++) {
                        var (low, high) = number.Limits is { } b ? (b.Low, b.High) : (Int.MinOf(number.Kind), Int.MaxOf(number.Kind));
                        // Within the range, but for one number in twelve.
                        var past = rng.Next(12) == 0 ? 1 : 0;
                        var value = rng.Next(3) switch { 0 => low - past, 1 => high + past, _ => low + (new BigInteger(rng.NextInt64()) * (high - low) / long.MaxValue) };
                        Int.Write(number.Kind, value, block.AsSpan(at + (i * number.Kind.Size)));
                    }
                }
                var (want, got) = (PopulationLaws.Loaded(layout, block), judge(text, block) % 10);
                seen[want]++;
                Assert.True(got == want, $"seed {seed}: the compiler {(want == 1 ? "loads" : "refuses")} a state that the node says {got} to: {layout.Root}\n{Convert.ToHexString(block)}");
            }
        }
        Assert.True(seen.All(n => n > 50), $"seed {seed}: of the states, {seen[0]} are refused and {seen[1]} loaded");
        // Each edit gives the numbers more room, or a range that holds some of them.
        PopulationLaws.Played([Edition("u16", "i8"), Edition("u64", "i32"), Edition("u128", "i128"), Edition("u128 in 7..=1 << 100", "i128 in -(1 << 90)..=3"),
            .. Types.Contains(Kind.U256) ? new[] { Edition("u256", "i256"), Edition("u256 in 7..=1 << 200", "i256 in -(1 << 190)..=3") } : []], null);
        Console.WriteLine($"node/long-integers: seed {seed}, the node and the compiler agree on {seen[1]} states that can be loaded and {seen[0]} that cannot, with numbers of up to 256 bits");
    }
}
