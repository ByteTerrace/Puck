using System.Diagnostics; using System.Numerics; using System.Runtime.Intrinsics.X86; using Puck.Compiler; using Puck.Compiler.X64; using Puck.Formats; using Puck.Pir;
// `bits deposits [plants] [caller]`: deposit and extract as the compiler links them at each end (the low end's loop over the
// mask's set bits, the upper end's pdep and pext), against one frozen fallback PIR for every input: std's plain loops
// Bits.deposited and Bits.extracted, one bit at a time. Each kernel is also judged against its own frozen PIR, whose
// `bits.deposit` Meaning.cs reads from the spec; with both proved, that reading equals std's loop. `caller` judges a
// search over 256 placements that inlines one deposit.
public static class Kernels {
    public const string Source = """
        /// Deposit and extract alone, and a caller that inlines one.
        module Kernels

        /// Deposits the low bits of `x` at the set bits of `mask`.
        export fn deposit64(x: u64, mask: u64) -> u64 { return deposit(x, mask) }

        /// Gathers the bits of `x` under `mask` low.
        export fn extract64(x: u64, mask: u64) -> u64 { return extract(x, mask) }

        /// Deposits in 32 bits.
        export fn deposit32(x: u32, mask: u32) -> u32 { return deposit(x, mask) }

        /// Extracts in 32 bits.
        export fn extract32(x: u32, mask: u32) -> u32 { return extract(x, mask) }

        fn place(x: u64, mask: u64) -> u64 { return deposit(x, mask) }

        /// Returns the first of 256 placements of a counter under `mask` that sets four bits, no two beside each other, or zero.
        export fn search(mask: u64) -> u64 {
          for i in 0..256 {
            let p = place(x = u64(i), mask = mask)
            if popcount(p) == 4 and (p & (p >> 1)) == 0 { return p }
          }
          return 0
        }

        """;
    static readonly string[] Roots = ["deposit64", "extract64", "deposit32", "extract32", "search"];
    // Deposit: the mask's bits first, lowest first, then the source's: the mask decides which source bit lands at each place.
    // Extract: each mask bit just above the source bit beside it, so that "the source bit under the k-th set bit" is read in one
    // walk. With the mask all first, a result's "any bit set" (ZF after `or`) must remember which places were chosen.
    static int MaskFirst(int lane, int i) => lane == 1 ? i : 64 + i;
    static int Beside(int lane, int i) => 2 * i + (lane == 1 ? 0 : 1);
    static Func<int, int, int> Order(string kernel) => kernel.StartsWith("extract", StringComparison.Ordinal) ? Beside : MaskFirst;

    /// The module's code as the image links it, at one end.
    static MachineCode At(Module pir, Tier tier) => Linker.Compile(Inliner.Run(WorkedOut.In(Bodies.Linked(pir, Roots, _ => null)), Roots), Roots, false, tier: tier);

    /// The nodes each reading of deposit and extract makes alone, mask bits first: Meaning's one-hot count against the model's binary one.
    public static void Sizes() {
        foreach (var w in new[] { 32, 64 }) foreach (var extracts in new[] { false, true }) {
            var b = new Bdd { Most = 50_000_000 }; var x = Enumerable.Range(0, w).Select(i => b.Bit(64 + i)).ToArray(); var m = Enumerable.Range(0, w).Select(i => b.Bit(i)).ToArray();
            var watch = Stopwatch.StartNew(); var meaning = new Meaning(b, (_, _) => null, "Sizes").Scatter(x, m, extracts); var (one, t1) = (b.Count, watch.ElapsedMilliseconds);
            var b2 = new Bdd { Most = 50_000_000 }; var x2 = Enumerable.Range(0, w).Select(i => b2.Bit(64 + i)).ToArray(); var m2 = Enumerable.Range(0, w).Select(i => b2.Bit(i)).ToArray();
            watch.Restart(); var model = new Machine(b2, (_, _, _) => throw new Refused("no products")).Scatter(x2, m2, !extracts); var (two, t2) = (b2.Count, watch.ElapsedMilliseconds);
            Console.WriteLine($"{(extracts ? "extract" : "deposit")} {w}: meaning {one} nodes made in {t1} ms, {b.Size(meaning)} in the result; model {two} nodes made in {t2} ms, {b2.Size(model)} in the result");
        }
    }

