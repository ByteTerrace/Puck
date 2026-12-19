// What the page's figures come from. To run it: copy it into bootstrap/Laws of ea79deaba2, add new("vec/times", VecTimes.Run, Alone: true) to Runner.All,
// build, and run vec/times with DOTNET_TieredCompilation=0. Each 32-byte form is held to the plain one's answer, or the reference's, before it is timed;
// the copy and the two comparisons of bytes are only timed.
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

static unsafe class VecTimes {
    const string Text = """
        module Times
        import Xxh3
        import Bytes
        export fn pages(p: ptr, out: ptr, turns: u64) { for n in 0..turns bound 1000000 { Xxh3.hash(p, 4096, out) } }
        export fn copies(to: ptr, from: ptr, count: u64, turns: u64) { for n in 0..turns bound 1000000 { Bytes.copy_wide(to, from, count) } }
        export fn narrow(to: ptr, from: ptr, count: u64, turns: u64) { for n in 0..turns bound 1000000 { Bytes.copy(to, from, count) } }
        export fn equals(a: ptr, b: ptr, count: u64, turns: u64) -> u64 {
          var all: u64 = 0
          for n in 0..turns bound 1000000 { if Bytes.equal(a, b, count) { all = wrap(all + 1) } }
          return all
        }
        export fn blanks(a: ptr, count: u64, turns: u64) -> u64 {
          var all: u64 = 0
          for n in 0..turns bound 1000000 { if Bytes.blank(a, count) { all = wrap(all + 1) } }
          return all
        }
        export fn unhexes(to: ptr, text: ptr, turns: u64) -> u64 {
          var all: u64 = 0
          for n in 0..turns bound 1000000 { if Bytes.unhex(to, text, 32) { all = wrap(all + 1) } }
          return all
        }
        // Drawstring's chords: pairs of fixed64 at p, raw.
        fn crosses(ax: fixed64, ay: fixed64, bx: fixed64, by: fixed64, qx: fixed64, qy: fixed64) -> bool {
          if (ay > qy) == (by > qy) { return false }
          let ex = bx - ax
          let ey = by - ay
          let side = ex * (qy - ay) - ey * (qx - ax)
          return if ey > 0 then side > 0 else side < 0
        }
        export fn chords(p: ptr, q: ptr, count: u64, turns: u64) -> u64 {
          var all: u64 = 0
          for n in 0..turns bound 1000000 {
            let at = q + (n & 31) * 16
            let qx = load(fixed64, at)
            let qy = load(fixed64, at + 8)
            var odd: u64 = 0
            for i in 0..count bound 4096 {
              let a = p + u64(i) * 16
              if crosses(load(fixed64, a), load(fixed64, a + 8), load(fixed64, a + 16), load(fixed64, a + 24), qx, qy) { odd = odd ^ 1 }
            }
            all = wrap(all + odd)
          }
          return all
        }
        export fn ripples(now: ptr, was: ptr, turns: u64) {
          for n in 0..turns bound 1000000 {
            for y in 1..39 {
              for x in 1..63 {
                let i = u64(y) * 64 + u64(x)
                let across = u32(load(u8, was + (i - 1))) + u32(load(u8, was + (i + 1)))
                let along = u32(load(u8, was + (i - 64))) + u32(load(u8, was + (i + 64)))
                let mean = (across + along + 4 * u32(load(u8, was + i))) / 8
                store(u8, now + i, u8(sat(mean - 1)))
              }
            }
          }
        }
        export fn blades(grass: ptr, bend: u32, turns: u64) {
          for n in 0..turns bound 1000000 {
            for col in 0..256 {
              let depth = abs(i32(wrap(u32(col) + bend) & 63) - 32)
              let at = grass + u64(col)
              store(u8, at, min(u8(255 - depth * 7), sat(load(u8, at) + 160)))
            }
          }
        }
        """;

