// A whole product of two numbers of n words: rows of `mulx`, and columns of 52-bit parts by `vpmadd52` in 256 and in 512 bits, in cycles of one core.
// From experimental/vNext: dotnet run --project design/zen4/limbs -c Release [-- <n>...]
//
// Every product begins and ends with words of 64 bits in memory, so cutting and joining the parts is in each time. Each way is tried in several shapes
// (how many columns stand side by side, how many sums each has, unrolled or not) and the quickest is shown. "Apart" repeats a product that waits for nothing;
// "in a chain" each product takes the low half of the last one as a factor. The clock is a chain of `add rax,1`, as in ../evex.
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Compiler;
using Puck.Compiler.X64;
using Puck.Formats;

unsafe {
    if (!Tier.UpperRuns || !OperatingSystem.IsWindows()) {
        Console.WriteLine("this needs a processor with ISA 2 and Windows");
        return;
    }
    int[] all = args.Length > 0 ? [.. args.Select(int.Parse)] : [1, 2, 4, 8, 11, 16, 32, 64, 128, 256];
    var room = (byte*)NativeMemory.AlignedAlloc(1 << 20, 4096);
    new Span<byte>(room, 1 << 20).Clear();
    ulong* x = (ulong*)room, y = (ulong*)(room + 0x4000), one = (ulong*)(room + 0x8000), two = (ulong*)(room + 0xC000);
    var scratch = room + 0x20000;
    var random = new Random(52);
    var clock = Clock();

    const string From = "module Best\nimport BigIntegers\n";
    var home = Programs.Home(AppContext.BaseDirectory)!;
    var text = From + string.Concat(all.Select(n => $"export fn by{n}(out: &[u64; {2 * n}], a: [u64; {n}], b: [u64; {n}]) -> bool {{ return BigIntegers.multiply(a = a, b = b, out = &out) }}\n"));
    var c = new Session().Compile([.. Files.Find([Path.Combine(home, "src", "std")]).Select(f => Files.Read(home, f)), new Source("best.puck", text)], false);
    if (!c.Succeeded) throw new InvalidOperationException(string.Join('\n', c.Diagnostics.Take(5)));

    Console.WriteLine($"an empty function: {Best(Loop(Empty(), false), 1000):0.0} cycles in the loop that calls it");
    Console.WriteLine($"{"",5} {"apart",42}   {"in a chain",42}");
    Console.WriteLine($"{"n",5}" + string.Concat(Enumerable.Repeat($" {"std",10} {"mulx",10} {"IFMA 256",10} {"IFMA 512",10}  ", 2)) + " shapes of the quickest");
    foreach (var n in all) {
        var ways = new List<(string Name, string Shape, nint At)>[4];
        ways[0] = [("std", "", Load($"by{n}"))];
        ways[1] = [.. Words.Shapes(n).Select(s => ("mulx", s.Shape, s.Code.Place()))];
        for (var w = 2; w < 4; w++) ways[w] = [.. Parts.Shapes(n, w == 2 ? 4 : 8).Select(s => (w == 2 ? "IFMA 256" : "IFMA 512", s.Shape, s.Code.Place()))];
        foreach (var way in ways) foreach (var (name, shape, at) in way) Check(n, $"{name} {shape}", at);
        Fill(n);
        x[0] |= 1; y[0] |= 1;
        var (line, shapes) = ($"{n,5}", "");
        foreach (var chain in new[] { false, true }) {
            foreach (var way in ways) {
                // A short look at each shape, and a long one at the three that did best.
                var close = way.Select(s => (s.Shape, At: Loop(s.At, chain))).Select(s => (s.Shape, s.At, Cycles: Best(s.At, Calls(n), 0.01))).OrderBy(s => s.Cycles).Take(3).ToList();
                var (cycles, best) = close.Select(s => (Best(s.At, Calls(n), 0.15), s.Shape)).Min();
                line += FormattableString.Invariant($" {cycles,10:0.0}");
                if (best.Length > 0) shapes += $"  {best}";
            }
            line += "  ";
            shapes += chain ? "" : "  |";
        }
        Console.WriteLine(line + shapes);
    }

    int Calls(int n) => Math.Max(4, 20000 / (10 + n * n));

    void Fill(int n) {
        for (var i = 0; i < n; i++) (x[i], y[i]) = ((ulong)random.NextInt64() << 1 ^ (ulong)random.NextInt64(), (ulong)random.NextInt64() << 1 ^ (ulong)random.NextInt64());
    }

    // Against BigInteger: ones everywhere, single bits, long runs of ones, and any words; with other words around the factors and the product.
    void Check(int n, string name, nint at) {
        for (var turn = 0; turn < 300; turn++) {
            Fill(n);
            foreach (var p in new[] { x, y }) {
                switch (random.Next(turn < 3 ? 1 : 6)) {
                    case 0: new Span<ulong>(p, n).Fill(ulong.MaxValue); break;
                    case 1: new Span<ulong>(p, n).Clear(); p[random.Next(n)] = 1UL << random.Next(64); break;
                    case 2: for (var i = 0; i < n; i++) p[i] = random.Next(3) == 0 ? p[i] : random.Next(2) == 0 ? 0 : ulong.MaxValue; break;
                }
            }
            (x[n], y[n]) = (0x0123456789ABCDEF, 0xFEDCBA9876543210);
            var out1 = one + 1;
            new Span<ulong>(one, 2 * n + 2).Fill(0xA5A5A5A5A5A5A5A5);
            new Random(turn).NextBytes(new Span<byte>(scratch, 16384));
            ((delegate* unmanaged<ulong*, ulong*, ulong*, byte*, void>)at)(out1, x, y, scratch);
            var right = new BigInteger(new ReadOnlySpan<byte>(x, 8 * n), true) * new BigInteger(new ReadOnlySpan<byte>(y, 8 * n), true);
            if (new BigInteger(new ReadOnlySpan<byte>(out1, 16 * n), true) != right || one[0] != 0xA5A5A5A5A5A5A5A5 || out1[2 * n] != 0xA5A5A5A5A5A5A5A5)
                throw new InvalidOperationException($"{name} of {n} words is wrong in turn {turn}");
        }
    }

    // Cycles of one of the `calls` that a run of the loop makes: the least time of many runs, and that of the clock in turns with it.
    double Best(nint loop, int calls, double seconds = 0.1) {
        var (cycle, least) = (double.MaxValue, double.MaxValue);
        for (var end = Stopwatch.GetTimestamp() + (long)(seconds * Stopwatch.Frequency); Stopwatch.GetTimestamp() < end;) {
            var start = Stopwatch.GetTimestamp();
            ((delegate* unmanaged<void>)clock)();
            var middle = Stopwatch.GetTimestamp();
            for (var k = 0; k < 4; k++) ((delegate* unmanaged<long, void>)loop)(calls);
            var last = Stopwatch.GetTimestamp();
            cycle = Math.Min(cycle, (middle - start) / 40000.0);
            least = Math.Min(least, (last - middle) / (4.0 * calls));
        }
        return least / cycle;
    }

    nint Clock() {
        var a = new Code();
        a.Small(Code.Rcx, 200);
        var top = a.Top();
        for (var k = 0; k < 200; k++) a.Raw(0x48, 0x83, 0xC0, 0x01);
        a.Again(Code.Rcx, top);
        a.Return();
        return a.Place();
    }
    nint Empty() { var a = new Code(); a.Return(); return a.Place(); }

    // void loop(count): calls the product as often, with the same factors, or in a chain with the low half of the last one for x.
    nint Loop(nint product, bool chain) {
        var a = new Code();
        int[] kept = [Code.Rbx, Code.Rsi, Code.Rdi, Code.R12, Code.R13, Code.R14, Code.R15];
        foreach (var r in kept) a.Push(r);
        a.AddNumber(4, -32);
        a.Move(Code.Rbx, Code.Rcx);
        a.Number(Code.Rsi, (long)one);
        a.Number(Code.Rdi, (long)x);
        a.Number(Code.R12, (long)y);
        a.Number(Code.R13, (long)scratch);
        a.Number(Code.R14, product);
        a.Number(Code.R15, (long)one ^ (long)two);
        var top = a.Top();
        a.Move(Code.Rcx, Code.Rsi);
        a.Move(Code.Rdx, Code.Rdi);
        a.Move(Code.R8, Code.R12);
        a.Move(Code.R9, Code.R13);
        a.Raw(0x41, 0xFF, 0xD6);
        if (chain) {
            a.Move(Code.Rdi, Code.Rsi);
            a.Op(0x31, Code.R15, Code.Rsi);
        }
        a.Again(Code.Rbx, top);
        a.AddNumber(4, 32);
        foreach (var r in kept.Reverse()) a.Pop(r);
        a.Return();
        return a.Place();
    }

    nint Load(string name) {
        var m = c.Modules["Best"];
        var whole = Inliner.Run(Bodies.Linked(m.Pir!, [name], n => c.Modules.GetValueOrDefault(n)?.Pir), [name]);
        whole = whole with { Functions = whole.Functions.Select(f => f.Name == name ? f with { Inbound = Convention.Win64 } : f).ToArray() };
        var code = Linker.Compile(whole, [Thunks.Inbound(name).Name], true, Convention.Win64, Tier.Upper);
        return new Mapped(code).Base + code.Function(Thunks.Inbound(name).Name).Offset;
    }
}

