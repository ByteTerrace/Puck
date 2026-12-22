using System.Diagnostics;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

// Differential tests for the SPIR-V back end (spec/pir.md §6).
// Generates `GpuPrograms` (random shader functions) and `GpuForms` (single instructions).
// Compares emitted SPIR-V intervals and device pixels (with `NoContraction`) separately against `GpuMeaning`.
// An interpreter mismatch can come from emission or either model. Agreement still leaves the device run,
// inputs, harness, and shared precision assumptions to verify. `spirv-val` is optional and checks structure.
// Skips interpreted comparisons above 16 paths per stage. Excludes textures and `discard`.
public static class GpuValueLaws {
    const int Columns = 64, Rows = 16, Programs = 32, Cases = Columns * Rows / Programs;

    // The programs of one module with inputs, push constants, and compiled SPIR-V stages.
    sealed class Trial {
        public Module Module { get; }
        public bool InVertex { get; }
        public byte[] Vertex { get; }
        public byte[] Fragment { get; }
        public byte[] Push { get; } = new byte[64];
        public byte[] Instances { get; }
        readonly IReadOnlyList<(int Number, string Text)> programs;

        Trial(IReadOnlyList<(int Number, string Text)> programs, bool inVertex) {
            (this.programs, InVertex) = (programs, inVertex);
            Module = Parser.Parse(GpuPrograms.Module(programs, inVertex, Columns, Rows));
            (Vertex, Fragment) = (Front.Shader(Module, "place"), Front.Shader(Module, "show"));
            Instances = new byte[Columns * Rows * GpuLaws.Stride];
        }

        // Rebuilds one program alone using all operand sets assigned to it in the batch.
        public Trial Alone(int number, string text) {
            var alone = new Trial([(number, text)], InVertex);
            Push.CopyTo(alone.Push, 0);
            var mine = Enumerable.Range(0, Columns * Rows).Where(i => Number(i) == number).ToList();
            for (var i = 0; i < Columns * Rows; i++) {
                Instances.AsSpan((mine[i % mine.Count] * GpuLaws.Stride) + 4, GpuLaws.Stride - 4).CopyTo(alone.Instances.AsSpan((i * GpuLaws.Stride) + 4));
            }
            return alone;
        }

        public string Source(int number) => programs.First(p => p.Number == number).Text;

        public Trial(IReadOnlyList<(int Number, string Text)> programs, int seed, bool inVertex) : this(programs, inVertex) {
            var rng = new Random(seed);
            void Put(int at, uint word) => BitConverter.GetBytes(word).CopyTo(Push, at);
            void Real(int at, float f) => Put(at, BitConverter.SingleToUInt32Bits(f));
            foreach (var at in new[] { 0, 8, 12 }) Real(at, MathF.ScaleB(rng.Next(-1 << 20, 1 << 20), rng.Next(-24, 3)));
            foreach (var at in new[] { 16, 20, 24, 28 }) Put(at, GpuPrograms.Word(rng));
            for (var lane = 0; lane < 4; lane++) {
                Real(32 + (4 * lane), MathF.ScaleB(1, rng.Next(-23, 1)));  // exact scale factor for 24-bit significand
                Real(48 + (4 * lane), MathF.ScaleB(rng.Next(2) == 0 ? 1 : -1, rng.Next(-4, 5)));
            }
            for (var i = 0; i < Columns * Rows; i++) {
                BitConverter.GetBytes(i % programs.Count).CopyTo(Instances, i * GpuLaws.Stride);
                var words = new uint[12];
                for (var w = 0; w < words.Length; w++) {
                    words[w] = w > 0 && rng.Next(4) == 0 ? words[rng.Next(w)] + (uint)(rng.Next(6) == 0 ? 1 : 0) : GpuPrograms.Word(rng);  // bias toward equal and adjacent operands
                }
                if (i % Programs == 0 && i / Programs < 4) {
                    // Half steps on either side of zero with both parities.
                    var raw = new long[] { 1, -1, 3, -3 }[i / Programs];
                    (words[0], words[1], words[4], words[5]) = ((uint)raw, (uint)(raw >> 32), 32768u, 0u);
                }
                if (i % Programs == 2 && i / Programs >= Cases - 2) {
                    // Two non-overflowing u64 sums from the 4070, with and without a low-word carry.
                    (words[0], words[1], words[4], words[5]) = i / Programs == Cases - 2
                        ? (16u, 2086946829u, 512u, 85921594u)
                        : (uint.MaxValue, 1048575u, 2147483649u, 54428495u);
                }
                System.Buffer.BlockCopy(words, 0, Instances, (i * GpuLaws.Stride) + 16, 48);
            }
        }

