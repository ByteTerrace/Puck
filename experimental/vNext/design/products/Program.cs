// Fixed-point products and unit directions over several lanes, against the code that Puck makes for one at a time (README.md).
// From experimental/vNext: dotnet run --project design/products -c Release [-- <seconds per kernel, default 1>]
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using Puck.Compiler;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

unsafe {
    const int Count = 1024;
    const string Text = """
        module Products
        export fn small(a: [fixed64 in -32767..=32767; 1024], b: [fixed64 in -32767..=32767; 1024], to: &[fixed64; 1024]) { for i in 0..1024 { to[i] = a[i] * b[i] } }
        export fn wide(a: [fixed64 in -1073741824..=1073741824; 1024], b: [fixed64 in -65536..=65536; 1024], to: &[fixed64; 1024]) { for i in 0..1024 { to[i] = a[i] * b[i] } }
        """;
    var home = Programs.Home(AppContext.BaseDirectory)!;
    // `divided` is private, so its text is compiled under another module's name.
    var flocks = File.ReadAllText(Path.Combine(home, "src", "std", "flocks.puck"));
    var from = flocks.IndexOf("// Rounds `n / d` to the nearest", StringComparison.Ordinal);
    var divided = flocks[from..flocks.IndexOf("// Shifts a raw lane left by", StringComparison.Ordinal)];
    const string Over = """
        export fn units(x: [i64 in -(1 << 46)..=1 << 46; 1024], y: [i64 in -(1 << 46)..=1 << 46; 1024], z: [i64 in -(1 << 46)..=1 << 46; 1024], to: &[fixed64x3; 1024]) {
          for i in 0..1024 { to[i] = divided(x = x[i], y = y[i], z = z[i]) }
        }
        """;
    var c = new Session().Compile([new Source("products.puck", Text), new Source("units.puck", $"module Units\n{divided}\n{Over}")], false);
    if (!c.Succeeded) throw new InvalidOperationException(string.Join('\n', c.Diagnostics));
    var (small, wide, units) = (Load("Products", "small"), Load("Products", "wide"), Load("Units", "units"));
    var ifma = Tier.UpperRuns ? Place(Ifma()) : 0;

    var (random, again) = (new Random(7), 0L);
    long* A = Room(1), B = Room(1), Right = Room(3), Got = Room(3), X = Room(1), Y = Room(1), Z = Room(1);
    // One raw value of at most `most` either way: any size, and often a tie or an end.
    long Raw(long most) => random.Next(8) switch {
        0 => most - random.Next(3), 1 => -most + random.Next(3), 2 => random.Next(-3, 4), 3 => (long)random.Next(-4, 5) << 15,
        _ => random.NextInt64(-most, most + 1) >> random.Next(31),
    };
    void Fill(long a, long b) {
        for (var i = 0; i < Count; i++) (A[i], B[i]) = (Raw(a), Raw(b));
    }
    // As `direction` gives them: the greatest lane has its leading bit at 45.
    void Directions(bool ties) {
        for (var i = 0; i < Count; i++) {
            if (ties && i % 4 == 0 && Near() is var (a, b, e)) {
                (X[i], Y[i], Z[i]) = (a, b, e);
                continue;
            }
            long[] v = [Raw(1L << 46), Raw(1L << 46), Raw(1L << 46)];
            var top = random.Next(3);
            v[top] = (1L << 45) + random.NextInt64(1L << 45);
            if (random.Next(4) == 0) v[(top + 1) % 3] = v[top];
            if (random.Next(4) == 0) v[(top + 2) % 3] = 0;
            if (random.Next(2) == 0) v[top] = -v[top];
            (X[i], Y[i], Z[i]) = (v[0], v[1], v[2]);
        }
    }

    // A direction whose first lane lies beside a tie: x * 2^17 / sqrt(S) is an odd number T, but for a change of S that moves the lane by 2^-50 to 2^-27.
    // Two squares come within 2^24 of any S, which is much finer than that.
    (long, long, long)? Near() {
        var x = (1L << 45) + random.NextInt64(1L << 45);
        BigInteger odd = 2 * random.Next(40_000, 65_535) + 1;
        var rest = (BigInteger)x * x * (BigInteger.One << 34) / (odd * odd) - (BigInteger)x * x + (new BigInteger(random.Next(-1000, 1000)) << random.Next(18, 41));
        if (rest < 0) return null;
        var y = Root(rest);
        var z = Root(rest - y * y);
        return y > 1L << 46 ? null : (random.Next(2) == 0 ? x : -x, (long)y, (long)z);
    }

    var kernels = new (string Name, bool Runs, int Lanes, Action<bool> Fill, Action Puck, Action Run)[] {
        ("raws of 32 bits, AVX2, 4 lanes", true, 1, _ => Fill(32767L << 16, 32767L << 16), () => Three(small), Small4),
        ("products of 63 bits, AVX-512 DQ, 8 lanes", Avx512DQ.IsSupported, 1, _ => Fill(32767L << 16, 32767L << 16), () => Three(small), Small8),
        ("raws of 51 bits, IFMA, 8 lanes", ifma != 0, 1, _ => Fill(1L << 46, 1L << 32), () => Three(wide), () => ((delegate* unmanaged<long*, long*, long*, long, void>)ifma)(A, B, Got, Count)),
        ("Flocks.divided by doubles, one at a time", true, 3, Directions, () => Four(units), Units1),
        ("Flocks.divided by doubles, AVX2, 4 lanes", true, 3, Directions, () => Four(units), Units4),
        ("Flocks.divided by doubles, AVX-512, 8 lanes", Avx512DQ.IsSupported, 3, Directions, () => Four(units), Units8),
    };
    var seconds = args.Length > 0 ? double.Parse(args[0], CultureInfo.InvariantCulture) : 1;
    foreach (var k in kernels.Where(k => k.Runs)) {
        // The same bits first, over fresh inputs for half of the time.
        var (clock, blocks) = (Stopwatch.StartNew(), 0L);
        for (; clock.Elapsed.TotalSeconds < seconds / 2; blocks++) {
            k.Fill(true);
            k.Puck();
            k.Run();
            for (var i = 0; i < k.Lanes * Count; i++) if (Right[i] != Got[i]) throw new InvalidOperationException($"{k.Name}: item {i} is {Got[i]}, and Puck's code gives {Right[i]}");
        }
        // A game meets no such ties.
        k.Fill(false);
        var (puck, own) = (double.MaxValue, double.MaxValue);
        for (clock.Restart(); clock.Elapsed.TotalSeconds < seconds / 2;) {
            puck = Math.Min(puck, Time(k.Puck));
            own = Math.Min(own, Time(k.Run));
        }
        if (k.Lanes == 3 && again == 0) throw new InvalidOperationException($"{k.Name}: no lane came near a tie");
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{k.Name}: {puck:0.00} ns by Puck's code, {own:0.00} ns by the kernel, {puck / own:0.0} times; same bits on {blocks * Count:N0} inputs{(k.Lanes == 3 ? $", {again:N0} of them worked out again" : "")}"));
        again = 0;
    }

    // The least of many short runs, so that what else the machine does counts little. In ns an item.
    static double Time(Action run) {
        var start = Stopwatch.GetTimestamp();
        for (var i = 0; i < 8; i++) run();
        return Stopwatch.GetElapsedTime(start).TotalNanoseconds / 8 / Count;
    }

    static long* Room(int lanes) => (long*)NativeMemory.AlignedAlloc((nuint)(lanes * Count * 8), 64);
    void Three(nint f) => ((delegate* unmanaged<long*, long*, long*, void>)f)(A, B, Right);
    void Four(nint f) => ((delegate* unmanaged<long*, long*, long*, long*, void>)f)(X, Y, Z, Right);

    // ---- products. A raw product is rounded by 2^16 to nearest, ties to even: with L = p + 0x7FFF, that is (L + (L >> 16 & 1)) >> 16, because the
    // low 16 bits of L are all ones only at a tie, and there the bit above them is that of p.

    void Small4() {
        var (half, one, flip, back) = (Vector256.Create(0x7FFFL), Vector256.Create(1L), Vector256.Create(long.MinValue), Vector256.Create(1L << 47));
        for (var i = 0; i < Count; i += 4) {
            var l = Vector256.Add(Avx2.Multiply(Vector256.Load(A + i).AsInt32(), Vector256.Load(B + i).AsInt32()), half);
            l = Vector256.Add(l, Avx2.ShiftRightLogical(l, 16) & one);
            // AVX2 has no arithmetic shift of 64 bits.
            Vector256.Subtract(Avx2.ShiftRightLogical(l ^ flip, 16), back).Store(Got + i);
        }
    }

    void Small8() {
        var (half, one) = (Vector512.Create(0x7FFFL), Vector512.Create(1L));
        for (var i = 0; i < Count; i += 8) {
            var l = Vector512.Add(Avx512DQ.MultiplyLow(Vector512.Load(A + i), Vector512.Load(B + i)), half);
            Avx512F.ShiftRightArithmetic(Vector512.Add(l, Avx512F.ShiftRightLogical(l, 16) & one), 16).Store(Got + i);
        }
    }

    // vpmadd52luq and vpmadd52huq multiply the low 52 bits of each lane as unsigned numbers. For a negative factor, the other one is taken off the
    // high half. If both are negative, 2^52 too much stays there, which the shift by 36 pushes out of the word.
    static byte[] Ifma() {
        var code = new List<byte>();
        // map 1: 0F, 2: 0F38; prefix 1: 66, 2: F3. Registers zmm16 to zmm31, which both platforms leave to the callee.
        void Op(int map, int prefix, int opcode, int reg, int first, int rm, int mask = 0, bool memory = false, int? immediate = null) {
            var (r, v, m) = (~reg, ~first, ~rm);
            code.Add(0x62);
            code.Add((byte)((r >> 3 & 1) << 7 | (memory ? 1 : m >> 4 & 1) << 6 | (memory ? m >> 3 & 1 : m >> 3 & 1) << 5 | (r >> 4 & 1) << 4 | map));
            code.Add((byte)(0x80 | (v & 15) << 3 | 4 | prefix));
            code.Add((byte)(0x40 | (v >> 4 & 1) << 3 | mask));
            code.Add((byte)opcode);
            // In memory: [rm + rax * 8].
            if (memory) code.AddRange([(byte)((reg & 7) << 3 | 4), (byte)(3 << 6 | rm & 7)]);
            else code.Add((byte)(0xC0 | (reg & 7) << 3 | rm & 7));
            if (immediate is { } i) code.Add((byte)i);
        }
        const int Rcx = 1, Rdx = 2, R8 = 8;
        // Linux passes the four in rdi, rsi, rdx, rcx: mov r9,rcx; mov r8,rdx; mov rdx,rsi; mov rcx,rdi.
        if (!OperatingSystem.IsWindows()) code.AddRange([0x49, 0x89, 0xC9, 0x49, 0x89, 0xD0, 0x48, 0x89, 0xF2, 0x48, 0x89, 0xF9]);
        code.AddRange([0xB8, 0xFF, 0x7F, 0, 0]);                          // mov eax,0x7FFF
        Op(2, 1, 0x7C, 30, 0, 0);                                         // vpbroadcastq zmm30,rax
        code.AddRange([0xB8, 1, 0, 0, 0]);
        Op(2, 1, 0x7C, 31, 0, 0);                                         // vpbroadcastq zmm31,rax
        code.AddRange([0x31, 0xC0]);                                      // xor eax,eax
        var top = code.Count;
        Op(1, 1, 0x6F, 16, 0, Rcx, memory: true);                         // vmovdqa64 zmm16,[a]
        Op(1, 1, 0x6F, 17, 0, Rdx, memory: true);                         // vmovdqa64 zmm17,[b]
        Op(1, 1, 0x6F, 18, 0, 30);                                        // vmovdqa64 zmm18,zmm30
        Op(1, 1, 0xEF, 19, 19, 19);                                       // vpxorq zmm19,zmm19,zmm19
        Op(2, 1, 0xB4, 18, 16, 17);                                       // vpmadd52luq zmm18,zmm16,zmm17
        Op(2, 1, 0xB5, 19, 16, 17);                                       // vpmadd52huq zmm19,zmm16,zmm17
        Mask(1, 16);
        Mask(2, 17);
        Op(1, 1, 0xFB, 19, 19, 17, 1);                                    // vpsubq zmm19{k1},zmm19,zmm17
        Op(1, 1, 0xFB, 19, 19, 16, 2);                                    // vpsubq zmm19{k2},zmm19,zmm16
        Op(1, 1, 0x73, 2, 20, 18, immediate: 16);                         // vpsrlq zmm20,zmm18,16
        Op(1, 1, 0xDB, 20, 20, 31);                                       // vpandq zmm20,zmm20,zmm31
        Op(1, 1, 0xD4, 18, 18, 20);                                       // vpaddq zmm18,zmm18,zmm20
        Op(1, 1, 0x73, 2, 18, 18, immediate: 16);                         // vpsrlq zmm18,zmm18,16
        Op(1, 1, 0x73, 6, 19, 19, immediate: 36);                         // vpsllq zmm19,zmm19,36
        Op(1, 1, 0xD4, 18, 18, 19);                                       // vpaddq zmm18,zmm18,zmm19
        Op(1, 1, 0x7F, 18, 0, R8, memory: true);                          // vmovdqa64 [to],zmm18
        code.AddRange([0x48, 0x83, 0xC0, 8, 0x4C, 0x39, 0xC8]);           // add rax,8; cmp rax,r9
        code.AddRange([0x0F, 0x82, .. BitConverter.GetBytes(top - code.Count - 6)]);
        code.AddRange([0xC5, 0xF8, 0x77, 0xC3]);                          // vzeroupper; ret
        return [.. code];

        // vpmovq2m k,zmm: the sign of each lane.
        void Mask(int k, int of) {
            var m = ~of;
            code.AddRange([0x62, (byte)(0x80 | (m >> 4 & 1) << 6 | (m >> 3 & 1) << 5 | 0x10 | 2), 0xFE, 0x48, 0x39, (byte)(0xC0 | k << 3 | of & 7)]);
        }
    }

    // ---- directions. A lane is x * 2^32 / d with d = sqrt(S * 2^32) rounded, so x * 2^16 / sqrt(S), and |lane| <= 2^16. In doubles x is exact, and S, its
    // root, 2^16 / root and the product are each off by at most 2^-53 of themselves (S by 3 of those, half of which reach the root), so a lane is off by less
    // than 2^16 * 6 * 2^-53 < 2^-34. d itself is rounded by less than 2^-61 of itself, as S >= 2^90. So the nearest integer is right unless a lane is within
    // 2^-32 of a tie, and those are worked out by Puck's code.

    void Units1() {
        var near = Vector256.Create(0.5 - 1.0 / (1L << 32));
        for (var i = 0; i < Count; i++) {
            var v = Vector256.Create((double)X[i], Y[i], Z[i], 0);
            var s = v * v;
            var scale = 65536 / Math.Sqrt(s[0] + s[1] + s[2]);
            var q = v * scale;
            var n = Avx.RoundToNearestInteger(q);
            if (Avx.MoveMask(Avx.CompareGreaterThan(Vector256.Abs(q - n), near)) != 0) { Again(i); continue; }
            var to = Avx2.ConvertToVector256Int64(Avx.ConvertToVector128Int32(n));
            to.GetLower().Store(Got + 3 * i);
            Got[3 * i + 2] = to[2];
        }
    }

    void Units4() {
        var near = Vector256.Create(0.5 - 1.0 / (1L << 32));
        // AVX2 turns no 64-bit integer into a double. One of at most 2^51 becomes the low bits of 1.5 * 2^52.
        var bias = Vector256.Create(6755399441055744.0);
        Vector256<double> Of(long* p) => Vector256.Add(Vector256.Load(p), bias.AsInt64()).AsDouble() - bias;
        for (var i = 0; i < Count; i += 4) {
            var (x, y, z) = (Of(X + i), Of(Y + i), Of(Z + i));
            var scale = Vector256.Create(65536.0) / Vector256.Sqrt(Fma.MultiplyAdd(x, x, Fma.MultiplyAdd(y, y, z * z)));
            var (a, b, e) = (x * scale, y * scale, z * scale);
            var (p, q, r) = (Avx.RoundToNearestInteger(a), Avx.RoundToNearestInteger(b), Avx.RoundToNearestInteger(e));
            var close = Avx.CompareGreaterThan(Vector256.Abs(a - p), near) | Avx.CompareGreaterThan(Vector256.Abs(b - q), near) | Avx.CompareGreaterThan(Vector256.Abs(e - r), near);
            var (u, v, w) = (Avx.ConvertToVector128Int32(p), Avx.ConvertToVector128Int32(q), Avx.ConvertToVector128Int32(r));
            for (var k = 0; k < 4; k++) (Got[3 * (i + k)], Got[3 * (i + k) + 1], Got[3 * (i + k) + 2]) = (u[k], v[k], w[k]);
            for (var bits = Avx.MoveMask(close); bits != 0; bits &= bits - 1) Again(i + BitOperations.TrailingZeroCount(bits));
        }
    }

    void Units8() {
        var near = Vector512.Create(0.5 - 1.0 / (1L << 32));
        long* u = stackalloc long[24];
        for (var i = 0; i < Count; i += 8) {
            var (x, y, z) = (Avx512DQ.ConvertToVector512Double(Vector512.Load(X + i)), Avx512DQ.ConvertToVector512Double(Vector512.Load(Y + i)), Avx512DQ.ConvertToVector512Double(Vector512.Load(Z + i)));
            var scale = Vector512.Create(65536.0) / Vector512.Sqrt(Avx512F.FusedMultiplyAdd(x, x, Avx512F.FusedMultiplyAdd(y, y, z * z)));
            var (a, b, e) = (x * scale, y * scale, z * scale);
            var (p, q, r) = (Avx512F.RoundScale(a, 0), Avx512F.RoundScale(b, 0), Avx512F.RoundScale(e, 0));
            var close = Vector512.GreaterThan(Vector512.Abs(a - p), near) | Vector512.GreaterThan(Vector512.Abs(b - q), near) | Vector512.GreaterThan(Vector512.Abs(e - r), near);
            Avx512DQ.ConvertToVector512Int64(p).Store(u);
            Avx512DQ.ConvertToVector512Int64(q).Store(u + 8);
            Avx512DQ.ConvertToVector512Int64(r).Store(u + 16);
            for (var k = 0; k < 8; k++) (Got[3 * (i + k)], Got[3 * (i + k) + 1], Got[3 * (i + k) + 2]) = (u[k], u[k + 8], u[k + 16]);
            for (var bits = close.ExtractMostSignificantBits(); bits != 0; bits &= bits - 1) Again(i + BitOperations.TrailingZeroCount(bits));
        }
    }

    // By big integers, as `divided` says it.
    void Again(int i) {
        again++;
        BigInteger x = X[i], y = Y[i], z = Z[i];
        var radicand = (x * x + y * y + z * z) << 32;
        var root = Root(radicand);
        var d = radicand - root * root > root ? root + 1 : root;
        long Lane(BigInteger v) {
            var n = BigInteger.Abs(v) << 32;
            var (q, r) = BigInteger.DivRem(n, d);
            if (2 * r > d || 2 * r == d && !q.IsEven) q++;
            return (long)(v < 0 ? -q : q);
        }
        (Got[3 * i], Got[3 * i + 1], Got[3 * i + 2]) = (Lane(x), Lane(y), Lane(z));

    }

    static BigInteger Root(BigInteger n) {
        var r = (BigInteger)Math.Sqrt((double)n);
        // One step of Newton's from a double, whose error it squares.
        if (r > 0) r = (r + n / r) / 2;
        while (r * r > n) r--;
        while ((r + 1) * (r + 1) <= n) r++;
        return r;
    }

    nint Load(string module, string name) {
        var m = c.Modules[module];
        var platform = OperatingSystem.IsWindows() ? Convention.Win64 : Convention.SysV;
        var linked = Bodies.Linked(m.Pir!, [name], n => c.Modules.GetValueOrDefault(n)?.Pir);
        var whole = Inliner.Run(linked, [name]);
        whole = whole with { Functions = whole.Functions.Select(f => f.Name == name ? f with { Inbound = platform } : f).ToArray() };
        var code = Linker.Compile(whole, [Thunks.Inbound(name).Name], true, tier: Tier.UpperRuns ? Tier.Upper : Tier.Low);
        if (code.Imports.Count + code.Cells.Count > 0) throw new InvalidOperationException($"`{name}` needs more than code");
        var tables = (code.Text.Length + 63) / 64 * 64;
        var bytes = new byte[tables + code.Tables.Length];
        code.Text.CopyTo(bytes, 0);
        code.Tables.CopyTo(bytes, tables);
        foreach (var x in code.Fixups) BitConverter.GetBytes(tables + code.TableOffsets[x.Target.Name] + x.Past - x.Next).CopyTo(bytes, x.At);
        return Place(bytes) + code.Function(Thunks.Inbound(name).Name).Offset;
    }

    static nint Place(byte[] code) {
        var at = CodePages.Allocate((nuint)code.Length + 4096);
        Marshal.Copy(code, 0, at, code.Length);
        CodePages.Protect(at, (nuint)code.Length, true);
        return at;
    }
}