    /// Prints the frozen PIR the judge holds the bytes to.
    public static void Pir(string dir) => Console.WriteLine(Printer.Print(Pilot.Compile(dir, Source)["Kernels"].Frozen));

    /// Prints each kernel's code at both ends, one instruction a line.
    public static void List(string dir, string only) {
        var k = Pilot.Compile(dir, Source)["Kernels"];
        foreach (var (end, code) in new[] { ("low", At(k.Product.Pir!, Tier.Low)), ("upper", At(k.Product.Pir!, Tier.Upper)) }) {
            var f = code.Function(only); Console.WriteLine($"{only} at the {end} end, {f.Size} bytes:");
            for (var at = f.Offset; at < f.Offset + f.Size;) { var i = Instruction.Read(code.Text, at); Console.WriteLine($"  {at,5} {at - f.Offset,4}  {Convert.ToHexString(code.Text, at, i.Next - at),-24} {Listing.Text(i, code.Text)}"); at = i.Next; }
        }
    }

    public static int Most = 4_000_000;
    public static string? Only;
    public static int Run(string dir, bool plants, bool caller) {
        if (!Bmi2.X64.IsSupported) { Console.WriteLine("This processor has no BMI2: nothing can be run against the model."); return 1; }
        var watch = Stopwatch.StartNew();
        var all = Pilot.Compile(dir, Source); var k = all["Kernels"]; var bits = all["Bits"]; var bad = 0;
        var low = At(k.Product.Pir!, Tier.Low); var upper = At(k.Product.Pir!, Tier.Upper);
        var same = low.Text.AsSpan().SequenceEqual(k.Code.Text);
        Console.WriteLine($"Compiled in {watch.Elapsed.TotalSeconds:0.0} s. The low end's text is the image's: {(same ? "yes" : "NO")}");
        if (!same) bad++;
        var met = new HashSet<string>(); var u32 = new Bounds(0, uint.MaxValue);
        void Expect(Verdict v, Said want) { if (v.Said != want) bad++; Console.WriteLine($"  {(v.Said == want ? "" : "UNEXPECTED ")}{v}"); }

        foreach (var (end, code) in new[] { ("low", low), ("upper", upper) }) {
            Console.WriteLine($"The {end} end:");
            foreach (var (kernel, fallback, narrow) in new[] { ("deposit64", "deposited", false), ("extract64", "extracted", false), ("deposit32", "deposited", true), ("extract32", "extracted", true) }) {
                if (Only is { } only && !kernel.StartsWith(only, StringComparison.Ordinal)) continue;
                var entry = code.Function(kernel).Offset; var size = code.Function(kernel).Size;
                var f = bits.Frozen.Functions.First(x => x.Name == fallback);
                Expect(Leaves.Judge($"{kernel} ({size} bytes) against Bits.{fallback}", f, bits.Callee, "Bits", narrow ? [u32, u32] : [], code.Text, entry, most: Most, order: Order(kernel), met: met), Said.Proved);
                Expect(Leaves.Judge($"{kernel} against its own PIR", k.Frozen.Functions.First(x => x.Name == kernel), k.Callee, "Kernels", k.Ranges(kernel), code.Text, entry, most: Most, order: Order(kernel)), Said.Proved);
                var drawn = Drawn(code.Text, entry, kernel); if (drawn is not null) { bad++; Console.WriteLine($"  UNEXPECTED on the processor: {drawn}"); }
            }
        }
        var compared = met.Order().Sum(Cpus.Check);
        Console.WriteLine($"{met.Count} instructions met, compared with this processor at 4,000 states each: {compared} differ");
        bad += compared;

        if (caller) {
            Console.WriteLine("The caller, search, with place inlined:");
            // 256 turns, each with up to 64 turns of the low end's loop: about 217,000 steps on the longest way.
            Machine.MostSteps = 400_000;
            foreach (var (end, code) in new[] { ("low", low), ("upper", upper) }) {
                var f = code.Function("search");
                Expect(Leaves.Judge($"search at the {end} end ({f.Size} bytes)", k.Frozen.Functions.First(x => x.Name == "search"), k.Callee, "Kernels", k.Ranges("search"), code.Text, f.Offset, order: (_, i) => i, budget: 256, most: Most), Said.Proved);
            }
            // One plant at each end: pext for the inlined pdep at the upper end; at the low end the inlined loop's step of the
            // source's place, `add rdx, 1`, made 2. Each must be called wrong, and its witness must be wrong on the processor too.
            foreach (var (end, code, find, change) in new (string, MachineCode, byte[], Action<byte[], int>)[] {
                ("upper", upper, [0xF5], (t, at) => t[at - 1] ^= 1), ("low", low, [0x48, 0x83, 0xC2, 0x01], (t, at) => t[at + 3] = 2) }) {
                var f = code.Function("search"); var text = (byte[])code.Text.Clone();
                var at = Enumerable.Range(f.Offset, f.Size - find.Length).First(i => text.AsSpan(i, find.Length).SequenceEqual(find) && (find.Length > 1 || text[i - 3] == 0xC4));
                change(text, at);
                var v = Leaves.Judge($"search at the {end} end, planted", k.Frozen.Functions.First(x => x.Name == "search"), k.Callee, "Kernels", k.Ranges("search"), text, f.Offset, order: (_, i) => i, budget: 256, most: Most);
                var witness = System.Text.RegularExpressions.Regex.Match(v.Why, @"\(mask = (\d+)\)");
                var shown = witness.Success && Run(text, f.Offset, (ulong)BigInteger.Parse(witness.Groups[1].Value)) is var (got, want) && got != want;
                if (v.Said != Said.Wrong || !shown) bad++;
                Console.WriteLine($"  {(v.Said == Said.Wrong && shown ? "" : "UNEXPECTED ")}{v}{(shown ? "; the processor gives it too" : "")}");
            }
            Machine.MostSteps = 200_000;
        }

        if (plants) {
            Console.WriteLine("Plants, each must be called wrong and shown on the processor, or refused:");
            // The upper end with pext where pdep stands, and pdep where pext stands: VEX map 0F38, opcode F5, pp 3 (F2) and 2 (F3) swapped.
            // Mask first for both: pdep with the source beside the mask is exponential.
            foreach (var kernel in Roots[..4]) {
                var d = upper.Function(kernel); var text = (byte[])upper.Text.Clone();
                var at = Enumerable.Range(d.Offset, d.Size - 4).First(i => text[i] == 0xC4 && (text[i + 1] & 31) == 2 && text[i + 3] == 0xF5);
                text[at + 2] = (byte)(text[at + 2] ^ 1);
                var swapped = kernel.StartsWith("deposit", StringComparison.Ordinal) ? "pext for pdep" : "pdep for pext";
                bad += Planted($"{kernel} at the upper end, {swapped}", Leaves.Judge($"{kernel} at the upper end, {swapped}", k.Frozen.Functions.First(x => x.Name == kernel), k.Callee, "Kernels", k.Ranges(kernel), text, d.Offset, most: Most, order: MaskFirst), text, d.Offset, kernel);
            }
            // Each constant, displacement and condition of the low end's loops, one off or the other way, judged against the kernel's own
            // PIR (shown above to mean what Bits.deposited and Bits.extracted mean). A loop has at most 65 turns of a dozen steps, so a
            // way past 5,000 steps is a planted loop without an end. Only a wrong result is run on the processor: a planted stack
            // or register fault would take the judge down with it.
            Machine.MostSteps = 5_000; const int PlantMost = 8_000_000;
            foreach (var kernel in new[] { "deposit64", "extract64" }) {
                var g = low.Function(kernel); var f = k.Frozen.Functions.First(x => x.Name == kernel); var parts = new List<Found>();
                Leaves.Judge(kernel, f, k.Callee, "Kernels", k.Ranges(kernel), low.Text, g.Offset, parts, most: Most, order: Order(kernel));
                var (n, wrong, shown, refused, unknown, unchanged) = (0, 0, 0, 0, 0, 0);
                foreach (var (what, bytes) in Judged.Plants(low.Text, [.. parts.Distinct()])) {
                    n++; var v = Leaves.Judge($"{kernel}, {what}", f, k.Callee, "Kernels", k.Ranges(kernel), bytes, g.Offset, most: PlantMost, order: Order(kernel));
                    Console.WriteLine($"    {v}");
                    switch (v.Said) {
                        case Said.Proved: unchanged++; if (Drawn(bytes, g.Offset, kernel) is { } differ) { bad++; Console.WriteLine($"  SLIP: {what} is called right, but {differ}"); } break;
                        case Said.Wrong when v.Why.StartsWith("the result differs", StringComparison.Ordinal):
                            wrong++; if (Shown(v, bytes, g.Offset, kernel) is true) shown++; else { bad++; Console.WriteLine($"  NOT SHOWN: {v}"); } break;
                        case Said.Wrong: wrong++; break;
                        case Said.Refused: refused++; break;
                        default: unknown++; break;
                    }
                }
                Console.WriteLine($"  {kernel} at the low end: {n} planted: {wrong} called wrong ({shown} wrong results, each shown on the processor), {refused} refused, {unknown} unknown, {unchanged} change no answer (none differs on the processor)");
            }
            Machine.MostSteps = 200_000;
        }
        Console.WriteLine($"{(bad == 0 ? "all as expected" : $"{bad} UNEXPECTED")} in {watch.Elapsed.TotalSeconds:0.0} s");
        return bad;
    }

