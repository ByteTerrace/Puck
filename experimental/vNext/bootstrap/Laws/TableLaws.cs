using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Text;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// <c>vpternlogd</c> and <c>vpternlogq</c>: each table, width and operand order against its meaning (<see cref="Int.Ternary"/>, which the interpreter
/// runs), and the expressions that <see cref="Compiler.Tables"/> covers with them against the expressions as they were written.
/// </summary>
public static unsafe class TableLaws {
    public static void Tables() {
        Written();
        Meant();
        var (programs, tables) = Drawn(1, 150);
        Assert.True(tables > programs, $"{programs} drawn programs hold {tables} tables");
        Console.WriteLine($"x86/tables: 256 tables in 6 forms; {tables} tables in {programs} drawn programs{EndLaws.Unrun}");
    }

    public static void Sample(int seed) => Drawn(seed, 1000);

    // ---- the instruction

    /// <summary>Checks encodings that are written out here by the rules of the Intel SDM (vol. 2, §2.7), and that what the assembler writes reads back as it was asked for.</summary>
    static void Written() {
        foreach (var (bytes, text) in new (string, string)[] {
            ("62F36D4825CBCA", "vpternlogd zmm1, zmm2, zmm3, 202"), ("62F3ED2825CB96", "vpternlogq ymm1, ymm2, ymm3, 150"), ("62536508257E0100", "vpternlogd xmm15, xmm3, xmmword ptr [r14 + 0x10], 0"),
            ("62F1FE486F4801", "vmovdqu64 zmm1, zmmword ptr [rax + 0x40]"), ("62F1FE487F8941000000", "vmovdqu64 zmmword ptr [rcx + 0x41], zmm1"), ("6251FD486FF9", "vmovdqa64 zmm15, zmm9"),
        }) {
            var code = Convert.FromHexString(bytes);
            var i = Instruction.Read(code, 0);
            Assert.Equal(text, Listing.Text(i), bytes);
            Assert.Equal(code.Length, i.Next, $"length of {bytes}");
        }
        Mem[] places = [new(Gpr.Rcx, 0), new(Gpr.Rbp, 0), new(Gpr.R13, 0, Gpr.Rax, 8), new(Gpr.Rsp, 128), new(Gpr.R12, -128 * 64), new(Gpr.Rdx, 127 * 64, Gpr.R9, 4), new(Gpr.Rbx, 128 * 64), new(Gpr.R15, 8), new(Gpr.Rsi, -48, Gpr.R14)];
        foreach (var size in new[] { 16, 32, 64 }) {
            foreach (var words in new[] { false, true }) {
                for (var n = 0; n < 256; n++) {
                    var (d, x, y, m) = ((Xmm)(n & 15), (Xmm)(n >> 4), (Xmm)((n * 7 + 3) & 15), places[n % places.Length]);
                    var a = new Assembler();
                    a.Op(words ? "pternlogq" : "pternlogd", size, d, x, y, (byte)n);
                    a.Op(words ? "pternlogq" : "pternlogd", size, d, x, m, (byte)n);
                    var code = a.Finish().Code;
                    var (one, two) = (Instruction.Read(code, 0), Instruction.Read(code, 7));
                    Assert.True(two.Next == code.Length && new[] { one, two }.All(i => i is { Map: 3, Opcode: 0x25, Prefix: 0x66, Evex: true, Vex: false } && i.Size == size && i.Wide == words && i.Reg == (int)d && i.First == (int)x && (byte)i.Immediate == n)
                        && one.Rm == (int)y && !one.Memory && two.Memory && two.Base == (int)m.Base && two.Index == (m.Index is { } k ? (int)k : -1) && two.Scale == m.Scale && two.Disp == m.Disp,
                        $"{Convert.ToHexString(code)} reads as {one} and {two}, and was written for {d}, {x}, {y} or {m}, table {n}, {size} bytes");
                }
            }
        }
    }

