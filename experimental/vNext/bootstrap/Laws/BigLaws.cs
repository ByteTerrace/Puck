using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Puck.Compiler;

namespace Puck.Laws;

/// <summary>
/// std/big-integers: what <c>src/std/bigintegers.puck</c> gives as machine code is what <see cref="BigInteger"/> gives, and it says whether the answer
/// fitted as BigInteger says, for numbers of up to ten words drawn from words that carries run through (0, 1, 2⁶³ and their neighbours, all ones),
/// rooms one word short, exact and longer, and the case of algorithm D that adds the divisor back.
/// </summary>
static unsafe class BigLaws {
    /// <summary>Runs operation <c>load(u32, t)</c> over the views whose lengths and addresses the table at <c>t</c> holds.</summary>
    const string Entered = """
        raw module Try
        import BigIntegers
        fn yes(b: bool) -> i64 { return if b then 1 else 0 }
        export fn go(t: ptr) -> i64 {
          let op = load(u32, t)
          let (an, bn, on, pn) = (load(u32, t + 4), load(u32, t + 8), load(u32, t + 12), load(u32, t + 16))
          let by = load(u64, t + 24)
          if an > 1000000 or bn > 1000000 or on > 1000000 or pn > 1000000 { return -4 }
          let a = view_from_pointer([u64], load(ptr, t + 32), an)
          let b = view_from_pointer([u64], load(ptr, t + 40), bn)
          let out = view_from_pointer(&[u64], load(ptr, t + 48), on)
          let other = view_from_pointer(&[u64], load(ptr, t + 56), pn)
          if op == 0 { return yes(b = BigIntegers.add(a = a, b = b, out = out)) }
          if op == 1 { return yes(b = BigIntegers.subtract(a = a, b = b, out = out)) }
          if op == 2 { return yes(b = BigIntegers.multiply(a = a, b = b, out = out)) }
          if op == 3 { return yes(b = BigIntegers.divide(n = a, d = b, quotient = out, remainder = other)) }
          if op == 4 { return yes(b = BigIntegers.shift_left(a = a, by = by, out = out)) }
          if op == 5 { return yes(b = BigIntegers.shift_right(a = a, by = by, out = out)) }
          if op == 6 {
            let order = BigIntegers.compare(a = a, b = b) else { return -9 }
            return i64(order)
          }
          if op == 7 {
            let text = view_from_pointer(&[u8], load(ptr, t + 56), pn)
            let count = BigIntegers.write_decimal(a = a, work = out, out = text) else { return -1 }
            return wrap(i64(count))
          }
          if op == 8 {
            let text = view_from_pointer([u8], load(ptr, t + 32), an)
            return yes(b = BigIntegers.read_decimal(text = text, out = out))
          }
          if op == 9 { return yes(b = BigIntegers.multiply_add(a = a, by = by, plus = load(u64, t + 64), out = out)) }
          if op == 10 {
            let d: u64 in 1..=greatest(u64) = by else { return -2 }
            let rest = BigIntegers.divide_word(a = a, by = d, quotient = out) else { return -1 }
            return i64(rest & 0x7fffffffffffffff)
          }
          if op == 11 {
            let size = BigIntegers.bits(a = a) else { return -1 }
            return i64(size)
          }
          return -3
        }
        """;

    public static void Check() => Check(1);