        uint[] Operands(int instance) {
            var words = new uint[16];
            System.Buffer.BlockCopy(Instances, instance * GpuLaws.Stride, words, 0, 64);
            return words;
        }

        static May[] Lanes(PType t, ReadOnlySpan<uint> words) {
            var lanes = new May[t.Lanes];
            for (var i = 0; i < lanes.Length; i++) lanes[i] = May.FromBits(t, words[i]);
            return lanes;
        }

        static readonly PType Words = PType.Vec(Kind.U32, 4), Integers = PType.Vec(Kind.I32, 4), Reals = PType.Vec(Kind.Float32, 4);
        public static readonly PType[] Results = [Words, Integers, Reals];

        public int Number(int instance) => programs[instance % programs.Count].Number;

        May[] Pushed(int at, PType t) => [.. Enumerable.Range(0, t.Lanes).Select(i => May.FromBits(t, BitConverter.ToUInt32(Push, at + (4 * i))))];

        // Evaluates the instance's program in GpuMeaning; vertex-stage floats are not exported to fragment.
        public May[][] Meaning(int instance) {
            var w = Operands(instance);
            var c = Lanes(Integers, w.AsSpan(12));
            var (scale, turn) = (Pushed(32, Reals), Pushed(48, Reals));
            May[] d = [.. c.Select((x, i) => May.Real32((int)x.Whole >> 8) * scale[i] * turn[i])];
            var results = new GpuMeaning(Module).Call($"p{Number(instance)}", [Lanes(Words, w.AsSpan(4)), Lanes(Words, w.AsSpan(8)), c, d,
                Pushed(0, PType.Float32), Pushed(8, PType.Vec(Kind.Float32, 2)), Pushed(16, PType.Vec(Kind.U32, 3)), Pushed(28, PType.I32)]);
            return InVertex ? [results[0], results[1], [.. Enumerable.Repeat(May.Exactly(0), 4)]] : results;
        }

        SpirVMeaning? vertex, fragment;

        // Check x and y for one corner per instance (interval overlaps expected ±1e-4), then interpret the fragment.
        public May[][]? Emitted(int instance) {
            (vertex, fragment) = (vertex ?? new(Vertex), fragment ?? new(Fragment));
            var w = Operands(instance);
            Dictionary<uint, May[]> inputs = new() { [0] = [May.Of(w[0])], [1] = Lanes(Words, w.AsSpan(4)), [2] = Lanes(Words, w.AsSpan(8)), [3] = Lanes(Integers, w.AsSpan(12)) };
            var placed = vertex.Run(new(inputs, new() { [42] = [May.Of(instance % 3)], [43] = [May.Of(instance)] }, Push));
            if (placed is null) return null;
            var position = placed[uint.MaxValue];
            (double X, double Y) corner = (instance % 3) switch { 0 => (0.1, 0.1), 1 => (0.9, 0.3), _ => (0.3, 0.9) };
            foreach (var (got, want) in new[] { (position[0], ((instance % Columns) + corner.X) / (Columns / 2) - 1), (position[1], ((instance / Columns) + corner.Y) / (Rows / 2) - 1) }) {
                Assert.True(got.Known && got.Low <= want + 1e-4 && got.High >= want - 1e-4, $"instance {instance}, corner {instance % 3}: expected NDC interval overlapping {want} ±1e-4, got {got}");
            }
            var shown = fragment.Run(new(placed, [], Push));
            return shown is null ? null : [shown[0], shown[1], shown[2]];
        }

        public string Case(int instance) {
            var w = Operands(instance);
            return $"a = ({string.Join(", ", w[4..8])}), b = ({string.Join(", ", w[8..12])}), c = ({string.Join(", ", w[12..16].Select(x => (int)x))}), push {Convert.ToHexString(Push)}";
        }
    }

    static Trial Make(int seed, int batch) =>
        new([.. Enumerable.Range(batch * Programs, Programs).Select(n => (n, n % Programs < 4 ? GpuPrograms.Wide(n) : GpuPrograms.Program(seed, n)))], (seed * 7919) + batch, batch % 4 == 3);

