using System.Collections.Concurrent;
using System.Diagnostics;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// layout/written: <c>src/compiler/layout_writer.puck</c> and <see cref="LayoutDescriptor.Encode"/> write the same bytes. They are compared for every state of
/// <c>src</c>, of the worlds and of the cases, for all that composing the worlds and the node writes, and for drawn types under both rules.
/// </summary>
static class LayoutLaws {
    public static void Written() => Written(1);

    public static void Written(int seed) {
        var seen = new ConcurrentDictionary<Digest, LayoutDescriptor>();
        var wrong = new ConcurrentQueue<string>();
        void Same(LayoutDescriptor of, byte[] bytes) {
            if (!seen.TryAdd(Digest.Of([(byte)of.Rule, .. bytes]), of)) return;
            var made = Front.Layout(of.Rule, of.Root, of.Defaults);
            if (made.AsSpan().SequenceEqual(bytes)) return;
            var at = bytes.AsSpan().CommonPrefixLength(made);
            wrong.Enqueue($"byte {at} of {bytes.Length} ({made.Length} in Puck) differs for {of.Root}");
        }
        LayoutDescriptor.Heard = Same;
        try {
            var folders = Directory.GetDirectories(Path.Combine(Paths.Root, "worlds")).Order(StringComparer.Ordinal).ToList();
            var cases = Files.Given([Path.Combine(Paths.Root, "cases")]);
            void Of(Compiled made) {
                foreach (var m in made.Modules.Values) m.State.Encode();
            }
            Parallel.Invoke(
                () => {
                    Of(new Session().Compile(MappedModules.Sources("src/node", "src/std", "src/os", "src/gpu"), true));
                    Of(new Session().Compile([.. Files.Find([Path.Combine(Paths.Root, "src", "std"), Path.Combine(Paths.Root, "src", "compiler")]).Select(f => Files.Read(Paths.Root, f))], false));
                },
                () => {
                    foreach (var folder in folders) {
                        var made = new Session().Compile([.. Files.Find([folder]).Select(f => Files.Read(Paths.Root, f))], true);
                        Assert.True(made.Succeeded, $"{folder} does not compose:\n{string.Join('\n', made.Diagnostics.Take(3))}");
                        Of(made);
                    }
                },
                () => Parallel.ForEach(cases, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 2) }, file => {
                    var found = Files.Find([file]);
                    Of(new Session().Check([.. found.Select(f => Files.Read(Files.Root(found), f))]));
                }));
            var written = seen.Count;
            Assert.True(wrong.IsEmpty, $"{wrong.Count} of {written} layouts of the tree are written otherwise:\n{string.Join('\n', wrong.Take(5))}");

