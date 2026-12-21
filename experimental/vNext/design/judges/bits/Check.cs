using System.Numerics;
// Compares the model of an instruction with this processor.
public static unsafe partial class Cpus {
    static readonly Bdd Empty = new();                               // for plain numbers, which make no nodes
    static readonly Random Dice = new(1);
    public static bool Plain(int[] v) => v.All(e => e is Bdd.True or Bdd.False);
    public static BigInteger Number(int[] v, bool signed) { BigInteger n = 0; for (var i = 0; i < v.Length; i++) if (v[i] == Bdd.True) n += i == v.Length - 1 && signed ? -(BigInteger.One << i) : BigInteger.One << i; return n; }
    static int[] Bits(ulong v) => [.. Enumerable.Range(0, 64).Select(i => (v >> i & 1) == 1 ? Bdd.True : Bdd.False)];
    static ulong Word(int[] v) => (ulong)Number(v, false);
    static int[] Times(int[] x, int[] y, bool signed) { var p = Number(x, signed) * Number(y, signed); return [.. Enumerable.Range(0, 128).Select(i => (p >> i & 1) == 1 ? Bdd.True : Bdd.False)]; }
    static ulong Edge(Random d) {
        var p = 1UL << d.Next(64);
        return d.Next(8) switch { 0 => (ulong)d.Next(4), 1 => ~(ulong)d.Next(4), 2 => p, 3 => p - 1, 4 => 0 - p, 5 => (ulong)d.NextInt64() >> d.Next(64), 6 => 0x8000000000000000 + (ulong)(d.Next(5) - 2), _ => (ulong)d.NextInt64(long.MinValue, long.MaxValue) };
    }
    /// The exact numbers of the sentences against those of .NET, so that they are held apart from the model.
    public static string? Arithmetic() {
        var d = new Random(2);
        BigInteger Any() { var n = (BigInteger)Edge(d) << d.Next(70) | Edge(d); return d.Next(2) == 0 ? -n : n; }
        for (var n = 0; n < 100_000; n++) {
            var (p, q) = (Any(), Any()); var (x, y) = (Whole.Of(Empty, p), Whole.Of(Empty, q)); var k = d.Next(80);
            BigInteger N(Whole w) => Number(w.Bits, true);
            (string, BigInteger, BigInteger)[] all = [("+", N(x + y), p + q), ("-", N(x - y), p - q), ("less", x.Less(y) == Bdd.True ? 1 : 0, p < q ? 1 : 0),
                ("same", x.Same(y) == Bdd.True ? 1 : 0, p == q ? 1 : 0), ("over", N(x.Over(k)), p >> k), ("times", N(x.Times(k)), p << k),
                ("within", N(x.Within(-q, q)), p < -q ? -q : q < p ? q : p)];
            foreach (var (what, got, want) in all) if (got != want) return $"{p} {what} {q} ({k}) gives {got} and not {want}";
        }
        return null;
    }
    /// 1 if the model of an instruction and the processor differ in a register or in a flag that the model defines.
    public static int Check(string hex) {
        var bytes = Convert.FromHexString(hex); var probe = new Machine(Empty, Times) { Regions = [new(0, ulong.MaxValue, true)] };
        // First without rsp: an instruction that reads or writes it runs with rsp in the memory given.
        var first = new State(Empty) { R = [.. Enumerable.Range(0, 16).Select(r => r == 4 ? Enumerable.Repeat(State.Unset, 64).ToArray() : Bits(0x10000))], Cf = 0, Of = 0, Sf = 0, Zf = 0 };
        var stack = false;
        try { probe.Step(bytes, 0, first); stack = Enumerable.Range(0, 16).Any(r => (r == 4) != (first.R[r][0] == State.Unset)); }
        catch (Refused e) when (e.Message.StartsWith("reads a register") && first.R[4][0] == State.Unset) { stack = true; }
        catch (Refused e) when (probe.Operand is null && !e.Message.Contains("memory") && !e.Message.Contains("stack pointer")) { Console.WriteLine($"  {hex}: refused, {e.Message}"); return 0; }
        catch (Refused) { }
        var o = probe.Operand; if (bytes[bytes[0] is >= 0x40 and < 0x50 ? 1 : 0] is >= 0x50 and < 0x60) stack = true;
        if (o is { Base: 4 } || o is { } p && p.Base == p.Index) { Console.WriteLine($"  {hex}: not compared, its address uses rsp or one register twice"); return 0; }
        var vectors = hex[..2] is "C4" or "C5" || hex.Contains("0F10") || hex.Contains("0F11"); var memory = o is not null || stack;
        var run = Cpu.One(bytes, stack); int F() => Dice.Next(2); var mem = Cpu.MemoryAt;
        for (var n = 0; n < 4000; n++) {
            var s = new State(Empty) { Cf = F(), Of = F(), Sf = F(), Zf = F() };
            for (var r = 0; r < 16; r++) { Cpu.Before[r] = Edge(Dice); s.R[r] = Bits(Cpu.Before[r]); }
            if (o is { } operand) {
                var (bse, index, scale, disp) = operand;                // the address falls in the middle of the memory given
                var i = index >= 0 ? (ulong)Dice.Next(16) : 0; if (index >= 0) { Cpu.Before[index] = i; s.R[index] = Bits(i); }
                Cpu.Before[bse] = mem + 0x80 - (ulong)(long)disp - (i << scale); s.R[bse] = Bits(Cpu.Before[bse]);
            }
            if (stack) { Cpu.Before[4] = mem + 0x80; s.R[4] = Bits(Cpu.Before[4]); }
            if (memory) for (var k = 0; k < Cpu.MemorySize; k++) { Cpu.Memory[k] = (byte)Dice.Next(256); s.Mem[mem + (ulong)k] = Bits(Cpu.Memory[k])[..8]; }
            for (var k = 0; k < 512; k++) Cpu.VectorsBefore[k] = (byte)Dice.Next(256);
            if (vectors) for (var r = 0; r < 16; r++) s.V[r] = [.. Enumerable.Range(0, 256).Select(j => (Cpu.VectorsBefore[r * 32 + j / 8] >> j % 8 & 1) == 1 ? Bdd.True : Bdd.False)];
            Cpu.Before[16] = 0x202UL | (ulong)(s.Cf ^ 1) | (ulong)(s.Zf ^ 1) << 6 | (ulong)(s.Sf ^ 1) << 7 | (ulong)(s.Of ^ 1) << 11;
            new Machine(Empty, Times) { Regions = memory || vectors ? [new(mem, mem + Cpu.MemorySize, true)] : null }.Step(bytes, 0, s); run(); var flags = Cpu.After[16];
            bool Flag(int bit, int at) => bit == State.Unset || (flags >> at & 1) == (ulong)(bit ^ 1);
            var bad = Enumerable.Range(0, 16).Where(r => (r != 4 || stack) && Word(s.R[r]) != Cpu.After[r]).Select(r => $"r{r}").ToList();
            if (memory) for (var k = 0; k < Cpu.MemorySize; k++) if (Word([.. s.Mem[mem + (ulong)k], .. Bits(0)[..56]]) != Cpu.Memory[k]) { bad.Add($"the byte at {k:X}"); break; }
            for (var r = 0; r < 16; r++) for (var j = 0; j < 256; j++) if (s.V[r][j] != State.Unset && (s.V[r][j] == Bdd.True) != ((Cpu.VectorsAfter[r * 32 + j / 8] >> j % 8 & 1) == 1)) { bad.Add($"ymm{r}"); j = 256; }
            if (!Flag(s.Cf, 0)) bad.Add("CF"); if (!Flag(s.Zf, 6)) bad.Add("ZF"); if (!Flag(s.Sf, 7)) bad.Add("SF"); if (!Flag(s.Of, 11)) bad.Add("OF");
            if (bad.Count > 0) { Console.WriteLine($"  {hex}: {string.Join(" ", bad)} differ"); return 1; }
        }
        return 0;
    }
}