    // Tracks fraction of known lanes and float32 interval width distribution.
    sealed class Reach {
        readonly long[] lanes = new long[3], known = new long[3];
        readonly List<long> widths = [];

        public void Add(May[][] results) {
            for (var r = 0; r < 3; r++) {
                foreach (var m in results[r]) {
                    lanes[r]++;
                    known[r] += m.Known ? 1 : 0;
                    if (r == 2 && m.Known) widths.Add(m.Width);
                }
            }
        }

        public override string ToString() {
            widths.Sort();
            return $"known: {100.0 * (known[0] + known[1]) / Math.Max(1, lanes[0] + lanes[1]):0.0}% of {lanes[0] + lanes[1]} whole lanes, {100.0 * known[2] / Math.Max(1, lanes[2]):0.0}% of {lanes[2]} float lanes, " +
                $"a known float one of {(widths.Count == 0 ? 0 : widths[widths.Count / 2])} in the median and {(widths.Count == 0 ? 0 : widths[widths.Count * 9 / 10])} at the 90th percentile";
        }
    }

    static string? Differs(May[][] want, May[][] got) {
        for (var r = 0; r < 3; r++) {
            for (var lane = 0; lane < 4; lane++) {
                if (!got[r][lane].Within(want[r][lane])) return $"result {r}, lane {lane} is {want[r][lane]}, and the emitted SPIR-V says {got[r][lane]}";
            }
        }
        return null;
    }

    // Find undefined execution or a result outside PIR bounds. Skip instances exceeding the SPIR-V path cap.
    static (int Instance, string How)? FirstWrong(Trial t, Reach? reach = null) {
        for (var i = 0; i < Columns * Rows; i++) {
            try {
                var want = t.Meaning(i);
                reach?.Add(want);
                if (t.Emitted(i) is { } got && Differs(want, got) is { } how) return (i, how);
            } catch (SpirVMeaning.Undefined u) {
                return (i, $"the emitted SPIR-V has no meaning: {u.Message}");
            }
        }
        return null;
    }

    // Runs batches on a Vulkan 1.3 device (with NoContraction added) and reports the first mismatch per batch.
    static ((int Instance, string How)?[] Wrong, string Device) FirstWrongOnDevice(IReadOnlyList<Trial> trials, bool checkKernels = false) {
        var (pixels, device, computed) = GpuLaws.Values([.. trials.Select(t => new GpuLaws.Batch(SpirVMeaning.Precise(t.Vertex), SpirVMeaning.Precise(t.Fragment), t.Push, t.Instances))], Columns, Rows, checkKernels);
        var wrong = trials.Select((t, b) => Wrong(t, pixels[b])).ToArray();
        if (computed is not null && wrong.All(w => w is null)) GpuLaws.CheckElements(computed);
        return (wrong, device);
    }

    static (int Instance, string How)? Wrong(Trial t, byte[][] pixels) {
        for (var i = 0; i < Columns * Rows; i++) {
            var want = t.Meaning(i);
            for (var r = 0; r < 3; r++) {
                for (var lane = 0; lane < 4; lane++) {
                    var bits = BitConverter.ToUInt32(pixels[r], (i * GpuLaws.Texel) + (4 * lane));
                    if (!want[r][lane].Allows(Trial.Results[r], bits)) {
                        return (i, $"result {r}, lane {lane} is {want[r][lane]}, and the device gives {May.FromBits(Trial.Results[r], bits)} (0x{bits:x8})");
                    }
                }
            }
        }
        return null;
    }

    // Try to reproduce the failure alone, then reduce while any operand set still fails.
    static string Least(Trial t, (int Instance, string How) wrong, Func<Trial, (int Instance, string How)?> first) {
        var number = t.Number(wrong.Instance);
        (Trial Trial, (int Instance, string How) Wrong)? Try(string text) {
            try {
                var alone = t.Alone(number, text);
                return first(alone) is { } w ? (alone, w) : null;
            } catch (Formats.Refusal) {
                return null;  // the candidate was refused
            }
        }
        var whole = t.Source(number);
        if (Try(whole) is null) {
            return $"{wrong.How}, but the failure did not reproduce in isolation\n{t.Case(wrong.Instance)}\n{whole}";
        }
        var least = X64Programs.Reduce(whole, text => Try(text) is not null);
        var (alone, how) = Try(least)!.Value;
        return $"{how.How}\n{alone.Case(how.Instance)}\n{least}";
    }