            LayoutDescriptor.Heard = null;
            // Each writer over all of them, one after the other: the least of five times.
            double Took(Action<LayoutDescriptor> write) => Enumerable.Range(0, 5).Min(_ => {
                var start = Stopwatch.GetTimestamp();
                foreach (var of in seen.Values) write(of);
                return Stopwatch.GetElapsedTime(start).TotalMicroseconds / written;
            });
            var (puck, sharp) = (Took(of => Front.Layout(of.Rule, of.Root, of.Defaults)), Took(of => of.Encode()));
            var (random, again) = (new Random(seed), 0);
            for (var k = 0; k < Drawn; k++) {
                var rule = random.Next(5) == 0 ? LayoutRule.Gpu : LayoutRule.State;
                var root = Struct(random, rule, 0);
                // Only the bytes count here: a drawn image need not be a value of the type, so it is put in past the check of defaults.
                var drawn = new LayoutDescriptor(rule, root);
                Fill(root, rule, drawn.Defaults, random);
                var bytes = drawn.Encode();
                var made = Front.Layout(rule, root, drawn.Defaults);
                Assert.True(made.AsSpan().SequenceEqual(bytes), $"seed {seed}, type {k}: byte {bytes.AsSpan().CommonPrefixLength(made)} of {bytes.Length} ({made.Length} in Puck) differs for {root}");
                again += bytes.Length;
            }
            Console.WriteLine($"layout/written: seed {seed}; {written} layouts of the tree and {Drawn} drawn ones ({again:N0} bytes) are the same bytes from both writers; those of the tree take {puck:0.0} us each in Puck and {sharp:0.0} us in C#");
        } finally {
            LayoutDescriptor.Heard = null;
        }
    }

    const int Drawn = 3000;

    static readonly Kind[] Shader = [Kind.I32, Kind.U32, Kind.Float32, Kind.Float16];
    static readonly Kind[] Kept = [.. Enum.GetValues<Kind>().Where(k => k is not (Kind.Open or Kind.Ptr) && !k.IsFloat)];

    static StructType Struct(Random random, LayoutRule rule, int deep) {
        var fields = Enumerable.Range(0, random.Next(deep == 0 ? 1 : 0, 6)).Select(k => new Field($"f{k}", $"name{random.Next(3)}", Any(random, rule, deep + 1), random.Next(6) == 0 ? new[] { $"was{k}" } : Seq<string>.Empty)).ToArray();
        return new StructType(fields, random.Next(8) == 0 ? new[] { "gone" } : Seq<string>.Empty);
    }

    static LType Any(Random random, LayoutRule rule, int deep) {
        var kinds = rule == LayoutRule.Gpu ? Shader : Kept;
        var kind = kinds[random.Next(kinds.Length)];
        Bounds? limits = random.Next(4) == 0 && (kind.IsInt || kind.IsFixed) ? new Bounds(1, 9) : null;
        switch (random.Next(deep > 3 ? 3 : rule == LayoutRule.Gpu ? 6 : 9)) {
            case 0 or 1: return new ScalarType(kind, limits);
            case 2: return kind.IsWide ? new ScalarType(kind) : new VecType(kind, random.Next(2, 5), limits);
            case 3 or 4: return new ArrayType(Any(random, rule, deep + 1), random.Next(1, 5));
            case 5: return Struct(random, rule, deep);
            case 6: {
                var element = Any(random, rule, deep + 1);
                return new PoolType(element, random.Next(4) == 0 ? 65 : random.Next(1, 6), Start(random, element));
            }
            case 7: return new HandleType($"pool{random.Next(2)}", random.Next(1, 9));
            default: {
                var holds = random.Next(3) > 0;
                var values = Enumerable.Range(0, random.Next(1, 5)).Select(k => {
                    var one = new EnumValue($"v{k}", k, random.Next(6) == 0 ? new[] { $"old{k}" } : Seq<string>.Empty);
                    if (!holds || random.Next(2) == 0) return one;
                    var of = Any(random, rule, deep + 1);
                    return one with { Of = of, Begins = random.Next(2) == 0, Start = Start(random, of) };
                }).ToArray();
                return new EnumType(holds ? Kind.U8 : Kind.I16, false, values, random.Next(6) == 0 ? new[] { new EnumValue("late", 77, Seq<string>.Empty) } : Seq<EnumValue>.Empty);
            }
        }
    }

    static Seq<byte> Start(Random random, LType of) {
        var bytes = new byte[Measure.Of(of, LayoutRule.State).Size];
        if (random.Next(2) == 0) random.NextBytes(bytes);
        return bytes;
    }

    /// <summary>Draws a default image: some fields are zero, and most arrays have equal elements, which the runs say once.</summary>
    static void Fill(LType of, LayoutRule rule, Span<byte> to, Random random) {
        if (random.Next(4) == 0) return;
        if (of is StructType st) {
            var offsets = Measure.Struct(st, rule).Offsets;
            for (var i = 0; i < offsets.Length; i++) Fill(st.Fields[i].Type, rule, to.Slice(offsets[i], Measure.Of(st.Fields[i].Type, rule).Size), random);
        } else if (of is ArrayType a && random.Next(4) > 0) {
            var stride = to.Length / a.Count;
            Fill(a.Element, rule, to[..stride], random);
            for (var i = 1; i < a.Count; i++) to[..stride].CopyTo(to[(i * stride)..]);
        } else {
            for (var i = 0; i < to.Length; i++) to[i] = (byte)Math.Max(0, random.Next(-200, 256));
        }
    }
}