    public static void Check(int seed) {
        static IEnumerable<string> Under(string folder) => Directory.GetFiles(Path.Combine(Paths.Root, folder), "*.puck", SearchOption.AllDirectories).Order(StringComparer.Ordinal);
        var made = new Session().Compile([new Source("entered.puck", Entered), .. Under("src/std").Select(f => new Source(f, File.ReadAllText(f)))], false);
        Assert.True(made.Succeeded, string.Join('\n', made.Diagnostics.Take(5)));
        var name = made.Modules["Try"].Pir!.Functions.First(f => f.Name.EndsWith("go", StringComparison.Ordinal)).Name;
        using var native = Native.Enter([made.Modules["Try"].Pir!, .. made.Modules.Values.Where(m => m.Name != "Try" && m.Pir is not null).Select(m => m.Pir!)], [name]);
        var random = new Random(seed);
        var asked = 0;
        // Algorithm D guesses one too many here, and adds the divisor back (Warren, Hacker's Delight, divmnu's tests, in words of 64 bits).
        var back = Words([0, 0, 1UL << 63, (1UL << 63) - 1]);
        var by = Words([1, 0, 1UL << 63]);
        Divided(native, name, back, by, 4, 5, "the case that adds back");
        for (var k = 0; k < 6000; k++) {
            var (a, b) = (Drawn(random), Drawn(random));
            var room = Math.Max(0, Size(a, b) + random.Next(-1, 3));
            var what = $"seed {seed}, case {k}: a = {a}, b = {b}, {room} words";
            Ruled(native, name, 0, a, b, room, a + b, what + ", a + b");
            Ruled(native, name, 1, a, b, room, a - b, what + ", a - b", a >= b);
            Ruled(native, name, 2, a, b, Math.Max(0, Words(a) + Words(b) + random.Next(-2, 2)), a * b, what + ", a * b");
            var shift = (ulong)random.Next(0, 200);
            Ruled(native, name, 4, a, BigInteger.Zero, room + (int)shift / 64, a << (int)shift, what + $", a << {shift}", by: shift);
            Ruled(native, name, 5, a, BigInteger.Zero, room, a >> (int)shift, what + $", a >> {shift}", by: shift);
            var compared = Call(native, name, 6, a, b, 0, 0, 0, out _, out _);
            Assert.True(compared == a.CompareTo(b), $"{what}: compare gives {compared}");
            Assert.True(Call(native, name, 11, a, b, 0, 0, 0, out _, out _) == (long)a.GetBitLength(), $"{what}: bits");
            if (!b.IsZero) Divided(native, name, a, b, Math.Max(0, Words(a) - Words(b) + 1 + random.Next(-1, 2)), Words(a) + 1 + random.Next(-1, 2), what);
            Divided(native, name, a, BigInteger.Zero, 10, 12, what + " over zero");
            var word = (ulong)random.NextInt64() | (random.Next(2) == 0 ? 1UL << 63 : 0);
            var plus = (ulong)random.NextInt64();
            Ruled(native, name, 9, a, BigInteger.Zero, room, a * word + plus, what + $", a * {word} + {plus}", by: word, plus: plus);
            if (word != 0) {
                var qn = Math.Max(0, Words(a) + random.Next(-1, 2));
                var rest = Call(native, name, 10, a, BigInteger.Zero, qn, 0, word, out var q, out _);
                if (qn < Words(a)) {
                    Assert.True(rest == -1, $"{what}: divide_word took a room of {qn}");
                } else {
                    Assert.True(Number(q) == a / word && (ulong)rest == (ulong)(a % word) % (1UL << 63), $"{what}: divide_word by {word}");
                }
            }
            Decimals(native, name, a, random, what);
            asked += 12;
        }
        Console.WriteLine($"std/big-integers: seed {seed}; {asked} answers agree with BigInteger, and the divisor is added back where it must be");
        // How long the two operations that cost most take, beside BigInteger of .NET on the same numbers. The law runs alone for this.
        var bytes = new byte[Bits / 8];
        BigInteger Wide(int times) {
            var n = BigInteger.One;
            for (var k = 0; k < times; k++) {
                random.NextBytes(bytes);
                bytes[^1] |= 0x80;
                n = k == 0 ? new BigInteger(bytes, isUnsigned: true) : (n << Bits) + new BigInteger(bytes, isUnsigned: true);
            }
            return n;
        }
        var (x, y, twice) = (Wide(1), Wide(1), Wide(2));
        var product = (Puck: Nanoseconds(native, name, 2, x, y, 2 * Bits / 64, 0), Net: Nanoseconds(() => _ = x * y));
        var division = (Puck: Nanoseconds(native, name, 3, twice, y, Bits / 64 + 1, 2 * Bits / 64 + 1), Net: Nanoseconds(() => _ = BigInteger.DivRem(twice, y, out _)));
        Console.WriteLine($"std/big-integers: of {Bits} bits, a product takes {product.Puck:F0} ns in Puck and {product.Net:F0} ns in .NET; {2 * Bits} bits divided by {Bits} take {division.Puck:F0} ns and {division.Net:F0} ns");
    }

    /// <summary>The bits of the numbers that are timed.</summary>
    const int Bits = 4096;
    /// <summary>The calls of one round of timing, and the rounds of which the best counts.</summary>
    const int Calls = 2000, Rounds = 9;

    /// <summary>The least time of one run of <paramref name="work"/>, in nanoseconds, over rounds of many runs.</summary>
    static double Nanoseconds(Action work) {
        var best = double.MaxValue;
        for (var round = 0; round < Rounds; round++) {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (var k = 0; k < Calls; k++) work();
            best = Math.Min(best, clock.Elapsed.TotalNanoseconds / Calls);
        }
        return best;
    }