    public static void EmittedValues() {
        var trials = Judged(5, 4);
        GpuLaws.EmittedKernels();
        if (SpirvVal.Tool is null) {
            Console.WriteLine("spirv/values: spirv-val unavailable; skipping validation");
            return;
        }
        // Night Shift exercises both storage bindings in the same stage.
        var worlds = new Puck.Compiler.Session().Compile([.. MappedModules.Sources("worlds/slice"), .. MappedModules.Sources("worlds/shoal")], true).Products.Select(p => p.Value);
        var night = new Puck.Compiler.Session().Compile(MappedModules.Sources("worlds/nightshift"), true);
        Assert.True(night.Succeeded, string.Join('\n', night.Diagnostics));
        byte[][] shaders = [.. trials.SelectMany(t => new[] { t.Vertex, t.Fragment }), .. worlds.Concat(night.Products.Select(p => p.Value)).Where(b => b.AsSpan().StartsWith("\x03\x02\x23\x07"u8))];
        Parallel.ForEach(shaders, b => SpirvVal.Check(b));
        Console.WriteLine($"spirv/values: {shaders.Length} shaders passed spirv-val");
    }

    // Checks emitted SPIR-V against GpuMeaning for batches generated from seed.
    internal static int Emitted(int seed, int batches) => Judged(seed, batches).Count;
    static List<Trial> Judged(int seed, int batches) {
        var (reach, trials) = (new Reach(), new List<Trial>());
        for (var b = 0; b < batches; b++) {
            var t = Make(seed, b);
            trials.Add(t);
            if (FirstWrong(t, reach) is { } wrong) {
                throw new LawFailure($"program {t.Number(wrong.Instance)} of seed {seed}: {Least(t, wrong, x => FirstWrong(x))}");
            }
        }
        Console.WriteLine($"spirv/values: {batches * Programs} programs (seed {seed}), {Cases} cases each; {reach}");
        return trials;
    }

    public static void DeviceValues() => OnDevice(5, 8);

    // On a device mismatch, report whether the same batch also fails the interpreted comparison.
    public static void OnDevice(int seed, int batches) {
        var clock = Stopwatch.StartNew();
        var trials = Enumerable.Range(0, batches).Select(b => Make(seed, b)).ToList();
        var made = clock.ElapsedMilliseconds;
        var (wrong, device) = FirstWrongOnDevice(trials, true);
        for (var b = 0; b < batches; b++) {
            if (wrong[b] is { } w) {
                var t = trials[b];
                var whose = FirstWrong(t) is { } ours ? $"SPIR-V interpretation also failed in this batch: {ours.How}" : $"no mismatch found in the interpreted cases of this batch";
                throw new LawFailure($"program {t.Number(w.Instance)} of seed {seed} on {device}; {whose}: {Least(t, w, x => FirstWrongOnDevice([x]).Wrong[0])}");
            }
        }
        Console.WriteLine($"gpu/values: {batches * Programs} programs (seed {seed}), {Cases} cases each on {device}: generated in {made} ms, run and checked in {clock.ElapsedMilliseconds - made} ms");
    }

    static List<Trial> Forms() => [.. GpuForms.Standing.Programs.Chunk(Programs).Select((p, b) => new Trial(p, 101 + b, false))];

    // Compare the accepted GpuForms templates in SpirVMeaning against GpuMeaning on sampled operands.
    public static void EmittedForms() {
        foreach (var t in Forms()) {
            if (FirstWrong(t) is { } wrong) {
                throw new LawFailure($"{GpuForms.Standing.Names[t.Number(wrong.Instance)]}: {wrong.How}\n{t.Case(wrong.Instance)}\n{t.Source(t.Number(wrong.Instance))}");
            }
        }
        Console.WriteLine($"spirv/forms: {GpuForms.Standing.Programs.Count} forms checked; {GpuForms.Standing.Refused.Count} verifier-accepted gpu forms rejected by target 1: {string.Join(", ", GpuForms.Standing.Refused.GroupBy(n => n.Split(' ')[0]).Select(g => $"{g.Count()} {g.Key}"))}");
    }
}
