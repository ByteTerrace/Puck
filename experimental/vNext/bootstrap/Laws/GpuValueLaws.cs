using System.Diagnostics;
using Puck.Formats;
using Puck.Pir;
using Puck.SpirV;

namespace Puck.Laws;

/// <summary>
/// The GPU back end judged by values (spec/pir.md §6), as the CPU's is. Random programs (<see cref="GpuPrograms"/>) have one meaning in PIR
/// (<see cref="GpuMeaning"/>); <c>spirv/values</c> asks the same of the words the back end wrote, with no device, and <c>gpu/values</c> of the
/// device that runs them. What differs in the first is ours. What agrees there and differs on the device is the device's.
/// </summary>
public static class GpuValueLaws {
    const int Columns = 64, Rows = 16, Programs = 32, Cases = Columns * Rows / Programs;

    /// <summary>The programs of one module with everything that runs or explains them.</summary>
    sealed class Trial {
        public string Text { get; }
        public Module Module { get; }
        public bool InVertex { get; }
        public byte[] Vertex { get; }
        public byte[] Fragment { get; }
        public byte[] Push { get; } = new byte[64];
        public byte[] Instances { get; }
        readonly IReadOnlyList<(int Number, string Text)> programs;

        Trial(IReadOnlyList<(int Number, string Text)> programs, bool inVertex) {
            (this.programs, InVertex) = (programs, inVertex);
            Text = GpuPrograms.Module(programs, inVertex, Columns, Rows);
            Module = Parser.Parse(Text);
            (Vertex, Fragment) = (Backend.Compile(Module, "place"), Backend.Compile(Module, "show"));
            Instances = new byte[Columns * Rows * GpuLaws.Stride];
        }

        /// <summary>One program alone, cut down or not, on every set of operands it had among the others.</summary>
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
            foreach (var at in new[] { 0, 8, 12 }) {
                Real(at, MathF.ScaleB(rng.Next(-1 << 20, 1 << 20), rng.Next(-24, 3)));
            }
            foreach (var at in new[] { 16, 20, 24, 28 }) {
                Put(at, GpuPrograms.Word(rng));
            }
            for (var lane = 0; lane < 4; lane++) {
                Real(32 + (4 * lane), MathF.ScaleB(1, rng.Next(-23, 1)));  // a power of two times 24 bits: exact
                Real(48 + (4 * lane), MathF.ScaleB(rng.Next(2) == 0 ? 1 : -1, rng.Next(-4, 5)));
            }
            for (var i = 0; i < Columns * Rows; i++) {
                BitConverter.GetBytes(i % programs.Count).CopyTo(Instances, i * GpuLaws.Stride);
                var words = new uint[12];
                for (var w = 0; w < words.Length; w++) {
                    words[w] = w > 0 && rng.Next(4) == 0 ? words[rng.Next(w)] + (uint)(rng.Next(6) == 0 ? 1 : 0) : GpuPrograms.Word(rng);  // equal and neighbouring operands
                }
                Buffer.BlockCopy(words, 0, Instances, (i * GpuLaws.Stride) + 16, 48);
            }
        }

        uint[] Operands(int instance) {
            var words = new uint[16];
            Buffer.BlockCopy(Instances, instance * GpuLaws.Stride, words, 0, 64);
            return words;
        }

        static May[] Lanes(PType t, ReadOnlySpan<uint> words) {
            var lanes = new May[t.Lanes];
            for (var i = 0; i < lanes.Length; i++) {
                lanes[i] = May.FromBits(t, words[i]);
            }
            return lanes;
        }

        static readonly PType Words = PType.Vec(Kind.U32, 4), Integers = PType.Vec(Kind.I32, 4), Reals = PType.Vec(Kind.F32, 4);
        public static readonly PType[] Results = [Words, Integers, Reals];

        public int Number(int instance) => programs[instance % programs.Count].Number;

        May[] Pushed(int at, PType t) => [.. Enumerable.Range(0, t.Lanes).Select(i => May.FromBits(t, BitConverter.ToUInt32(Push, at + (4 * i))))];

