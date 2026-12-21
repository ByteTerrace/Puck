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
    // The mask's bits first, lowest first, then the source's: the mask decides where each source bit goes.
    static int MaskFirst(int lane, int i) => lane == 1 ? i : 64 + i;

    /// The module's code as the image links it, at one end.
    static MachineCode At(Module pir, Tier tier) => Linker.Compile(Inliner.Run(WorkedOut.In(Bodies.Linked(pir, Roots, _ => null)), Roots), Roots, false, tier: tier);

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
                var entry = code.Function(kernel).Offset; var size = code.Function(kernel).Size;
                var f = bits.Frozen.Functions.First(x => x.Name == fallback);
                Expect(Leaves.Judge($"{kernel} ({size} bytes) against Bits.{fallback}", f, bits.Callee, "Bits", narrow ? [u32, u32] : [], code.Text, entry, order: MaskFirst, met: met), Said.Proved);
                Expect(Leaves.Judge($"{kernel} against its own PIR", k.Frozen.Functions.First(x => x.Name == kernel), k.Callee, "Kernels", k.Ranges(kernel), code.Text, entry, order: MaskFirst), Said.Proved);
                var drawn = Drawn(code.Text, entry, kernel); if (drawn is not null) { bad++; Console.WriteLine($"  UNEXPECTED on the processor: {drawn}"); }
            }
        }
        var compared = met.Order().Sum(Cpus.Check);
        Console.WriteLine($"{met.Count} instructions met, compared with this processor at 4,000 states each: {compared} differ");
        bad += compared;

        if (caller) {
            Console.WriteLine("The caller, search, with place inlined:");
            foreach (var (end, code) in new[] { ("low", low), ("upper", upper) }) {
                var f = code.Function("search");
                Expect(Leaves.Judge($"search at the {end} end ({f.Size} bytes)", k.Frozen.Functions.First(x => x.Name == "search"), k.Callee, "Kernels", k.Ranges("search"), code.Text, f.Offset, order: (_, i) => i, budget: 256, most: 20_000_000), Said.Proved);
            }
        }

        if (plants) {
            Console.WriteLine("Plants, each must be called wrong and shown on the processor, or refused:");
            // The upper end with pext where pdep stands: VEX map 0F38, opcode F5, pp 3 (F2) made 2 (F3).
            var d = upper.Function("deposit64"); var text = (byte[])upper.Text.Clone();
            var at = Enumerable.Range(d.Offset, d.Size - 4).First(i => text[i] == 0xC4 && (text[i + 1] & 31) == 2 && text[i + 3] == 0xF5 && (text[i + 2] & 3) == 3);
            text[at + 2] = (byte)(text[at + 2] & ~3 | 2);
            bad += Planted("deposit64 at the upper end, pext for pdep", Leaves.Judge("deposit64, pext for pdep", bits.Frozen.Functions.First(x => x.Name == "deposited"), bits.Callee, "Bits", [], text, d.Offset, order: MaskFirst), text, d.Offset, "deposit64");
            // Each constant, displacement and condition of the low end's loops, one off or the other way.
            foreach (var (kernel, fallback) in new[] { ("deposit64", "deposited"), ("extract64", "extracted") }) {
                var g = low.Function(kernel); var f = bits.Frozen.Functions.First(x => x.Name == fallback); var parts = new List<Found>();
                Leaves.Judge(kernel, f, bits.Callee, "Bits", [], low.Text, g.Offset, parts, order: MaskFirst);
                var (n, wrong, refused, unknown, unchanged) = (0, 0, 0, 0, 0);
                foreach (var (what, bytes) in Judged.Plants(low.Text, [.. parts.Distinct()])) {
                    n++; var v = Leaves.Judge($"{kernel}, {what}", f, bits.Callee, "Bits", [], bytes, g.Offset, order: MaskFirst);
                    switch (v.Said) {
                        case Said.Proved: unchanged++; if (Drawn(bytes, g.Offset, kernel) is { } differ) { bad++; Console.WriteLine($"  SLIP: {what} is called right, but {differ}"); } break;
                        case Said.Wrong: wrong++; if (Shown(v, bytes, g.Offset, kernel) is not true) { bad++; Console.WriteLine($"  NOT SHOWN: {v}"); } break;
                        case Said.Refused: refused++; break;
                        default: unknown++; Console.WriteLine($"  unknown: {v}"); break;
                    }
                }
                Console.WriteLine($"  {kernel} at the low end: {n} planted: {wrong} called wrong and shown on the processor, {refused} refused, {unknown} unknown, {unchanged} change no answer (none differs on the processor)");
            }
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
        IEnumerable<ulong> Edges() { yield return 0; yield return ulong.MaxValue; yield return 0x5555555555555555; yield return 0xAAAAAAAAAAAAAAAA; for (var i = 0; i < 64; i++) { yield return 1UL << i; yield return ~(1UL << i); yield return (1UL << i) - 1; } }
        foreach (var x in Edges()) foreach (var m in Edges()) if (Check(x, m) is { } e) return e;
        for (var n = 0; n < 1_000_000; n++) if (Check((ulong)dice.NextInt64() ^ (ulong)dice.NextInt64() << 1, (ulong)dice.NextInt64() & (ulong)dice.NextInt64() << dice.Next(2)) is { } e) return e;
        return null;
        string? Check(ulong x, ulong m) {
            if (narrow) (x, m) = ((uint)x, (uint)m);
            var (got, want) = (f(x, m), Want(kernel, x, m));
            return got != want ? $"{kernel}({x:x}, {m:x}) gives {got:x} and not {want:x}" : null;
        }
    }
}