    static int Planted(string what, Verdict v, byte[] text, int entry, string kernel) {
        Console.WriteLine($"  {v}");
        if (v.Said != Said.Wrong) { Console.WriteLine($"  UNEXPECTED: {what} is not called wrong"); return 1; }
        if (Shown(v, text, entry, kernel) is false) { Console.WriteLine($"  NOT SHOWN: {what}"); return 1; }
        return 0;
    }

    // search on the processor, and as written with .NET's pdep.
    static unsafe (ulong Got, ulong Want) Run(byte[] text, int entry, ulong mask) {
        var want = 0UL;
        for (var i = 0UL; i < 256; i++) { var p = Bmi2.X64.ParallelBitDeposit(i, mask); if (BitOperations.PopCount(p) == 4 && (p & p >> 1) == 0) { want = p; break; } }
        return (Cpu.Enter(text, entry)(mask, 0), want);
    }

    // What the processor itself does: .NET's pdep and pext.
    static ulong Want(string kernel, ulong x, ulong m) => kernel switch {
        "deposit64" => Bmi2.X64.ParallelBitDeposit(x, m), "extract64" => Bmi2.X64.ParallelBitExtract(x, m),
        "deposit32" => Bmi2.ParallelBitDeposit((uint)x, (uint)m), _ => Bmi2.ParallelBitExtract((uint)x, (uint)m),
    };
    static bool Narrow(string kernel) => kernel.EndsWith("32", StringComparison.Ordinal);