    /// <summary>The least time of operation <paramref name="op"/> in Puck on one table that is laid once, in nanoseconds.</summary>
    static double Nanoseconds(Native native, string name, int op, BigInteger a, BigInteger b, int on, int pn) {
        ulong[] Of(BigInteger n) => Enumerable.Range(0, Words(n)).Select(i => (ulong)((n >> (64 * i)) & ulong.MaxValue)).ToArray();
        var (aw, bw) = (Of(a), Of(b));
        var all = (byte*)NativeMemory.AllocZeroed((nuint)(80 + 8 * (aw.Length + bw.Length + on + pn) + 64));
        try {
            byte* pa = all + 80, pb = pa + 8 * aw.Length, po = pb + 8 * bw.Length, pp = po + 8 * on;
            for (var i = 0; i < aw.Length; i++) ((ulong*)pa)[i] = aw[i];
            for (var i = 0; i < bw.Length; i++) ((ulong*)pb)[i] = bw[i];
            (*(int*)all, *(int*)(all + 4), *(int*)(all + 8), *(int*)(all + 12), *(int*)(all + 16)) = (op, aw.Length, bw.Length, on, pn);
            (*(nint*)(all + 32), *(nint*)(all + 40), *(nint*)(all + 48), *(nint*)(all + 56)) = ((nint)pa, (nint)pb, (nint)po, (nint)pp);
            Assert.True(native.Call(name, (long)all) == 1, $"operation {op} on numbers of {Bits} bits does not fit the room that the timing gives it");
            var table = (long)all;
            return Nanoseconds(() => native.Call(name, table));
        } finally {
            NativeMemory.Free(all);
        }
    }

    static int Words(BigInteger n) => n.IsZero ? 0 : (int)((n.GetBitLength() + 63) / 64);
    static int Size(BigInteger a, BigInteger b) => Math.Max(Words(a), Words(b));
    static BigInteger Words(ulong[] words) => words.Select((w, i) => (BigInteger)w << (64 * i)).Aggregate(BigInteger.Zero, (s, x) => s + x);
    static BigInteger Number(ulong[] words) => Words(words);

    /// <summary>A number of up to ten words, each 0, 1, 2⁶³ or a neighbour, all ones or drawn.</summary>
    static BigInteger Drawn(Random random) {
        var n = random.Next(0, 11);
        var words = new ulong[n];
        for (var i = 0; i < n; i++) {
            words[i] = random.Next(8) switch {
                0 => 0, 1 => 1, 2 => ulong.MaxValue, 3 => 1UL << 63, 4 => (1UL << 63) - 1, 5 => (1UL << 63) + 1,
                _ => (ulong)random.NextInt64() ^ (random.Next(2) == 0 ? 1UL << 63 : 0),
            };
        }
        return Words(words);
    }

    /// <summary>The answer of an operation that writes one number: its words in a room of <paramref name="room"/>, and whether it fitted.</summary>
    static void Ruled(Native native, string name, int op, BigInteger a, BigInteger b, int room, BigInteger right, string what, bool? fits = null, ulong by = 0, ulong plus = 0) {
        var modulus = BigInteger.One << (64 * room);
        var wrapped = (right % modulus + modulus) % modulus;
        var should = (fits ?? true) && right >= 0 && right < modulus;
        var got = Call(native, name, op, a, b, room, 0, by, out var words, out _, plus);
        Assert.True(got == (should ? 1 : 0), $"{what}: says {(got == 1 ? "it fits" : "it does not fit")}");
        Assert.True(Number(words) == wrapped, $"{what}: gives {Number(words)}, not {wrapped}");
    }

    static void Divided(Native native, string name, BigInteger n, BigInteger d, int qn, int rn, string what) {
        qn = Math.Max(qn, 0);
        rn = Math.Max(rn, 0);
        var (un, dn) = (Words(n), Words(d));
        var should = dn > 0 && rn >= un + 1 && (un < dn || qn >= un - dn + 1);
        var got = Call(native, name, 3, n, d, qn, rn, 0, out var q, out var r);
        Assert.True(got == (should ? 1 : 0), $"{what}: divide with {qn} and {rn} words {(got == 1 ? "went on" : "refused")}");
        if (should) Assert.True(Number(q) == n / d && Number(r) == n % d, $"{what}: {n} / {d} gives {Number(q)} and {Number(r)}");
    }