/// <summary>Products in words of 64 bits, each row by `mulx` with two chains of carries.</summary>
static class Words {
    public static IEnumerable<(string Shape, Code Code)> Shapes(int n) {
        if (n <= 8) yield return ("registers", Registers(n));
        if (n > 1) yield return ("rows", Rows(n));
    }

    static Code Registers(int n) {
        var a = new Code();
        int[] free = [Code.R10, Code.R11, Code.Rbx, Code.Rsi, Code.Rdi, Code.Rbp, Code.R12, Code.R13, Code.R14, Code.R15];
        var used = free[..(n + 2)];
        var kept = used.Skip(2).ToArray();
        foreach (var r in kept) a.Push(r);
        a.Move(Code.R9, Code.Rdx);
        var high = used[n + 1];
        for (var i = 0; i < n; i++) {
            int Sum(int j) => used[(i + j) % (n + 1)];
            a.Load(Code.Rdx, Code.R9, 8 * i);
            if (i > 0) a.Clear(Code.Rax);
            for (var j = 0; j < n; j++) {
                if (i == 0) {
                    a.Product(Sum(j + 1), j == 0 ? Sum(0) : Code.Rax, Code.R8, 8 * j);
                    if (j > 0) a.Op((byte)(j == 1 ? 0x01 : 0x11), Code.Rax, Sum(j));
                } else {
                    var over = j == n - 1 ? Sum(n) : high;
                    a.Product(over, Code.Rax, Code.R8, 8 * j);
                    a.Carry(false, Sum(j), Code.Rax);
                    if (j < n - 1) a.Carry(true, Sum(j + 1), high);
                }
            }
            if (n > 1) {
                a.Small(Code.Rax, 0);
                if (i == 0) a.Op(0x11, Code.Rax, Sum(n));
                else {
                    a.Carry(true, Sum(n), Code.Rax);
                    a.Carry(false, Sum(n), Code.Rax);
                }
            }
            a.Store(Code.Rcx, 8 * i, Sum(0));
        }
        for (var j = 0; j < n; j++) a.Store(Code.Rcx, 8 * (n + j), used[(n + j) % (n + 1)]);
        foreach (var r in kept.Reverse()) a.Pop(r);
        a.Return();
        return a;
    }