        /// <summary>What PIR says the instance's program gives. In the vertex stage its floats stay there.</summary>
        public May[][] Meaning(int instance, GpuMeaning? meaning = null) {
            var w = Operands(instance);
            var c = Lanes(Integers, w.AsSpan(12));
            var (scale, turn) = (Pushed(32, Reals), Pushed(48, Reals));
            May[] d = [.. c.Select((x, i) => May.Real32((int)x.Whole >> 8) * scale[i] * turn[i])];
            var results = (meaning ?? new GpuMeaning(Module)).Call($"p{Number(instance)}", [Lanes(Words, w.AsSpan(4)), Lanes(Words, w.AsSpan(8)), c, d,
                Pushed(0, PType.F32), Pushed(8, PType.Vec(Kind.F32, 2)), Pushed(16, PType.Vec(Kind.U32, 3)), Pushed(28, PType.I32)]);
            return InVertex ? [results[0], results[1], [.. Enumerable.Repeat(May.Exactly(0), 4)]] : results;
        }

        SpirVMeaning? vertex, fragment;

        /// <summary>What the emitted words say it gives, the vertex stage's outputs the fragment's inputs; and where the triangle's corners fall.</summary>
        public May[][]? Emitted(int instance) {
            (vertex, fragment) = (vertex ?? new(Vertex), fragment ?? new(Fragment));
            var w = Operands(instance);
            Dictionary<uint, May[]> inputs = new() { [0] = [May.Of(w[0])], [1] = Lanes(Words, w.AsSpan(4)), [2] = Lanes(Words, w.AsSpan(8)), [3] = Lanes(Integers, w.AsSpan(12)) };
            var placed = vertex.Run(new(inputs, new() { [42] = [May.Of(instance % 3)], [43] = [May.Of(instance)] }, Push));
            if (placed is null) {
                return null;
            }
            var position = placed[uint.MaxValue];
            (double X, double Y) corner = (instance % 3) switch { 0 => (0.1, 0.1), 1 => (0.9, 0.3), _ => (0.3, 0.9) };
            foreach (var (got, want) in new[] { (position[0], ((instance % Columns) + corner.X) / (Columns / 2) - 1), (position[1], ((instance / Columns) + corner.Y) / (Rows / 2) - 1) }) {
                Assert.True(got.Known && got.Low <= want + 1e-4 && got.High >= want - 1e-4, $"instance {instance}'s corner {instance % 3} falls at {want}: {got}");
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
        new([.. Enumerable.Range(batch * Programs, Programs).Select(n => (n, GpuPrograms.Program(seed, n)))], (seed * 7919) + batch, batch % 4 == 3);

    /// <summary>How much the reference says: lanes whose value is known, of all, and how many floats each known float may be.</summary>
    sealed class Reach {
        readonly long[] lanes = new long[3], known = new long[3];
        readonly List<long> widths = [];

        public void Add(May[][] results) {
            for (var r = 0; r < 3; r++) {
                foreach (var m in results[r]) {
                    lanes[r]++;
                    known[r] += m.Known ? 1 : 0;
                    if (r == 2 && m.Known) {
                        widths.Add(m.Width);
                    }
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
                if (!got[r][lane].Within(want[r][lane])) {
                    return $"result {r}, lane {lane} is {want[r][lane]}, and the emitted SPIR-V says {got[r][lane]}";
                }
            }
        }
        return null;
    }

    /// <summary>The first case, if any, where the emitted words mean something other than the PIR, and how.</summary>
    static (int Instance, string How)? FirstWrong(Trial t, Reach? reach = null) {
        for (var i = 0; i < Columns * Rows; i++) {
            try {
                var want = t.Meaning(i);
                reach?.Add(want);
                if (t.Emitted(i) is { } got && Differs(want, got) is { } how) {
                    return (i, how);
                }
            } catch (SpirVMeaning.Undefined u) {
                return (i, $"the emitted SPIR-V has no meaning: {u.Message}");
            }
        }
        return null;
    }

    /// <summary>The first case of each batch, if any, where the device gives what PIR does not allow.</summary>
    static ((int Instance, string How)?[] Wrong, string Device) FirstWrongOnDevice(IReadOnlyList<Trial> trials, bool asEmitted = false) {
        var (pixels, device) = GpuLaws.Values([.. trials.Select(t => new GpuLaws.Batch(asEmitted ? t.Vertex : SpirVMeaning.Precise(t.Vertex), asEmitted ? t.Fragment : SpirVMeaning.Precise(t.Fragment), t.Push, t.Instances))], Columns, Rows);
        return ([.. trials.Select((t, b) => Wrong(t, pixels[b]))], device);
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

    /// <summary>The failing program alone, with every line cut that the failure does without, and what it then gives.</summary>
    static string Least(Trial t, (int Instance, string How) wrong, Func<Trial, (int Instance, string How)?> first) {
        var number = t.Number(wrong.Instance);
        (Trial Trial, (int Instance, string How) Wrong)? Try(string text) {
            try {
                var alone = t.Alone(number, text);
                return first(alone) is { } w ? (alone, w) : null;
            } catch (Formats.Refusal) {
                return null;  // cut too far to be a program
            }
        }
        var whole = t.Source(number);
        if (Try(whole) is null) {
            return $"{wrong.How}, and the program alone gives what it should: what differs is how the programs lie together\n{t.Case(wrong.Instance)}\n{whole}";
        }
        var least = X64Programs.Reduce(whole, text => Try(text) is not null);
        var (alone, how) = Try(least)!.Value;
        return $"{how.How}\n{alone.Case(how.Instance)}\n{least}";
    }

    /// <summary>
    /// How many of the programs' instructions a wrong result of which would show: each gets its last bit wrong (or is half as much again)
    /// wherever it runs, and some case's promised result then has to differ from the true one's.
    /// </summary>
    static (int Shown, int All) Shows(int seed, int batch) {
        var t = Make(seed, batch);
        var all = t.Module.Functions.Where(f => f.Stage == Stage.None).SelectMany(f => Rewrite.All(f.Body)).Sum(i => i.Defines.Count());
        var shown = new HashSet<Value>(ReferenceEqualityComparer.Instance);
        // Until the first execution of an altered instruction both runs are identical. An instance
        // that never reaches it cannot show it. Count it in the denominator just the same.
        var reached = new HashSet<Instr>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < Columns * Rows; i++) {
            reached.Clear();
            var meaning = new GpuMeaning(t.Module) { Reached = reached };
            var truth = t.Meaning(i, meaning);
            bool Other(Instr step, Value value) {
                try {
                    meaning.Upset = (step, value.Name);
                    var wrong = t.Meaning(i, meaning);
                    return Enumerable.Range(0, 12).Any(k => truth[k / 4][k % 4] is { Known: true } a && wrong[k / 4][k % 4] is { Known: true } b && !a.Within(b) && !b.Within(a));
                } catch (Formats.Refusal) {
                    return true;  // a plain operation left its range
                }
            }
            foreach (var step in reached) {
                foreach (var v in step.Defines) {
                    if (!shown.Contains(v) && Other(step, v)) {
                        shown.Add(v);
                    }
                }
            }
        }
        return (shown.Count, all);
    }

    /// <summary>
    /// The generator's programs show what goes wrong in them: a wrong value that no output sees is one that no law judges. One batch of programs,
    /// since each is run again for every instruction in it.
    /// </summary>
    [Law("spirv/values-shown", Slow = true, Most = Judging)]
    public static void Shown() {
        var (shown, all) = Shows(5, 0);
        Console.WriteLine($"spirv/values-shown: a wrong result of {shown} of {all} instructions shows ({100.0 * shown / all:0.0}%)");
        Assert.True(2 * shown > all, $"more than half of the instructions would show a wrong result: {shown} of {all}");
    }

    /// <summary>What judging a batch may take, in MiB: a value of the reference is a small object, and the collector lets many of them gather.</summary>
    public const int Judging = 128;

    [Law("spirv/values", Most = Judging)]
    public static void EmittedValues() => Emitted(5, 0, 4);

    /// <summary>The emitted words of these batches of a seed mean what their PIR does.</summary>
    public static void Emitted(int seed, int from, int batches) {
        var reach = new Reach();
        for (var b = from; b < from + batches; b++) {
            var t = Make(seed, b);
            if (FirstWrong(t, reach) is { } wrong) {
                throw new LawFailure($"program {t.Number(wrong.Instance)} of seed {seed}: {Least(t, wrong, x => FirstWrong(x))}");
            }
        }
        Console.WriteLine($"spirv/values: {batches * Programs} programs of seed {seed}, {Cases} cases each; {reach}");
    }

    [Law("gpu/values", Most = Judging + 48, Keeps = 48)]  // the shaders, the driver's compiler at work on them, and what it keeps of them
    public static void DeviceValues() => OnDevice(5, 0, 8);

    /// <summary>The device gives what the PIR of these batches allows. Where it does not, the emitted words say whose the defect is.</summary>
    public static void OnDevice(int seed, int from, int batches) {
        var clock = Stopwatch.StartNew();
        var trials = Enumerable.Range(from, batches).Select(b => Make(seed, b)).ToList();
        var made = clock.ElapsedMilliseconds;
        var (wrong, device) = FirstWrongOnDevice(trials);
        for (var b = 0; b < batches; b++) {
            if (wrong[b] is { } w) {
                var t = trials[b];
                var whose = FirstWrong(t) is { } ours ? $"the emitted SPIR-V differs from the PIR too, so the defect is ours: {ours.How}" : $"the emitted SPIR-V means what the PIR does, so the defect is the device's, or our reading of its specification";
                throw new LawFailure($"program {t.Number(w.Instance)} of seed {seed} on {device}; {whose}: {Least(t, w, x => FirstWrongOnDevice([x]).Wrong[0])}");
            }
        }
        Console.WriteLine($"gpu/values: {batches * Programs} programs of seed {seed}, {Cases} cases each, on {device}: made in {made} ms, run and judged in {clock.ElapsedMilliseconds - made} ms");
    }

    static List<Trial> Forms() => [.. GpuForms.Standing.Programs.Chunk(Programs).Select((p, b) => new Trial(p, 101 + b, false))];

    /// <summary>Each form an instruction of the subset has, in the emitted words: every one that the verifier and the back end both take.</summary>
    [Law("spirv/forms", Most = Judging)]
    public static void EmittedForms() {
        foreach (var t in Forms()) {
            if (FirstWrong(t) is { } wrong) {
                throw new LawFailure($"{GpuForms.Standing.Names[t.Number(wrong.Instance)]}: {wrong.How}\n{t.Case(wrong.Instance)}\n{t.Source(t.Number(wrong.Instance))}");
            }
        }
        Console.WriteLine($"spirv/forms: {GpuForms.Standing.Programs.Count} forms; {GpuForms.Standing.Refused.Count} more are gpu code to the verifier and refused by target 1: {string.Join(", ", GpuForms.Standing.Refused.GroupBy(n => n.Split(' ')[0]).Select(g => $"{g.Count()} {g.Key}"))}");
    }

    [Law("gpu/forms", Most = Judging + 48, Keeps = 48)]
    public static void DeviceForms() {
        var trials = Forms();
        // One operation each, so nothing can be rearranged, and the words run just as target 1 writes them.
        var (wrong, device) = FirstWrongOnDevice(trials, asEmitted: true);
        for (var b = 0; b < trials.Count; b++) {
            if (wrong[b] is { } w) {
                var t = trials[b];
                throw new LawFailure($"{GpuForms.Standing.Names[t.Number(w.Instance)]} on {device}: {w.How}\n{t.Case(w.Instance)}\n{t.Source(t.Number(w.Instance))}");
            }
        }
        Console.WriteLine($"gpu/forms: {GpuForms.Standing.Programs.Count} forms on {device}");
    }
}