    static void Decimals(Native native, string name, BigInteger a, Random random, string what) {
        var text = a.ToString();
        var room = Math.Max(0, text.Length + random.Next(-1, 2));
        var work = Math.Max(0, Words(a) + random.Next(-1, 1));
        var count = Call(native, name, 7, a, BigInteger.Zero, Math.Max(work, 0), Math.Max(room, 0), 0, out _, out _, bytes: out var written);
        if (room < text.Length || work < Words(a)) {
            Assert.True(count == -1, $"{what}: wrote {count} digits in {room} bytes and {work} words");
        } else {
            Assert.True(count == text.Length && Encoding.ASCII.GetString(written, 0, (int)count) == text, $"{what}: wrote {Encoding.ASCII.GetString(written, 0, (int)Math.Max(count, 0))}");
        }
        var odd = random.Next(6) switch { 0 => "", 1 => text + "x", 2 => "-" + text, _ => text };
        var into = Math.Max(0, Words(a) + random.Next(-1, 2));
        var read = Call(native, name, 8, BigInteger.Zero, BigInteger.Zero, into, 0, 0, out var words, out _, text: Encoding.ASCII.GetBytes(odd));
        var fits = odd == text && Words(a) <= into;
        Assert.True(read == (fits ? 1 : 0), $"{what}: read_decimal of `{odd}` in {into} words says {read}");
        if (fits) Assert.True(Number(words) == a, $"{what}: read_decimal gives {Number(words)}");
    }

    static long Call(Native native, string name, int op, BigInteger a, BigInteger b, int on, int pn, ulong by, out ulong[] out1, out ulong[] out2, ulong plus = 0, byte[]? text = null) =>
        Call(native, name, op, a, b, on, pn, by, out out1, out out2, out _, plus, text);

    static long Call(Native native, string name, int op, BigInteger a, BigInteger b, int on, int pn, ulong by, out ulong[] out1, out ulong[] out2, out byte[] bytes, ulong plus = 0, byte[]? text = null) {
        var held = new List<nint>();
        nint Room(int size) {
            var p = (nint)NativeMemory.AllocZeroed((nuint)Math.Max(size, 8));
            held.Add(p);
            return p;
        }
        ulong[] Of(BigInteger n) => Enumerable.Range(0, Words(n)).Select(i => (ulong)((n >> (64 * i)) & ulong.MaxValue)).ToArray();
        try {
            var (aw, bw) = (Of(a), Of(b));
            // Now and then a number has zero words above its top.
            var t = Room(80);
            var (pa, pb, po, pp) = (Room(text?.Length ?? aw.Length * 8 + 16), Room(bw.Length * 8 + 16), Room(on * 8), Room(op == 7 ? pn : pn * 8));
            if (text is not null) Marshal.Copy(text, 0, pa, text.Length); else for (var i = 0; i < aw.Length; i++) Marshal.WriteInt64(pa, i * 8, (long)aw[i]);
            for (var i = 0; i < bw.Length; i++) Marshal.WriteInt64(pb, i * 8, (long)bw[i]);
            // Rooms begin full of ones: what an operation leaves there is its answer.
            for (var i = 0; i < on; i++) Marshal.WriteInt64(po, i * 8, -1);
            if (op != 7) for (var i = 0; i < pn; i++) Marshal.WriteInt64(pp, i * 8, -1);
            Marshal.WriteInt32(t, 0, op);
            Marshal.WriteInt32(t, 4, text?.Length ?? aw.Length + (int)(a.IsZero ? 0 : (uint)a.GetBitLength() % 2));
            Marshal.WriteInt32(t, 8, bw.Length);
            Marshal.WriteInt32(t, 12, on);
            Marshal.WriteInt32(t, 16, pn);
            Marshal.WriteInt64(t, 24, (long)by);
            Marshal.WriteIntPtr(t, 32, pa);
            Marshal.WriteIntPtr(t, 40, pb);
            Marshal.WriteIntPtr(t, 48, po);
            Marshal.WriteIntPtr(t, 56, pp);
            Marshal.WriteInt64(t, 64, (long)plus);
            var got = native.Call(name, t);
            out1 = Enumerable.Range(0, on).Select(i => (ulong)Marshal.ReadInt64(po, i * 8)).ToArray();
            out2 = op == 7 ? [] : Enumerable.Range(0, pn).Select(i => (ulong)Marshal.ReadInt64(pp, i * 8)).ToArray();
            bytes = new byte[op == 7 ? pn : 0];
            if (op == 7) Marshal.Copy(pp, bytes, 0, pn);
            return got;
        } finally {
            foreach (var p in held) NativeMemory.Free((void*)p);
        }
    }
}