    /// <summary>Runs all 256 tables in each form over bytes that show which operand is which, and over drawn ones, and holds them to the meaning.</summary>
    static void Meant() {
        const int Room = 64, From = 1024;
        var memory = (byte*)NativeMemory.AlignedAlloc(From + 256 * Room, 64);
        var random = new Random(7);
        foreach (var size in new[] { 16, 32, 64 }) {
            foreach (var words in new[] { false, true }) {
                // Unaligned, as an operand in memory may be under EVEX.
                foreach (var folded in new[] { false, true }) {
                    if (!Tier.UpperRuns) continue;
                    var a = new Assembler();
                    var at = OperatingSystem.IsWindows() ? Gpr.Rcx : Gpr.Rdi;
                    for (var table = 0; table < 256; table++) {
                        a.Op("movdqu64", 64, Xmm.X0, new Mem(at, 0));
                        a.Op("movdqu64", 64, Xmm.X1, new Mem(at, Room));
                        a.Op("movdqu64", 64, Xmm.X2, new Mem(at, 2 * Room + 1));
                        if (folded) a.Op(words ? "pternlogq" : "pternlogd", size, Xmm.X0, Xmm.X1, new Mem(at, 2 * Room + 1), (byte)table);
                        else a.Op(words ? "pternlogq" : "pternlogd", size, Xmm.X0, Xmm.X1, Xmm.X2, (byte)table);
                        a.Op("movdqa64", 64, Xmm.X3, Xmm.X0);
                        a.Op("movdqu64", 64, new Mem(at, From + table * Room), Xmm.X3);
                    }
                    a.Op("zeroupper", 4);
                    a.Return();
                    var code = a.Finish().Code;
                    var run = CodePages.Allocate((nuint)code.Length);
                    Marshal.Copy(code, 0, run, code.Length);
                    CodePages.Protect(run, (nuint)code.Length, true);
                    for (var round = 0; round < 4; round++) {
                        random.NextBytes(new Span<byte>(memory, From));
                        if (round == 0) {
                            for (var k = 0; k < Room; k++) (memory[k], memory[Room + k], memory[2 * Room + 1 + k]) = (0xF0, 0xCC, 0xAA);
                        }
                        ((delegate* unmanaged<byte*, void>)run)(memory);
                        for (var table = 0; table < 256; table++) {
                            for (var k = 0; k < Room; k += 8) {
                                var right = k < size ? Int.Ternary(Kind.U64, (byte)table, *(ulong*)(memory + k), *(ulong*)(memory + Room + k), *(ulong*)(memory + 2 * Room + 1 + k)) : 0;
                                var got = *(ulong*)(memory + From + table * Room + k);
                                Assert.True(got == right && (round > 0 || k >= size || got == (ulong)table * 0x0101010101010101), $"table {table} of {size} bytes, {(words ? "q" : "d")}{(folded ? ", from memory" : "")}: word {k / 8} is {got:X16} and not {right:X16}");
                            }
                        }
                        // .NET's own use of the instruction, for one table whose operands cannot be exchanged.
                        if (size == 64 && round == 1) {
                            var other = Avx512F.TernaryLogic(Vector512.Load((ulong*)memory), Vector512.Load((ulong*)(memory + Room)), Vector512.Load((ulong*)(memory + 2 * Room + 1)), 0xD8);
                            Assert.Equal(other, Vector512.Load((ulong*)(memory + From + 0xD8 * Room)), "table 216 as .NET runs it");
                        }
                    }
                    CodePages.Free(run, (nuint)code.Length);
                }
            }
        }
        NativeMemory.AlignedFree(memory);
        // A table with two operands exchanged says the same of the exchanged operands.
        for (var table = 0; table < 256; table++) {
            Assert.Equal(Int.Ternary(Kind.U16, (byte)table, 0xF0, 0xCC, 0xAA), Int.Ternary(Kind.U16, Ternary.Exchanged((byte)table, false), 0xCC, 0xF0, 0xAA), $"table {table}, first and second");
            Assert.Equal(Int.Ternary(Kind.U16, (byte)table, 0xF0, 0xCC, 0xAA), Int.Ternary(Kind.U16, Ternary.Exchanged((byte)table, true), 0xAA, 0xCC, 0xF0), $"table {table}, first and third");
        }
    }

    static (int Bytes, string Type) Vector(string word) => word switch { "u8" => (32, "u8x32"), "u64" => (32, "u64x4"), _ => (16, "u32x4") };

    // ---- drawn programs

