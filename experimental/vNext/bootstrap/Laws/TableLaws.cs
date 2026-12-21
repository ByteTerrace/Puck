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
        Fewest();
        var (programs, tables) = Drawn(1, 400);
        Assert.True(tables > programs, $"{programs} drawn programs hold {tables} tables");
        Compiler.Plants.Now = Compiler.Plants.Exchanged;
        try {
            var caught = false;
            try {
                Drawn(1, 60);
            } catch (LawFailure) {
                caught = true;
            }
            Assert.True(caught || !Tier.UpperRuns, "planted: a `vpternlog` over its second input with the table of its first must give another result in some program");
        } finally {
            Compiler.Plants.Now = null;
        }
        Console.WriteLine($"x86/tables: 256 tables in 6 forms; {tables} tables in {programs} drawn programs{EndLaws.Unrun}");
    }

    public static void Sample(int seed) => Drawn(seed, 400);

    // ---- the instruction

    /// <summary>Checks encodings that are written out here by the rules of the Intel SDM (vol. 2, §2.7), and that what the assembler writes reads back as it was asked for.</summary>
    static void Written() {
        foreach (var (bytes, text) in new (string, string)[] {
            ("62F36D4825CBCA", "vpternlogd zmm1, zmm2, zmm3, 202"), ("62F3ED2825CB96", "vpternlogq ymm1, ymm2, ymm3, 150"), ("62536508257E0100", "vpternlogd xmm15, xmm3, xmmword ptr [r14 + 0x10], 0"),
            ("62F1FE486F4801", "vmovdqu64 zmm1, zmmword ptr [rax + 0x40]"), ("62F1FE487F8941000000", "vmovdqu64 zmmword ptr [rcx + 0x41], zmm1"), ("6251FD486FF9", "vmovdqa64 zmm15, zmm9"),
        }) {
            var code = Convert.FromHexString(bytes);
            var i = Instruction.Read(code, 0);
            Assert.Equal(text, Listing.Text(i, code), bytes);
            Assert.Equal(code.Length, i.Next, $"length of {bytes}");
        }
        Mem[] places = [new(Gpr.Rcx, 0), new(Gpr.Rbp, 0), new(Gpr.R13, 0, Gpr.Rax, 8), new(Gpr.Rsp, 128), new(Gpr.R12, -128 * 64), new(Gpr.Rdx, 127 * 64, Gpr.R9, 4), new(Gpr.Rbx, 128 * 64), new(Gpr.R15, 8), new(Gpr.Rsi, -48, Gpr.R14)];
        foreach (var size in new[] { 16, 32, 64 }) {
            foreach (var words in new[] { false, true }) {
                for (var n = 0; n < 256; n++) {
                    var (d, x, y, m) = ((Xmm)(n & 15), (Xmm)(n >> 4), (Xmm)((n * 7 + 3) & 15), places[n % places.Length]);
                    var a = new Assembler();
                    a.Ternary(d, x, y, (byte)n, size, words);
                    a.Ternary(d, x, m, (byte)n, size, words);
                    var code = a.Finish().Code;
                    var (one, two) = (Instruction.Read(code, 0), Instruction.Read(code, 7));
                    Assert.True(two.Next == code.Length && new[] { one, two }.All(i => i is { Map: 3, Opcode: 0x25, Prefix: 0x66, Evex: true, Vex: false } && i.Size == size && i.Wide == words && i.Reg == (int)d && i.First == (int)x && (byte)i.Immediate == n)
                        && one.Rm == (int)y && !one.Memory && two.Memory && two.Base == (int)m.Base && two.Index == (m.Index is { } k ? (int)k : -1) && two.Scale == m.Scale && two.Disp == m.Disp,
                        $"{Convert.ToHexString(code)} reads as {one} and {two}, and was written for {d}, {x}, {y} or {m}, table {n}, {size} bytes");
                    Assert.True(Listing.Knows(one) && Listing.Knows(two), $"{Convert.ToHexString(code)} has no name");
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
                        a.LoadFull(Xmm.X0, new Mem(at, 0));
                        a.LoadFull(Xmm.X1, new Mem(at, Room));
                        a.LoadFull(Xmm.X2, new Mem(at, 2 * Room + 1));
                        if (folded) a.Ternary(Xmm.X0, Xmm.X1, new Mem(at, 2 * Room + 1), (byte)table, size, words);
                        else a.Ternary(Xmm.X0, Xmm.X1, Xmm.X2, (byte)table, size, words);
                        a.MoveFull(Xmm.X3, Xmm.X0);
                        a.StoreFull(new Mem(at, From + table * Room), Xmm.X3);
                    }
                    a.ClearUppers();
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

    // ---- the choice

    /// <summary>Checks how many instructions are left of expressions whose fewest is known.</summary>
    static void Fewest() {
        foreach (var (what, body, results, count, table, word) in new (string, string, string, int, byte?, string)[] {
            ("a select by a mask", "%x = and %m, %a\n %n = not %m\n %y = and %n, %b\n %r = or %x, %y", "r", 1, null, "u64"),
            ("the same by xor", "%x = xor %a, %b\n %y = and %x, %m\n %r = xor %y, %b", "r", 1, null, "u64"),
            ("a majority", "%x = and %a, %b\n %y = or %a, %b\n %z = and %y, %m\n %r = or %x, %z", "r", 1, 0xE8, "u64"),
            ("a full adder", "%x = xor %a, %b\n %r = xor %x, %m\n %y = and %a, %b\n %z = and %x, %m\n %s = or %y, %z", "r s", 2, null, "u64"),
            ("xor of three", "%x = xor %a, %b\n %r = xor %x, %m", "r", 1, 0x96, "u64"),
            ("not", "%r = not %a", "r", 1, 0x0F, "u64"),
            ("one operation", "%r = and %a, %b", "r", 1, null, "u64"),
            ("two pairs", "%x = xor %a, %b\n %y = xor %m, %d\n %r = or %x, %y", "r", 2, null, "u64"),
            ("xor of five", "%x = xor %a, %b\n %y = xor %m, %d\n %z = xor %x, %y\n %r = xor %z, %e", "r", 2, null, "u64"),
            ("and of seven, some inverted", "%n = not %a\n %x = and %n, %b\n %y = and %m, %d\n %o = not %e\n %z = and %o, %g\n %u = and %x, %y\n %v = and %z, %h\n %r = and %u, %v", "r", 3, null, "u64"),
            ("a value that is stored and read", "%x = and %a, %b\n %y = or %x, %m\n %r = xor %y, %d", "r x", 2, null, "u64"),
            // A mask has whole lanes, so a blend is a select by bits, and `lanes.eq` itself is no logic.
            ("a blend of a pair", "%x = lanes.eq %a, %b\n %y = and %m, %d\n %r = lanes.blend %x, %y, %d", "r", 1, null, "u8"),
            ("a blend by either of two masks", "%x = lanes.eq %a, %b\n %y = lanes.eq %m, %d\n %z = or %x, %y\n %r = lanes.blend %z, %a, %e", "r", 2, null, "u8"),
            ("a blend by a mask turned over", "%o = const u8x32 (ONES)\n %x = lanes.eq %a, %b\n %y = xor %x, %o\n %r = lanes.blend %y, %a, %b", "r", 1, null, "u8"),
            ("a blend alone", "%x = lanes.eq %a, %b\n %r = lanes.blend %x, %m, %d", "r", 1, null, "u8"),
        }) {
            var f = Parser.Parse(Program(word, body.Replace("ONES", string.Join(", ", Enumerable.Repeat("255", 32)), StringComparison.Ordinal), results)).Functions[0];
            var made = Rewrite.All(Compiler.Tables.Run(f, new Asking(Tier.Upper)).Body).Where(i => i is Ternary or Unary { Op: UnaryOp.Not } or Binary or BlendLanes).ToList();
            Assert.Equal(count, made.Count, $"instructions of {what}:\n{string.Join('\n', made)}\n");
            Assert.True(table is null || made is [Ternary t] && t.Table == table, $"the table of {what} is {table}, and the pass made {made[0]}");
            var low = new Asking(Tier.Low);
            Assert.True(ReferenceEquals(f, Compiler.Tables.Run(f, low)) && low.Asked == made.Any(i => i is Ternary), $"{what}: the baseline target keeps what was written, and the pass asks only where it would change something");
        }
        // An expression past the limit is cut, and both parts are covered: 200 inputs in turn need 100 tables, and one or two more for the cuts.
        var chain = string.Join("\n ", Enumerable.Range(0, 200).Select(k => $"%{(k == 199 ? "r" : $"c{k}")} = xor %{(k == 0 ? "a" : $"c{k - 1}")}, %x{k}"));
        var far = Parser.Parse(Program("u64", string.Join("\n ", Enumerable.Range(0, 200).Select(k => $"%x{k} = load u64x4, %p + {k * 32}")) + "\n " + chain, "r")).Functions[0];
        var left = Rewrite.All(Compiler.Tables.Run(far, new Asking(Tier.Upper)).Body).Count(i => i is Ternary or Binary);
        Assert.True(left is >= 100 and <= 104, $"a chain of 200 needs {left} instructions");
        // Trees over inputs that all differ, against the fewest that an exhaustive search finds.
        var random = new Random(3);
        for (var n = 0; n < 400; n++) {
            var inputs = random.Next(2, 9);
            var (text, open, made) = (new StringBuilder(), Enumerable.Range(0, inputs).Select(k => (Name: "abmdeghi"[k].ToString(), Tree: new Tree(false, []), Inverted: false)).ToList(), 0);
            while (open.Count > 1) {
                var (x, y, op) = (Take(), Take(), random.Next(3));
                if (random.Next(3) == 0) {
                    text.Append($"%n{made} = not %{x.Name}\n ");
                    x = ($"n{made}", x.Tree, !x.Inverted);
                }
                var result = open.Count == 0 ? "r" : $"t{made}";
                text.Append($"%{result} = {new[] { "and", "or", "xor" }[op]} %{x.Name}, %{y.Name}\n ");
                // An `or` is an `and` of what is turned over, itself turned over. A group takes in a child of its kind.
                List<Tree> of = [];
                foreach (var one in new[] { x, y }) {
                    if (one.Tree.Of.Count > 0 && one.Tree.Xor == (op == 2) && (op == 2 || one.Inverted == (op == 1))) of.AddRange(one.Tree.Of); else of.Add(one.Tree);
                }
                open.Add((result, new(op == 2, of), op == 1));
                made++;
            }
            var f = Parser.Parse(Program("u32", text.ToString().TrimEnd(), "r")).Functions[0];
            var count = Rewrite.All(Compiler.Tables.Run(f, new Asking(Tier.Upper)).Body).Count(i => i is Ternary or Unary { Op: UnaryOp.Not } or Binary);
            Assert.Equal(1 + Least(open[0].Tree, 3), count, $"tables for {inputs} inputs:\n{text}\n");

            (string Name, Tree Tree, bool Inverted) Take() {
                var at = random.Next(open.Count);
                var one = open[at];
                open.RemoveAt(at);
                return one;
            }
        }
    }

    /// <summary>An input, or a group of terms that are all anded or all xored. What is turned over costs nothing, so it is left out.</summary>
    sealed record Tree(bool Xor, List<Tree> Of);

    /// <summary>The fewest whole tables under a table that takes <paramref name="t"/> in through at most <paramref name="room"/> inputs, over every way to split its groups.</summary>
    static int Least(Tree t, int room) {
        if (t.Of.Count == 0) return 0;
        var known = new Dictionary<(int, int), int>();
        return Split((1 << t.Of.Count) - 1, room);

        // The terms in `flags` through at most `left` inputs, not as one table of their own.
        int Split(int set, int left) {
            if (known.TryGetValue((set, left), out var had)) return had;
            var best = BitOperations.IsPow2(set) ? Least(t.Of[BitOperations.Log2((uint)set)], left) : 1000;
            for (var part = set - 1 & set; part > 0 && part != set; part = part - 1 & set) {
                for (var k = 1; k < left; k++) best = Math.Min(best, Whole(part, k) + Whole(set & ~part, left - k));
            }
            return known[(set, left)] = best;
        }
        int Whole(int set, int left) => Math.Min(Split(set, left), 1 + Split(set, 3));
    }

    /// <summary>A function of eight vectors in memory, `a` to `i`, that stores its results after them.</summary>
    static string Program(string word, string body, string results) {
        var (size, type) = Vector(word);
        var text = new StringBuilder("module t\nfn @f(%p: ptr) -> () effect node {\n");
        foreach (var (name, k) in "abmdeghi".Select((c, k) => (c, k))) text.Append($" %{name} = load {type}, %p + {k * size}\n");
        text.Append(' ').Append(body).Append('\n');
        foreach (var (name, k) in results.Split(' ').Select((r, k) => (r, k))) text.Append($" store %{name}, %p + {(8 + k) * size}\n");
        return text.Append(" return\n}\n").ToString();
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