    static double Time(Action<long> run, long turns) {
        run(turns / 10 + 1);
        var all = new double[61];
        for (var i = 0; i < all.Length; i++) {
            var from = Stopwatch.GetTimestamp();
            run(turns);
            all[i] = (Stopwatch.GetTimestamp() - from) * 1e9 / Stopwatch.Frequency / turns;
        }
        Array.Sort(all);
        last = (all[6], all[54]);
        return all[30];
    }
    static (double, double) last;
    static void Say(string what, Action<long> run, long turns) { var t = Time(run, turns); Console.WriteLine($"time: {what}: {t:G4} ns ({last.Item1:G4} to {last.Item2:G4})"); }

    const MethodImplOptions Full = MethodImplOptions.AggressiveOptimization;

    static Vector256<ulong> Cross(Vector256<ulong> sum, byte* d, byte* k) {
        var data = Avx.LoadVector256((ulong*)d);
        var m = Avx2.Xor(data, Avx.LoadVector256((ulong*)k));
        return Avx2.Add(Avx2.Add(sum, Avx2.Shuffle(data.AsUInt32(), 0x4e).AsUInt64()), Avx2.Multiply(m.AsUInt32(), Avx2.ShiftRightLogical(m, 32).AsUInt32()));
    }
    static Vector256<ulong> Scramble(Vector256<ulong> s, byte* k) {
        var x = Avx2.Xor(Avx2.Xor(s, Avx2.ShiftRightLogical(s, 47)), Avx.LoadVector256((ulong*)k));
        var p = Vector256.Create(0x9E3779B1UL);
        return Avx2.Add(Avx2.Multiply(x.AsUInt32(), p.AsUInt32()), Avx2.ShiftLeftLogical(Avx2.Multiply(Avx2.ShiftRightLogical(x, 32).AsUInt32(), p.AsUInt32()), 32));
    }
    [MethodImpl(Full)]
    static void Page(byte* p, byte* secret, ulong* start, ulong* o, long turns) {
        for (var t = 0L; t < turns; t++) {
            var (a, b) = (Avx.LoadVector256(start), Avx.LoadVector256(start + 4));
            for (var n = 0; n < 63; n++) {
                var k = secret + ((n & 15) * 8);
                a = Cross(a, p + (n * 64), k);
                b = Cross(b, p + (n * 64) + 32, k + 32);
                if ((n & 15) == 15) { a = Scramble(a, secret + 128); b = Scramble(b, secret + 160); }
            }
            a = Cross(a, p + 4032, secret + 121);
            b = Cross(b, p + 4064, secret + 153);
            Avx.Store(o, a); Avx.Store(o + 4, b);
        }
    }
    /// <summary>XXH3's end: what the eight lanes give for 4,096 bytes.</summary>
    static string Ended(ulong* lanes, byte* secret) {
        ulong Half(ulong sum, byte* k) => unchecked(Sum(lanes, sum, k));
        static ulong Sum(ulong* lanes, ulong sum, byte* k) {
            unchecked {
            for (var i = 0; i < 4; i++) {
                var p = (UInt128)(lanes[2 * i] ^ ((ulong*)k)[2 * i]) * (lanes[(2 * i) + 1] ^ ((ulong*)k)[(2 * i) + 1]);
                sum += (ulong)p ^ (ulong)(p >> 64);
            }
            sum = (sum ^ (sum >> 37)) * 0x165667919e3779f9;
            return sum ^ (sum >> 32);
            }
        }
        return unchecked($"{Half(~(4096 * 0xc2b2ae3d27d4eb4fUL), secret + 117):x16}{Half(4096 * 0x9e3779b185ebca87UL, secret + 11):x16}");
    }
    // Both factors within 32,767, so one signed multiply; the rounded arithmetic shift by a bias.
    static Vector256<long> Product(Vector256<long> a, Vector256<long> b) {
        var p = Avx2.Multiply(a.AsInt32(), b.AsInt32());
        var odd = Avx2.And(Avx2.ShiftRightLogical(p, 16), Vector256.Create(1L));
        var q = Avx2.Add(Avx2.Add(p, Vector256.Create(long.MinValue + 32767)), odd);
        return Avx2.Subtract(Avx2.ShiftRightLogical(q, 16), Vector256.Create(1L << 47));
    }
    [MethodImpl(Full)]
    static long Chords(long* p, long* q, int count, long turns) {
        var all = 0L;
        for (var t = 0L; t < turns; t++) {
            var (qx, qy) = (Vector256.Create(q[(t & 31) * 2]), Vector256.Create(q[((t & 31) * 2) + 1]));
            uint bits = 0; var i = 0; var odd = 0;
            for (; i + 4 <= count; i += 4) {
                var (u, v) = (Avx.LoadVector256(p + (i * 2)), Avx.LoadVector256(p + (i * 2) + 4));
                var (w, z) = (Avx.LoadVector256(p + (i * 2) + 2), Avx.LoadVector256(p + (i * 2) + 6));
                var (ax, ay) = (Avx2.UnpackLow(u, v), Avx2.UnpackHigh(u, v));
                var (bx, by) = (Avx2.UnpackLow(w, z), Avx2.UnpackHigh(w, z));
                var (ex, ey) = (Avx2.Subtract(bx, ax), Avx2.Subtract(by, ay));
                var side = Avx2.Subtract(Product(ex, Avx2.Subtract(qy, ay)), Product(ey, Avx2.Subtract(qx, ax)));
                var zero = Vector256<long>.Zero;
                uint Bits(Vector256<long> v) => (uint)Avx.MoveMask(v.AsDouble());
                var up = Bits(Avx2.CompareGreaterThan(by, ay));
                bits ^= (Bits(Avx2.CompareGreaterThan(ay, qy)) ^ Bits(Avx2.CompareGreaterThan(by, qy))) & ((Bits(Avx2.CompareGreaterThan(side, zero)) & up) | (Bits(Avx2.CompareGreaterThan(zero, side)) & ~up));
            }
            odd = BitOperations.PopCount(bits) & 1;
            for (; i < count; i++) {
                long ax = p[i * 2], ay = p[(i * 2) + 1], bx = p[(i * 2) + 2], by = p[(i * 2) + 3], x = q[(t & 31) * 2], y = q[((t & 31) * 2) + 1];
                if ((ay > y) != (by > y)) {
                    static long R(long n) => (n + 32767 + ((n >> 16) & 1)) >> 16;
                    var side = R((bx - ax) * (y - ay)) - R((by - ay) * (x - ax));
                    odd ^= (by - ay > 0 ? side > 0 : side < 0) ? 1 : 0;
                }
            }
            all += odd;
        }
        return all;
    }
    [MethodImpl(Full)]
    static void Ripples(byte* now, byte* was, long turns) {
        for (var t = 0L; t < turns; t++) {
            for (var y = 1; y < 39; y++) {
                for (var x = 1; x < 63;) {
                    x = Math.Min(x, 63 - 16);       // the last group lies over the one before: the same answers again
                    var i = (y * 64) + x;
                    var sum = Avx2.Add(Avx2.Add(W(was + i - 1), W(was + i + 1)), Avx2.Add(W(was + i - 64), W(was + i + 64)));
                    var r = Avx2.SubtractSaturate(Avx2.ShiftRightLogical(Avx2.Add(sum, Avx2.ShiftLeftLogical(W(was + i), 2)), 3), Vector256.Create((ushort)1));
                    Sse2.Store(now + i, Sse2.PackUnsignedSaturate(r.GetLower().AsInt16(), Avx2.ExtractVector128(r, 1).AsInt16()));
                    x += 16;
                }
            }
        }
    }
    static Vector256<ushort> W(byte* p) => Avx2.ConvertToVector256Int16(p).AsUInt16();
    [MethodImpl(Full)]
    static void Blades(byte* grass, uint bend, long turns) {
        var first = Vector256.Create((byte)0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31);
        for (var t = 0L; t < turns; t++) {
            for (var c = 0; c < 256; c += 32) {
                var at = Avx2.And(Avx2.Add(first, Vector256.Create((byte)(c + bend))), Vector256.Create((byte)63));
                var h = Vector256.Create((byte)32);
                var depth = Avx2.Subtract(Avx2.Max(at, h), Avx2.Min(at, h));
                var eight = Avx2.And(Avx2.ShiftLeftLogical(depth.AsUInt16(), 3).AsByte(), Vector256.Create((byte)0xF8));      // 32 * 8 is 0 in a byte, and less 32 it is 224 again
                var most = Avx2.Subtract(Vector256.Create((byte)255), Avx2.Subtract(eight, depth));
                Avx.Store(grass + c, Avx2.Min(most, Avx2.AddSaturate(Avx.LoadVector256(grass + c), Vector256.Create((byte)160))));
            }
        }
    }
    static readonly ulong[] Rows = [.. Enumerable.Range(0, 256).Select(m => Enumerable.Range(0, 8).OrderBy(i => (m >> i & 1) == 0).Select((i, n) => (ulong)i << (8 * n)).Aggregate((a, b) => a | b))];
    static readonly byte[] Rows16 = [.. Enumerable.Range(0, 16).SelectMany(m => Enumerable.Range(0, 4).OrderBy(i => (m >> i & 1) == 0).SelectMany(i => Enumerable.Range(0, 4).Select(b => (byte)((4 * i) + b))))];
    [MethodImpl(Full)]
    static long Filter(uint* to, long room, uint* from, long count, uint limit, int how, ulong* rows, byte* rows16) {
        long n = 0, i = 0;
        var least = Vector256.Create(limit);
        if (how == 16) {
            for (; i + 4 <= count && n + 4 <= room; i += 4) {
                var v = Sse2.LoadVector128(from + i);
                var m = (uint)Sse.MoveMask(Sse2.CompareEqual(Sse41.Max(v, least.GetLower()), v).AsSingle()) ^ 15;
                Sse2.Store(to + n, Ssse3.Shuffle(v.AsByte(), Sse2.LoadVector128(rows16 + (m * 16))).AsUInt32());
                n += BitOperations.PopCount(m);
            }
        } else {
            for (; i + 8 <= count && (how == 1 || n + 8 <= room); i += 8) {
                var v = Avx.LoadVector256(from + i);
                var m = (uint)Avx.MoveMask(Avx2.CompareEqual(Avx2.Max(v, least), v).AsSingle()) ^ 255;
                var k = BitOperations.PopCount(m);
                var p = Avx2.PermuteVar8x32(v, Avx2.ConvertToVector256Int32(Sse2.LoadScalarVector128(rows + m).AsByte()).AsUInt32());
                if (how == 1) {             // as it was drawn: room asked for, and not one place more written
                    if (k > room - n) { break; }
                    Avx2.MaskStore(to + n, Avx2.CompareGreaterThan(Vector256.Create(k), Vector256.Create(0, 1, 2, 3, 4, 5, 6, 7)).AsUInt32(), p);
                } else {
                    Avx.Store(to + n, p);
                }
                n += k;
            }
        }
        for (; i < count; i++) {
            if (from[i] < limit) {
                if (n == room) { return -1; }
                to[n++] = from[i];
            }
        }
        return n;
    }
    [MethodImpl(Full)]
    static long Same(byte* a, byte* b, long turns) {
        var all = 0L;
        for (var t = 0L; t < turns; t++) { var at = (t & 63) * 32; all += Avx2.MoveMask(Avx2.CompareEqual(Avx.LoadVector256(a + at), Avx.LoadVector256(b + at))) == -1 ? 1 : 0; }
        return all;
    }
    [MethodImpl(Full)]
    static void Copy(byte* to, byte* from, long count, long turns) {
        for (var t = 0L; t < turns; t++) { for (var i = 0L; i < count; i += 32) { Avx.Store(to + i, Avx.LoadVector256(from + i)); } }
    }
    [MethodImpl(Full)]
    static long Blank(byte* a, long count, long turns) {
        var all = 0L;
        for (var t = 0L; t < turns; t++) {
            var good = 1;
            for (var i = 0L; i < count; i += 32) { if (Avx2.MoveMask(Avx2.CompareEqual(Avx.LoadVector256(a + i), Vector256<byte>.Zero)) != -1) { good = 0; break; } }
            all += good;
        }
        return all;
    }