    /// <summary>
    /// Draws straight and looping programs of vector logic with shared values, constants, scalars that fill all lanes, and for bytes masks and blends. Each runs as it was written in the
    /// interpreter, after every pass for both targets there, and as machine code for both. Returns how many programs and tables there were.
    /// </summary>
    static (int Programs, int Tables) Drawn(int seed, int count) {
        var tables = 0;
        for (var n = 0; n < count; n++) {
            var random = new Random(seed * 100_003 + n);
            var word = new[] { "u8", "u32", "u64" }[random.Next(3)];
            var (size, type) = Vector(word);
            // Values whose lanes have every bit set or none.
            var masks = new List<string>();
            var (text, vectors, scalars, results) = (new StringBuilder($"module t\nfn @f(%p: ptr) -> () effect node {{\n"), new List<string>(), new List<string>(), 0);
            var names = 0;
            var inputs = random.Next(2, 7);
            for (var k = 0; k < inputs; k++) Add(vectors, $"load {type}, %p + {k * size}");
            for (var k = random.Next(2); k > 0; k--) Add(scalars, $"load {word}, %p + {k * 8}");
            foreach (var lane in new[] { "0", word switch { "u8" => "255", "u32" => "4294967295", _ => "18446744073709551615" }, "109" }.Where(_ => random.Next(3) == 0)) {
                Add(vectors, $"const {type} ({string.Join(", ", Enumerable.Repeat(lane, word == "u8" ? 32 : 4))})");
            }
            Logic(random.Next(1, 24));
            if (random.Next(3) == 0) {
                // A loop that reads values from before it and carries one.
                text.Append($" %last = loop bound 3 carry(%c: {type} = {vectors[^1]}) -> ({type}) {{\n");
                var (outer, sides) = (vectors.Count, masks.Count);
                vectors.Add("%c");
                Logic(random.Next(1, 12));
                text.Append($" next {vectors[^1]}\n }}\n");
                vectors.RemoveRange(outer, vectors.Count - outer);
                masks.RemoveRange(sides, masks.Count - sides);
                vectors.Add("%last");
                Logic(random.Next(4));
            }
            foreach (var v in vectors.Where((_, k) => k == vectors.Count - 1 || random.Next(6) == 0)) text.Append($" store {v}, %p + {(8 + results++) * size}\n");
            var source = text.Append(" return\n}\n").ToString();
            Module module;
            try {
                module = Parser.Parse(source);
                Verifier.Verify(module);
            } catch (Refusal r) {
                throw new LawFailure($"program {n} of seed {seed}: {r.Message}\n{source}");
            }

            var before = new byte[(8 + results) * size];
            random.NextBytes(before);
            var right = (byte[])before.Clone();
            new Interpreter(module, right).Call("f", [[0]]);
            if (new Passes(module).Differs("f", before, [[0]], right, null) is { } wrong) throw new LawFailure($"program {n} of seed {seed}: {wrong}\n{source}");
            foreach (var tier in new[] { Tier.Low, Tier.Upper }) {
                tables += Rewrite.All(Selector.Passed(module, module.Functions[0], new(tier)).Body).Count(i => i is Ternary);
                if (tier == Tier.Upper && !Tier.UpperRuns) continue;
                using var native = Native.Load(module, ["f"], tier: tier);
                var got = (byte[])before.Clone();
                fixed (byte* p = got) native.Call("f", (nint)p);
                Assert.Bytes(right, got, $"program {n} of seed {seed}, the code for ISA {tier.Isa}\n{source}");
            }

            void Add(List<string> to, string what) {
                var name = $"%v{names++}";
                text.Append($" {name} = {what}\n");
                to.Add(name);
            }
            void Logic(int operations) {
                for (; operations > 0; operations--) {
                    // Late values are read more often, so that expressions grow deep.
                    string One() => vectors[^Math.Min(vectors.Count, 1 + random.Next(random.Next(1, vectors.Count + 1)))];
                    var op = new[] { "and", "or", "xor" }[random.Next(3)];
                    string Mask() => masks[random.Next(masks.Count)];
                    if (word == "u8" && random.Next(3) == 0) {
                        if (masks.Count == 0 || random.Next(3) == 0) Add(masks, $"lanes.eq {One()}, {One()}");
                        else if (random.Next(3) == 0) Add(masks, random.Next(3) == 0 ? $"not {Mask()}" : $"{op} {Mask()}, {Mask()}");
                        else Add(vectors, $"lanes.blend {Mask()}, {One()}, {One()}");
                        continue;
                    }
                    Add(vectors, random.Next(5) == 0 ? $"not {One()}" : scalars.Count > 0 && random.Next(6) == 0 ? $"{op} {One()}, {scalars[random.Next(scalars.Count)]}" : $"{op} {One()}, {One()}");
                }
            }
        }
        return (count, tables);
    }
}