    /// Whether the witness the judge names gives a wrong answer when the bytes run here (null if none was named).
    static unsafe bool? Shown(Verdict v, byte[] text, int entry, string kernel) {
        var m = System.Text.RegularExpressions.Regex.Match(v.Why, @"\(x = (\d+), mask = (\d+)\)");
        if (!m.Success) return null;
        var (x, mask) = ((ulong)BigInteger.Parse(m.Groups[1].Value), (ulong)BigInteger.Parse(m.Groups[2].Value));
        return Cpu.Enter(text, entry)(x, mask) != Want(kernel, x, mask);
    }

    /// The bytes on this processor against its own pdep and pext, at the edges and on drawn inputs: an answer that differs, or null.
    static unsafe string? Drawn(byte[] text, int entry, string kernel) {
        var f = Cpu.Enter(text, entry); var dice = new Random(11); var narrow = Narrow(kernel);
        // The edges, each against each, then drawn pairs with masks of every density.
        var inputs = Edges.SelectMany(x => Edges.Select(m => (x, m))).Concat(Enumerable.Range(0, 1_000_000).Select(_ =>
            ((ulong)dice.NextInt64() ^ (ulong)dice.NextInt64() << 1, (ulong)dice.NextInt64() & ((ulong)dice.NextInt64() | (ulong)-dice.Next(2)))));
        foreach (var (a, b) in inputs) {
            var (x, m) = narrow ? ((ulong)(uint)a, (ulong)(uint)b) : (a, b);
            var (got, want) = (f(x, m), Want(kernel, x, m));
            if (got != want) return $"{kernel}({x:x}, {m:x}) gives {got:x} and not {want:x}";
        }
        return null;
    }
    static readonly ulong[] Edges = [0, ulong.MaxValue, 0x5555555555555555, 0xAAAAAAAAAAAAAAAA, .. Enumerable.Range(0, 64).SelectMany(i => new[] { 1UL << i, ~(1UL << i), (1UL << i) - 1 })];
}