    static Code Rows(int n) {
        var a = new Code();
        int[] high = [Code.R10, Code.R11];
        a.Push(Code.Rbx);
        a.Move(Code.R9, Code.Rdx);
        a.Load(Code.Rdx, Code.R9, 0);
        for (var j = 0; j < n; j++) {
            a.Product(high[j & 1], Code.Rax, Code.R8, 8 * j);
            if (j > 0) a.Op((byte)(j == 1 ? 0x01 : 0x11), high[j - 1 & 1], Code.Rax);
            a.Store(Code.Rcx, 8 * j, Code.Rax);
        }
        a.Small(Code.Rax, 0);
        a.Op(0x11, Code.Rax, high[n - 1 & 1]);
        a.Store(Code.Rcx, 8 * n, high[n - 1 & 1]);
        a.Small(Code.Rbx, n - 1);
        var top = a.Top();
        a.AddNumber(Code.Rcx, 8);
        a.AddNumber(Code.R9, 8);
        a.Load(Code.Rdx, Code.R9, 0);
        a.Clear(Code.Rax);
        for (var j = 0; j < n; j++) {
            a.Product(high[j & 1], Code.Rax, Code.R8, 8 * j);
            a.Carry(false, Code.Rax, Code.Rcx, 8 * j);
            if (j > 0) a.Carry(true, Code.Rax, high[j - 1 & 1]);
            a.Store(Code.Rcx, 8 * j, Code.Rax);
        }
        a.Small(Code.Rax, 0);
        a.Carry(false, high[n - 1 & 1], Code.Rax);
        a.Carry(true, high[n - 1 & 1], Code.Rax);
        a.Store(Code.Rcx, 8 * n, high[n - 1 & 1]);
        a.Again(Code.Rbx, top);
        a.Pop(Code.Rbx);
        a.Return();
        return a;
    }
}