    public static void Run() {
        var sources = Directory.GetFiles(Path.Combine(Paths.Root, "src", "std"), "*.puck").Select(f => new Source(Path.GetFileName(f), File.ReadAllText(f))).Append(new Source("times.puck", Text));
        var made = new Session().Compile([.. sources], true);
        foreach (var d in made.Diagnostics) { Console.WriteLine(d); }
        using var native = Native.Enter([.. new[] { "Times", "Xxh3", "Bytes" }.Select(n => made.Modules[n].Pir!)], ["pages", "copies", "narrow", "equals", "blanks", "unhexes", "chords", "ripples", "blades"]);
        var rng = new Random(5);
        var m = (byte*)NativeMemory.AlignedAlloc(1 << 20, 64);
        rng.NextBytes(new Span<byte>(m, 1 << 20));
        byte* a = m, b = m + 131072, c = m + 262144, d2 = m + 393216;
        // ---- XXH3
        var secret = Xxh3Secret();
        var start = stackalloc ulong[8] { 0xc2b2ae3d, 0x9e3779b185ebca87, 0xc2b2ae3d27d4eb4f, 0x165667b19e3779f9, 0x85ebca77c2b2ae63, 0x85ebca77, 0x27d4eb2f165667c5, 0x9e3779b1 };
        var o = (ulong*)c;
        fixed (byte* s = secret) {
            var sp = s; var st = start;
            Page(a, sp, st, o, 1);
            Assert.Equal(Xxh3.Of(new Span<byte>(a, 4096)).ToString(), Ended(o, sp), "the page's digest");
            Say("a page's XXH3, Puck's today, whole", n => native.Call("pages", (long)a, (long)c, n), 2000);
            Say("a page's lanes, 32 bytes", n => Page(a, sp, st, (ulong*)c, n), 2000);
        }
        // ---- bytes
        new Span<byte>(a, 4096).CopyTo(new Span<byte>(b, 4096));
        Say("32 bytes equal, Puck's today", n => native.Call("equals", (long)a, (long)b, 32L, n), 20000);
        Say("32 bytes equal, 32 bytes", n => Same(a, b, n), 200000);
        Say("32 bytes copied, Puck's copy", n => native.Call("narrow", (long)c, (long)a, 32L, n), 20000);
        Say("60 KiB copied, Puck's copy_wide", n => native.Call("copies", (long)c, (long)a, 61440L, n), 200);
        Say("60 KiB copied, 32 bytes", n => Copy(c, a, 61440, n), 200);
        new Span<byte>(d2, 4096).Clear();
        Say("4 KiB blank, Puck's today", n => native.Call("blanks", (long)d2, 4096L, n), 200);
        Say("4 KiB blank, 32 bytes", n => Blank(d2, 4096, n), 2000);
        "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"u8.CopyTo(new Span<byte>(d2 + 8192, 64));
        Say("a digest from hex, Puck's today", n => native.Call("unhexes", (long)c, (long)(d2 + 8192), n), 2000);
        // ---- the second world
        long* rope = (long*)(m + 524288), fish = (long*)(m + 532480);
        double px = 0, py = 0;
        for (var i = 0; i < 128; i++) {
            (px, py) = (Math.Clamp(px + (rng.NextDouble() * 1.2) - 0.6, -31, 31), Math.Clamp(py + (rng.NextDouble() * 1.2) - 0.6, -17, 18));
            (rope[i * 2], rope[(i * 2) + 1]) = ((long)Math.Round(px * 256) * 256, (long)Math.Round(py * 256) * 256);
        }
        for (var i = 0; i < 32; i++) { (fish[i * 2], fish[(i * 2) + 1]) = ((long)rng.Next(-1200, 1200) * 256, (long)rng.Next(-1200, 1200) * 256); }
        var want = native.Call("chords", (long)rope, (long)fish, 127L, 32L);
        Assert.Equal(want, Chords(rope, fish, 127, 32), "the same fish are inside");
        for (var i = 0; i < 64; i++) { fish[i] = (long)rng.Next(-4000, 4000) * 37; }
        Assert.Equal(native.Call("chords", (long)rope, (long)fish, 127L, 32L), Chords(rope, fish, 127, 32), "the same fish are inside, off the grid");
        Console.WriteLine($"inside {want} of 32");
        Say("127 chords against a fish, Puck's today", n => native.Call("chords", (long)rope, (long)fish, 127L, n), 320);
        Say("127 chords against a fish, 32 bytes", n => Chords(rope, fish, 127, n), 3200);
        new Span<byte>(b, 2560).Clear(); new Span<byte>(c, 2560).Clear();
        native.Call("ripples", (long)b, (long)a, 1L); Ripples(c, a, 1);
        Assert.True(new Span<byte>(b, 2560).SequenceEqual(new Span<byte>(c, 2560)), "the same ripples");
        Say("the ripples' 2,356 cells, Puck's today", n => native.Call("ripples", (long)b, (long)a, n), 50);
        Say("the ripples' 2,356 cells, 32 bytes", n => Ripples(c, a, n), 500);
        for (var bend = 0u; bend < 33; bend++) {
            rng.NextBytes(new Span<byte>(b, 256)); new Span<byte>(b, 256).CopyTo(new Span<byte>(c, 256));
            native.Call("blades", (long)b, (long)bend, 1L); Blades(c, bend, 1);
            Assert.True(new Span<byte>(b, 256).SequenceEqual(new Span<byte>(c, 256)), $"the same grass at {bend}");
        }
        Say("a row of 256 blades, Puck's today", n => native.Call("blades", (long)b, 7L, n), 500);
        Say("a row of 256 blades, 32 bytes", n => Blades(b, 7, n), 5000);
        // ---- the filter
        uint* numbers = (uint*)a, kept = (uint*)c;
        fixed (ulong* rows = Rows) fixed (byte* rows16 = Rows16) {
            var r = rows; var r16 = rows16;
            var plain = new Span<uint>(numbers, 4096).ToArray().Where(v => v < 0x80000000).ToArray();
            foreach (var (what, how) in new[] { ("exact, masked store, as drawn", 1), ("whole groups of 32 bytes", 32), ("whole groups of 16 bytes", 16) }) {
                Assert.Equal((long)plain.Length, Filter(kept, 4096, numbers, 4096, 0x80000000, how, r, r16), what);
                Assert.True(plain.AsSpan().SequenceEqual(new Span<uint>(kept, plain.Length)), what);
                Assert.Equal((long)plain.Length, Filter(kept, plain.Length, numbers, 4096, 0x80000000, how, r, r16), what + ", with just the room");
                Say($"4,096 numbers below a limit, {what}", n => { for (var t = 0L; t < n; t++) { Filter(kept, 4096, numbers, 4096, 0x80000000, how, r, r16); } }, 50);
                Say($"  with just the room", n => { for (var t = 0L; t < n; t++) { Filter(kept, plain.Length, numbers, 4096, 0x80000000, how, r, r16); } }, 50);
            }
        }
        NativeMemory.AlignedFree(m);
    }
    static byte[] Xxh3Secret() {
        var text = File.ReadAllText(Path.Combine(Paths.Root, "src", "std", "xxh3.puck"));
        return [.. System.Text.RegularExpressions.Regex.Matches(text[..text.IndexOf("// PRIME32_3", StringComparison.Ordinal)], "0x([0-9a-f]{2})\\b").Select(x => Convert.ToByte(x.Groups[1].Value, 16))];
    }
}
