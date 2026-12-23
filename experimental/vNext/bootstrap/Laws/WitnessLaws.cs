using System.Numerics;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// front/ranges-hold draws one program and one set of inputs for both checkers. <see cref="RangeWitness"/> holds the
/// C# tree to its ranges. <see cref="StepWitness"/> checks the claims attached to PIR by the checker in Puck.
/// </summary>
/// <remarks>
/// Programs: the generators of front/formulas (also past 192 bits), front/wide-integers and <see cref="RangeLaws"/>, loops that count, and every function, example,
/// `property` and `workload` of the node and std. Arguments lie mostly at the ends of the parameters' ranges, where bounds are met, and near the function's own numbers.
/// </remarks>
static class WitnessLaws {
    /// <summary>What was run: calls, values held to a claim, functions, and functions of std that the witness does not run.</summary>
    sealed class Tally {
        public long Calls, Held, Functions, PuckCalls, PuckHeld, PuckFunctions, Undrawn;
        public readonly List<string> Left = [];
        public readonly List<string> Missing = [];
        public void Leave(ModuleSymbol module, FunctionSymbol f, string why) {
            if (module.Source.Standard) Left.Add($"{module.Name}.{f.Name} ({why})");
        }
        public void Add(Tally o) {
            (Calls, Held, Functions) = (Calls + o.Calls, Held + o.Held, Functions + o.Functions);
            Left.AddRange(o.Left);
            (PuckCalls, PuckHeld, PuckFunctions) = (PuckCalls + o.PuckCalls, PuckHeld + o.PuckHeld, PuckFunctions + o.PuckFunctions);
            Missing.AddRange(o.Missing);
            Undrawn += o.Undrawn;
        }
    }

    // ---- arguments

    /// <summary>The whole numbers written in <paramref name="f"/>, in raw steps for a fixed-point one.</summary>
    static BigInteger[] Written(FunctionSymbol f) {
        var found = new HashSet<BigInteger>();
        void In(Expr e) {
            if (e is Literal && e.Type.Held is { IsFloat: false }) found.UnionWith([e.Range.Low, e.Range.High]);
            foreach (var part in Escapes.Children(e)) In(part);
            if (e is Sequence q) Over(q.First);
            if (e is Handed h) Over(h.Body);
        }
        void Over(IEnumerable<Compiler.Statement> list) {
            foreach (var s in list) {
                switch (s) {
                    case Compiler.Store x: In(x.Value); break;
                    case Branch x: In(x.Condition); Over(x.Then); Over(x.Else); break;
                    case Count x: In(x.First); In(x.Last); Over(x.Body); break;
                    case Repeat x: In(x.Condition); Over(x.Body); break;
                    case Leave { Value: { } value }: In(value); break;
                    case Do x: In(x.Call); break;
                    case MemoryWrite x: In(x.Value); break;
                }
            }
        }
        Over(f.Body);
        return [.. found];
    }

    /// <summary>Whether arguments of this type can be drawn: numbers and whatever is made of them, in memory too. No floating point, and no plain address.</summary>
    static bool Drawable(Ty t) => t switch {
        Ty.Plain { Type: var p } => p.IsInt || p.IsFixed || p.Kind == Kind.Bool,
        Ty.Enum e => e.Values.All(v => v.Of is null || Drawable(v.Of)), Ty.Record r => r.Members.All(m => Drawable(m.Type)), Ty.Maybe m => Drawable(m.Of),
        Ty.Array a => Drawable(a.Element), Ty.View v => Drawable(v.Element), Ty.Ref r => Drawable(r.Target),
        _ => false,
    };

    sealed class Drawer(Random rng, BigInteger[] written, RangeWitness witness) {
        readonly List<BigInteger> before = [];
        /// <summary>Where this call's numbers lie: all at the low ends, all at the high ends, each at either, or mixed.</summary>
        public int Stance { get; init; }
        const int Longest = 12;

        BigInteger Number(Compiler.Range of, BigInteger one) {
            var (low, high) = (of.Low, of.High);
            BigInteger v = Stance switch {
                0 => low, 1 => high, 2 => rng.Next(2) == 0 ? low : high,
                _ => rng.Next(8) switch {
                    0 or 1 => rng.Next(2) == 0 ? low + rng.Next(3) : high - rng.Next(3),
                    2 when written.Length > 0 => written[rng.Next(written.Length)] + rng.Next(-1, 2),
                    3 when before.Count > 0 => before[rng.Next(before.Count)] + rng.Next(-1, 2),
                    4 => rng.Next(-3, 4) * one + rng.Next(-1, 2),
                    5 => low + (high - low) * rng.Next() / int.MaxValue,
                    _ => (((BigInteger)rng.NextInt64() << 64) + rng.NextInt64() >> rng.Next(1, 127)) * (rng.Next(2) == 0 ? 1 : -1),
                },
            };
            v = BigInteger.Min(BigInteger.Max(v, low), high);
            before.Add(v);
            return v;
        }

        public IEnumerable<BigInteger[]> Leaves(Ty t) => t switch {
            Ty.Plain { Type: { IsWide: true } wide } p => Literals.Words(wide, Number(p.Domain, 1)).Select(word => new BigInteger[] { word }),
            Ty.Plain p => [[.. Enumerable.Range(0, p.Type.Lanes).Select(_ => Number(p.Domain, p.Type.IsFixed ? FormulaJudge.Steps(p.Type.Kind).N : 1))]],
            Ty.Enum { Holds: true } e => Words(e),
            Ty.Enum { Set: false } e => [[e.Values[rng.Next(e.Values.Count)].Number]],
            Ty.Enum e => [[Number(Compiler.Range.Of(e.Whole), 1)]],
            Ty.Record { Facts.Count: > 0 } r => Satisfied(r),
            Ty.Record r => r.Members.SelectMany(m => Leaves(m.Type)),
            Ty.Maybe { Of: Ty.View } m => rng.Next(4) == 0 ? [[0], [ulong.MaxValue]] : Leaves(m.Of),
            Ty.Maybe m => [.. Leaves(m.Of), [rng.Next(2)]],
            Ty.View { Count: { } n } v => [[Memory(v.Element, (int)n)]],
            Ty.View v => rng.Next(Longest + 1) is var n ? [[Memory(v.Element, n)], [n]] : [],
            Ty.Ref r => [[Memory(r.Target, 1)]],
            _ => throw new RangeWitness.Uncovered($"an argument of type `{t}`"),
        };

        /// <summary>Members that satisfy what their struct says of them.</summary>
        BigInteger[][] Satisfied(Ty.Record r) {
            for (var tries = 0; tries < 200; tries++) {
                BigInteger[][] made = [.. r.Members.SelectMany(m => new Drawer(rng, written, witness) { Stance = tries == 0 ? Stance : rng.Next(4) + 2 }.Leaves(m.Type))];
                if (RangeWitness.Broken(r, made) is null) return made;
            }
            throw new RangeWitness.Stopped("no members satisfy the facts of their struct");
        }

        /// <summary>The address of <paramref name="count"/> drawn values one after the other.</summary>
        BigInteger Memory(Ty t, int count) {
            var stride = new Ty.View(t, false).Stride;
            var bytes = new byte[Math.Max(1, stride * count)];
            for (var i = 0; i < count; i++) {
                if (t is Ty.Record { Facts.Count: > 0 }) witness.Lay(bytes, i * stride, t, [.. Leaves(t)]);
                else Fill(bytes.AsSpan(i * stride), t);
            }
            return witness.Place(bytes);
        }

        /// <summary>Draws a value where it lies. A long array repeats what its first elements hold, or the node's 4,096 places would be millions of numbers.</summary>
        void Fill(Span<byte> bytes, Ty t) {
            if (t is Ty.Record { Names: null } r) {
                var offsets = Measure.Struct((StructType)r.InMemory(), LayoutRule.State).Offsets;
                for (var i = 0; i < r.Members.Count; i++) Fill(bytes[offsets[i]..], r.Members[i].Type);
                return;
            }
            if (t is Ty.Array a) {
                var stride = new Ty.View(a.Element, false).Stride;
                for (var i = 0; i < a.Count; i++) {
                    if (i < Longest) Fill(bytes[(i * stride)..], a.Element);
                    else bytes.Slice((i - Longest) * stride, stride).CopyTo(bytes[(i * stride)..]);
                }
                return;
            }
            var spots = Arguments.Spots(t);
            var numbers = new List<BigInteger>();
            while (numbers.Count < spots.Count) {
                var s = spots[numbers.Count];
                numbers.AddRange(s.Of switch {
                    Ty.View v => Leaves(v).Select(l => l[0]),
                    Ty.Enum { Set: false } e => [e.Values[rng.Next(e.Values.Count)].Number],
                    Ty.Enum => [Number(Compiler.Range.Of(s.Lane), 1)],
                    _ => [Number(s.Of.Domain, s.Lane.IsFixed ? FormulaJudge.Steps(s.Lane.Kind).N : 1)],
                });
            }
            Arguments.Write(spots, numbers.ToArray(), bytes);
        }

        /// <summary>An enum with payloads as the words that hold it.</summary>
        IEnumerable<BigInteger[]> Words(Ty.Enum e) {
            var bytes = new byte[e.Placed.Size];
            Fill(bytes, e);
            return e.WordTypes.Select((t, i) => new[] { new BigInteger(bytes.AsSpan(8 * i, t.Width / 8), true) }).ToList();
        }
    }

    // ---- running

    /// <summary>Calls <paramref name="f"/> <paramref name="runs"/> times, each to at most <paramref name="most"/> expressions, and holds what it computes to its claims. <paramref name="which"/> names the program in a failure.</summary>
    static void Ask(Tally tally, WitnessPrograms programs, Func<string, ModuleSymbol?> modules, ModuleSymbol module, FunctionSymbol f, int runs, int most, int seed, string which, Func<string> text) {
        // The last parameter of an example, a `property` or a `workload` is the address of its report.
        var made = new[] { FunctionSymbol.Example, FunctionSymbol.Every, FunctionSymbol.Usual }.Any(k => f.Name.LastIndexOf(Function.Made, StringComparison.Ordinal) is >= 0 and var last && f.Name.AsSpan(last).StartsWith(k));
        var rng = new Random(seed);
        // Each type is as good as another for one that the function leaves open: with a room of its own it moves all that lies behind it.
        Seq<Ty>? with = f.Any.Count == 0 ? null : [.. f.Any.Select(_ => Stand[rng.Next(Stand.Length)])];
        List<Ty> takes = [.. (made ? f.Parameters.SkipLast(1) : f.Parameters).Select(p => with is null ? p.Type : p.Type.Closed(with))];
        if (takes.FirstOrDefault(t => !Drawable(t)) is { } odd) {
            tally.Leave(module, f, $"an argument of type `{odd}`");
            return;
        }
        var facts = with is null ? f.Facts : Ty.Closed(f.Facts, [.. f.Parameters.Select(p => p.Type)], f.Result, with);
        var written = Written(f);
        var witness = new RangeWitness(modules);
        var steps = new StepWitness();
        var entry = new Lazy<(Module Code, string Name)>(() => programs.Entry(module.Name, f.Name, with is null ? [] : [.. with.Select(t => t.Shape)]));
        string? missing = null;
        var calls = 0;
        void Count() {
            tally.Held += witness.Held;
            tally.PuckCalls += calls;
            tally.PuckHeld += steps.Held;
            if (missing is not null) tally.Missing.Add($"{which}, {module.Name}.{f.Name} after {calls} calls: {missing}");
        }
        for (var run = 0; run < (takes.Count == 0 ? 1 : runs); run++) {
            witness.Clear();
            witness.Steps = most;
            var args = new List<BigInteger[]>();
            try {
                var drawer = new Drawer(rng, written, witness) { Stance = run < 2 ? run : rng.Next(4) + 2 };
                BigInteger[][][] all = [.. takes.Select(t => drawer.Leaves(t).ToArray())];
                // Only arguments that satisfy the function's facts can be handed to it.
                for (var tries = 0; tries < 200 && !facts.All(x => x.OfResult || x.Names.Aggregate(x.Plus, (sum, name) => sum + name.Times * all[name.Of][name.Leaf][Math.Max(0, name.Lane)]) <= 0); tries++) {
                    if (tries == 199) throw new RangeWitness.Stopped("no arguments satisfy its facts");
                    all = [.. takes.Select(t => new Drawer(rng, written, witness) { Stance = rng.Next(4) + 2 }.Leaves(t).ToArray())];
                }
                args.AddRange(all.SelectMany(a => a));
                if (made) all = [.. all, [[witness.Place(new byte[ExampleReport.Size])]]];
                var buffers = witness.Copy();
                var stopped = false;
                try {
                    witness.Call(module, f, all, with);
                } catch (RangeWitness.Stopped) {
                    stopped = true;
                }
                if (missing is null) {
                    try {
                        programs.Run(entry.Value, steps, [.. all.SelectMany(a => a)], buffers, stopped ? most : null);
                        calls++;
                    } catch (RangeWitness.Uncovered e) {
                        missing = e.Message;
                    }
                }
            } catch (RangeWitness.Stopped) {
                // Drawing itself failed to satisfy a precondition. Neither run can start.
                tally.Undrawn++;
                continue;
            } catch (RangeWitness.Uncovered e) {
                tally.Leave(module, f, e.Message);
                Count();
                return;
            } catch (Exception e) when (e is RangeWitness.Underclaim or Refusal or ArithmeticException or InvalidOperationException) {
                throw new RangeWitness.Underclaim($"{which}, {module.Name}.{f.Name}({string.Join(", ", args.Select(a => string.Join(" ", a)))}): {e.Message}\n{text()}");
            }
            tally.Calls++;
        }
        Count();
        tally.Functions++;
        if (missing is null) tally.PuckFunctions++;
    }

    /// <summary>What stands for a type left open: a byte, and structs with room of their own before and behind.</summary>
    static readonly Ty[] Stand = [
        new Ty.Plain(PType.Of(Kind.U8)), Ty.U64,
        new Ty.Record("Wide", [("a", Ty.U32), ("b", new Ty.Plain(PType.Of(Kind.U8)))]),
        new Ty.Record("Far", [("a", new Ty.Plain(PType.Of(Kind.U8))), ("b", new Ty.Plain(PType.Vec(Kind.Fixed64, 3))), ("c", Ty.Bool)]),
    ];

    /// <summary>Checks generated lines, leaves out each that the checker refuses, and asks every function that is left.</summary>
    static Tally Asked(string[] lines, int runs, int seed, string which) {
        Compiled made;
        while (true) {
            made = new Session().Check([new Source("held.puck", string.Join('\n', lines))]);
            if (made.Succeeded) break;
            var refused = made.Diagnostics.Select(d => d.Source.Position(d.Span.Start).Line - 1).Where(l => l > 0 && l < lines.Length && lines[l] != "").Distinct().ToList();
            Assert.True(refused.Count > 0, $"{which}: the checker refuses more than a line of it: {made.Diagnostics[0]}\n{string.Join('\n', lines)}");
            foreach (var l in refused) lines[l] = "";
        }
        Assert.True(lines.Length == 1 || lines.Skip(1).Any(l => l != ""), $"{which}: the checker refuses every drawn line, so nothing is asked: {made.Diagnostics.FirstOrDefault()}");
        var tally = new Tally();
        var programs = new WitnessPrograms(made);
        foreach (var module in made.Modules.Values.Select(m => m.Symbol!)) {
            foreach (var (f, n) in module.Functions.Select((f, n) => (f, n))) {
                Ask(tally, programs, name => made.Modules.GetValueOrDefault(name)?.Symbol, module, f, runs, Generated, seed * 31 + n, which, () => lines.Length == 1 ? lines[0] : lines[made.Modules.Values.First().Source!.Position(f.Syntax.Span.Start).Line - 1]);
            }
        }
        return tally;
    }

    /// <summary>The most expressions that a call of a generated function runs: a loop turns until then.</summary>
    const int Generated = 5_000;

    /// <summary>The generated modules by kind: their lines from a seed, and how often each function is asked.</summary>
    static readonly (string Name, Func<Random, string[]> Lines, int Runs)[] Drawn = [
        ("formulas", rng => FormulaLaws.Lines(rng, 0), 12),
        ("formulas past 192 bits", rng => FormulaLaws.Lines(rng, 192), 8),
        ("wide integers", WideLaws.Lines, 24),
        ("guards and loops", rng => RangeLaws.Lines(rng, false), 40),
        ("ranged formulas", rng => RangeLaws.Lines(rng, true), 40),
        ("counting loops", Counting, 24),
        ("indices", Indices, 60),
        ("places", Places, 40),
        ("places beside a type left open", OpenPlaces, 40),
        ("variants", Variants, 40),
        ("blocks", Blocks, 40),
        ("facts", Facts, 40),
        ("relations", Relations, 40),
        ("members", Members, 40),
        ("choices", Choices, 40),
    ];

    /// <summary>
    /// Conditions that a <c>let</c> keeps, as a truth or as one of two values, and that are asked for by that <c>let</c> later: at once, after a name or a
    /// place in them was written, in a loop that writes them, and by way of a second <c>let</c>.
    /// </summary>
    static string[] Choices(Random rng) {
        T Any<T>(params T[] of) => of[rng.Next(of.Length)];
        string Function(int n) {
            string Limits() => rng.Next(-20, 15) is var low ? $"i64 in {low}..={low + rng.Next(1, 20)}" : "";
            var kept = new List<(string Name, bool Truth)>();
            // Few names in each function, so that a condition, a write and a read meet in one of them.
            string[] few = [Any("v", "s.p", "s.row[k]"), Any("w", "s.q", "s.row[2]"), Any("a", "b")];
            string Name() => Any(few);
            string Beside() => rng.Next(2) == 0 ? $"{rng.Next(-20, 21)}" : Name();
            string Asked() => kept.Count > 0 && rng.Next(5) == 0 ? Told() : $"{Name()} {Any("<", "<=", ">", ">=", "==", "!=")} {Beside()}{Any("", "", " + 1", " - 2")}";
            string Told() => Any(kept.ToArray()) is var (name, truth) && truth ? Any(name, $"not {name}") : $"{name} {Any("<", "<=", ">", ">=", "==", "!=")} {rng.Next(-2, 3)}";
            string Keep() {
                var truth = rng.Next(2) == 0;
                var made = $"let k{kept.Count} = {(truth ? "" : "if ")}{Asked()}{Any("", "", $" and {Asked()}", $" or {Asked()}")}{(truth ? "" : $" then {Any("0", "1", "2", Name())} else {Any("0", "0", "-1", Name())}")} ";
                kept.Add(($"k{kept.Count}", truth));
                return made;
            }
            string Write() => $"{Any(few[0], few[1], "s.row[k]")} = {Any($"clamp({Name()} {Any("+", "-")} {rng.Next(1, 9)})", Name())} ";
            var reads = 0;
            string Reads() => $"let r{reads++} = {few[0]} - {Any(few[1], few[2])} let r{reads++} = {few[1]} - {few[2]} ";
            string Ask() => $"if {Told()}{Any("", "", $" and {Told()}")} {{ {Reads()}}} {Any("", $"else {{ {Reads()}}} ")}";
            string Turn() => $"{Any("", Write())}{Keep()}{Any("", Keep())}{Any("", Write(), Write())}{Ask()}{Any("", Write() + Ask())}";
            var first = Turn();
            var (known, turn) = (kept.Count, rng.Next(2) == 0 ? $"for i in 0..{rng.Next(1, 5)} {{ {Turn()}}} " : "");
            kept.RemoveRange(known, kept.Count - known);
            return $"fn c{n}(s: &Kept, a: {Limits()}, b: {Limits()}, k: u32 in 0..=3) {{ var v: i64 in -20..=40 = a var w: i64 in -20..=40 = b {first}{turn}{Ask()}}}";
        }
        return ["module Choices struct Kept { p: i64 in -20..=40 row: [i64 in -20..=40; 4] q: i64 in -20..=40 }", .. Enumerable.Range(0, 40).Select(Function)];
    }

    /// <summary>As <see cref="Places"/>, with values of a type left open among the numbers, before them and behind them, which are written too.</summary>
    static string[] OpenPlaces(Random rng) {
        string Open(string line) {
            var writes = line.Replace("(s: &Cells, ", "(s: &Cells(T), it: T, ", StringComparison.Ordinal);
            for (var at = 0; (at = writes.IndexOf(" let r", at, StringComparison.Ordinal)) >= 0; at += 6) {
                var write = rng.Next(5) switch { 0 => " s.mid[i % 3] = it", 1 => " s.mid[k % 3] = s.head", 2 => " s.head = s.mid[j % 3]", 3 => " s.pairs[i].x = it", _ => "" };
                (writes, at) = (writes.Insert(at, write), at + write.Length);
            }
            return writes.Insert(writes.IndexOf(") {", StringComparison.Ordinal) + 1, " where T in any");
        }
        return ["module Places struct Pair { p: i32 in -9..=9 x: T q: i32 in -9..=9 } where T in any struct Cells { a: i32 in -9..=9 head: T row: [i32 in -9..=9; 6] mid: [T; 3] b: i32 in -9..=9 pairs: [Pair(T); 6] grid: [[i32 in -9..=9; 6]; 6] tail: T } where T in any",
            .. Places(rng).Skip(1).Select(Open)];
    }

    static Tally Standard(int seed, int runs, int most) {
        // The laws compile the node once for all of them, and std with it.
        var made = MappedModules.Node.Value;
        Assert.True(made.Succeeded, $"the node is refused: {string.Join('\n', made.Diagnostics.Take(3))}");
        ModuleSymbol? Home(string name) => made.Modules.GetValueOrDefault(name)?.Symbol;
        var programs = new WitnessPrograms(made);
        var all = made.Modules.Values.SelectMany(m => new[] { m.Symbol!, m.Examples }.OfType<ModuleSymbol>().SelectMany(s => s.Functions.Select(f => (Module: s, Of: f))))
            // The copy of a call in a `workload` runs with that, which alone knows the facts of what it passes.
            .Where(x => !x.Of.Name.EndsWith(FunctionSymbol.Copy, StringComparison.Ordinal)).DistinctBy(x => (x.Module.Name, x.Of.Name)).Select((x, n) => (x.Module, x.Of, Seed: seed * 31 + n)).ToList();
        var tally = new Tally();
        Each(all.Count, n => {
            var (own, x) = (new Tally(), all[n]);
            Ask(own, programs, Home, x.Module, x.Of, runs, most, x.Seed, $"seed {seed}, node and std", () => x.Module.Name);
            lock (tally) tally.Add(own);
        });
        return tally;
    }

    /// <summary>Runs <paramref name="one"/> for each number below <paramref name="count"/>, side by side; the first claim that does not hold ends it.</summary>
    static void Each(int count, Action<int> one) {
        try {
            Parallel.For(0, count, one);
        } catch (AggregateException e) when (e.InnerExceptions.OfType<RangeWitness.Underclaim>().FirstOrDefault() is { } first) {
            throw first;
        }
    }

    /// <summary>
    /// Loops that only count: names that gain and lose terms each turn, over `for` and `while`, nested and left early, in whole numbers and in
    /// fixed-point formulas that round each turn. Each total is read in the loop and after it, where the checker bounds it by turns times the terms. Most of the
    /// fixed-point ones start near an end of their type, where a step stops, and what a later step of the turn takes back is more than was added.
    /// </summary>
    static string[] Counting(Random rng) {
        T Any<T>(params T[] of) => of[rng.Next(of.Length)];
        string Function(int n) {
            var type = Any("i64", "i64", "i8", "fixed64", "fixed64", "fixed64", "fixed64x2", "unit64");
            var (whole, unit, lanes) = (type[0] == 'i', type == "unit64", type == "fixed64x2");
            var (term, least, most) = type switch { "i64" => ("i32", -20, 5), "i8" => ("i8", -20, 5), "unit64" => ("unit64", -2, 1), _ => ("fixed64", -20, 5) };
            string Limits() => rng.Next(least, most) is var low ? $"{term} in {low}..={(unit ? rng.Next(low + 1, 2) : low + rng.Next(1, 30))}" : "";
            string One() => type switch {
                "i64" => Any("i64(a)", "i64(b)", "i64(a) * i64(b)", "1", "3", "i64(max(a, b))"), "i8" => Any("a", "b", "1", "3", "max(a, b)"),
                "unit64" => Any("a", "b", "a * b", "a * 0.3", "b / 3", "0.5", "1"), _ => Any("a", "b", "a * b", "a * 0.3", "b / 3", "a * a", "0.1", "4", "4"),
            };
            string Term() => lanes ? Any(One(), One()) is var x && rng.Next(2) == 0 ? $"fixed64x2({x})" : $"({x}, {One()})" : One();
            string Stepped(string of, string sign, string by) => type == "i8" ? $"{Any("sat", "sat", "wrap")}({of} {sign} {by}) " : unit && rng.Next(8) == 0 ? $"wrap({of} {sign} {by}) "
                : rng.Next(6) == 0 && !lanes ? $"{of} = {of} {sign[0]} {by} {Any("+", "-")} {Term()} " : $"{of} {sign} {by} ";
            // What one step adds, another often takes back. Of numbers the checker knows that they are the same, and then it claims the most.
            string Same() => rng.Next(3) == 0 ? Term() : Filled(unit ? Any("0.5", "1") : Any("1", "3", "4"));
            string Step(string of) => rng.Next(3) > 0 && Any(("+=", "-="), ("-=", "+=")) is var (there, back) && Same() is var by ? Stepped(of, there, by) + Stepped(of, back, by) : Stepped(of, Any("+=", "+=", "-="), Term());
            string Steps(string of) => string.Concat(Enumerable.Range(0, rng.Next(1, 4)).Select(_ => rng.Next(4) == 0 ? $"if a {Any("<", ">")} b {{ {Step(of)}}} " : Step(of)));
            string Body(string of, string leave) => $"let l{of[^1]} = {of} {Steps(of)}{(rng.Next(4) == 0 ? leave + Any("", Step(of)) : "")}";
            string Loop(string of, int depth) => (rng.Next(3), Any("n", "m", $"{rng.Next(1, 9)}")) switch {
                (0, var end) => $"var k{depth}: u32 = 0 while k{depth} < {end} bound {rng.Next(8, 20)} {{ k{depth} += 1 {Body(of, "if a == b { break } ")}}} ",
                (1, var end) when depth < 2 => $"for i{depth} in 0..{end} {{ {Any("", Step(of))}{Loop(of, depth + 1)}{Step(of)}}} ",
                (_, var end) => $"for i{depth} in {rng.Next(2)}..{end} {{ {Body(of, "if a > b { continue } ")}}} ",
            };
            // A start that a parameter gives lies in a narrow range at an end of the type.
            var at = rng.Next(4) == 0 ? ("0", "") : type switch {
                "i64" => ("0", ""), "i8" => ("f", "f: i8 in 120..=127, "), "unit64" => Any(("f", "f: unit64 in 1.5..=1.75, "), ("f", "f: unit64 in -2..=-1.75, ")),
                _ => rng.Next(4) switch { 0 => ("g", "g: fixed64 in 140737488355320..=140737488355327, "), 1 => ("-g", "g: fixed64 in 140737488355327..=140737488355327, "), _ => ("f", "f: fixed64 in -140737488355327..=-140737488355320, ") },
            };
            string Start() => rng.Next(3) == 0 ? $"{rng.Next(least < -2 ? -3 : -1, least < -2 ? 4 : 2)}" : at.Item1;
            string Filled(string x) => lanes ? $"fixed64x2({x})" : x;
            // Half of them count in a member of a struct, beside a member that another loop counts or that is only written.
            var (made, name) = rng.Next(2) == 0 ? ($"var s: {type} = {Filled(at.Item1)}", "s") : ($"var t = P{n}(o = {Filled(Start())}, s = {Filled(at.Item1)})", "t.s");
            var beside = name == "s" ? "" : Any("", $"for j in 0..3 {{ {(type == "i8" ? "sat(t.o += 1)" : "t.o += " + Filled("1"))} }} ", $"for j in 0..n {{ t.o = {Filled("1")} }} ", $"t = P{n}(o = t.s, s = t.o) ");
            return $"struct P{n} {{ o: {type} s: {type} }} fn c{n}({at.Item2}a: {Limits()}, b: {Limits()}, n: u32 in 0..=8, m: u32 in 1..=5) {{ {made} {beside}let first = {name} {Loop(name, 0)}let e = {name} let d = {name} - first {(name == "s" ? "" : "let o = t.o let h = t.o - t.s ")}}}";
        }
        return ["module Counting", .. Enumerable.Range(0, 40).Select(Function)];
    }

    /// <summary>
    /// What a map is read by: sums of names times constants and remainders, asked about in conditions and read behind them, through `let`s and
    /// after a name has changed, and values after `else` where an index or a difference may lie outside.
    /// </summary>
    static string[] Indices(Random rng) {
        T Any<T>(params T[] of) => of[rng.Next(of.Length)];
        string Function(int n) {
            var wide = rng.Next(2, 20);
            string Limits() => rng.Next(-20, 20) is var low ? $"i64 in {low}..={low + rng.Next(1, 40)}" : "";
            string[] sums = [.. Enumerable.Range(0, 3).Select(_ => string.Join(Any(" + ", " - "), Enumerable.Range(0, rng.Next(2, 4)).Select(_ => Any("a", "b", "v", $"a * {wide}", $"{wide} * b", "v * 3"))))];
            // What is left of a number once a name is taken from it, and names held against it: `taken <= 9 - v` bounds `v + taken`.
            var full = rng.Next(-5, 30);
            string Left() => Any($"{full} - a", $"{full} - b", $"{full} - v", "room");
            string Held() => $"{Any("a", "b", "v", "z", "copy")} {Any("<", "<=", ">", ">=", "==")} {Any(Left(), $"{rng.Next(-20, 20)}")}";
            string Room() => $"{Any("v + z", "z + v", "a + z", "b + z", "a + b", "v + a", "b + v", $"{full} - v - z", $"{full} - (room - z)", $"{full} - a - b", "room - z")}{Any("", " + 1")}";
            string[] rests = [$"m % {wide}", "x", $"i64(m % {wide})"];
            string Asked() => rng.Next(3) == 0 ? Held() : rng.Next(2) == 0 ? $"{Any(sums)}{Any("", " + 1", " - 2")} {Any("<", "<=", ">", ">=", "==", "!=")} {rng.Next(-30, 60)}" : $"{Any(rests)} {Any("<", "<=", ">", ">=", "==", "!=")} {rng.Next(0, wide + 1)}";
            var lines = new List<string> { "var v = c", $"let copy = v {Any("", "v = a ", "v = b ")}", $"let room = {full} - v", "let z = min(room, a)", $"let x = m % {wide}", $"let y = m / {wide}" };
            string Reads(int k) => $"let s{k} = {Any(sums)}{Any("", " + 1", " - 3")} let r{k} = {Room()} let q{k} = {Room()} let w{k} = v + {rng.Next(3)} let m{k} = m let y{k} = y * {wide} + x let t{k} = table[{Any(Any(sums), "m", "m + 1", $"y * {wide} + x - 1")}] else {rng.Next(0, 9)} let d{k} = m - {rng.Next(1, 40)} else {rng.Next(0, 9)}";
            lines.Add($"if {Asked()}{Any("", $" and {Asked()}", $" or {Asked()}")} {{ {Reads(0)} {Any("", "v = a ", "v = b ")}{Reads(1)} }} {Any("", $"else {{ {Reads(2)} }}")}");
            lines.Add(Any("", $"if {Asked()} {{ return }}"));
            lines.Add(Reads(3));
            return $"fn c{n}(a: {Limits()}, b: {Limits()}, c: {Limits()}, m: u32 in {rng.Next(0, 9)}..={rng.Next(9, 300)}) {{ {string.Join(' ', lines)} }}";
        }
        return [$"module Indices const table: [u8; 40] = [{string.Join(", ", Enumerable.Range(0, 40).Select(i => i * 7 % 200))}]", .. Enumerable.Range(0, 40).Select(Function)];
    }

    /// <summary>
    /// Numbers beside arrays behind one reference: a place is asked about, others are written, by index too, and then it is read again. What the
    /// checker still knows of it has to hold where the write reached it after all.
    /// </summary>
    static string[] Places(Random rng) {
        T Any<T>(params T[] of) => of[rng.Next(of.Length)];
        string Function(int n) {
            var (low, high) = (rng.Next(3), rng.Next(3, 5));
            string Place() => Any("s.a", "s.b", "s.row[i]", "s.row[j]", "s.row[k]", "s.row[i + 1]", $"s.row[{rng.Next(6)}]", "s.pairs[i].p", "s.pairs[j].q", $"s.pairs[{rng.Next(6)}].{Any("p", "q")}", "s.grid[i][j]", "s.grid[j][k]", $"s.grid[{rng.Next(6)}][i]");
            string[] asked = [Place(), Place(), Any("s.row[i]", "s.row[2]", "s.row[3]")];
            string Write() => rng.Next(6) == 0 ? "k = j " : rng.Next(4) == 0 && Any(asked) is var self ? $"{self} = clamp({self} {Any("+", "-")} {Any(Any(asked), Place(), self)}) " : $"{Any(Place(), Any(asked), "s.row[j]")} = {Any("x", "y", "0", "x - 1")} ";
            // Half of the questions are put to a copy, of which some are made before the place is written.
            string Asked() => $"{Any(Any(asked), "copy")} {Any("<", "<=", ">", ">=", "==", "!=")} {rng.Next(-9, 10)}";
            var reads = 0;
            string Read() => $"let r{reads++} = {Any(asked)} ";
            string Some() => string.Concat(Enumerable.Range(0, rng.Next(1, 4)).Select(_ => Write() + Read()));
            return $"fn c{n}(s: &Cells, i: u32 in {low}..={high}, j: u32 in {rng.Next(3)}..={rng.Next(3, 6)}, x: i32 in -8..=9, y: i32 in 2..=5) {{ var k: u32 in 0..=5 = i {Read()}let copy = {asked[0]} {(rng.Next(3) == 0 ? Write() : "")}if {Asked()}{Any("", $" and {Asked()}")} {{ {Some()}}} {Any("", $"else {{ {Some()}}} ")}{Read()}}}";
        }
        return ["module Places struct Pair { p: i32 in -9..=9 q: i32 in -9..=9 } struct Cells { a: i32 in -9..=9 row: [i32 in -9..=9; 6] b: i32 in -9..=9 pairs: [Pair; 6] grid: [[i32 in -9..=9; 6]; 6] }",
            .. Enumerable.Range(0, 40).Select(Function)];
    }

    /// <summary>
    /// Numbers taken for variants of enums whose numbers run on or leave holes, from below zero too. Where the checker is sure of a variant, the number
    /// has to name one; where it is not, the value may be missing.
    /// </summary>
    static string[] Variants(Random rng) {
        T Any<T>(params T[] of) => of[rng.Next(of.Length)];
        var enums = Enumerable.Range(0, 8).Select(k => {
            var held = Any("u8", "i8", "u16", "i32");
            var number = held[0] == 'i' ? rng.Next(-3, 3) : rng.Next(3);
            var words = Enumerable.Range(0, rng.Next(2, 6)).Select(v => {
                var word = $"v{v} = {number}";
                number += rng.Next(4) == 0 ? 2 : 1;
                return word;
            });
            return $"enum E{k}: {held} {{ {string.Join(' ', words)} }}";
        });
        string Function(int n) {
            var (low, of) = (rng.Next(-4, 4), $"E{rng.Next(8)}");
            var number = Any("a", "a", $"a % {rng.Next(2, 6)}", $"a / {rng.Next(2, 4)}", $"a - {rng.Next(1, 4)}", $"a + {rng.Next(1, 4)}", $"min(a, {rng.Next(1, 5)})", $"clamp(a, {rng.Next(-2, 1)}, {rng.Next(1, 4)})", $"abs(a) % {rng.Next(2, 5)}");
            return $"fn e{n}(a: i32 in {low}..={low + rng.Next(8)}) -> i32 {{ " + (rng.Next(3) == 0 ? $"let e = {of}({number}) else {{ return -99 }} return i32(e) }}" : $"return i32({of}({number})) }}");
        }
        return [$"module Variants {string.Join(' ', enums)}", .. Enumerable.Range(0, 40).Select(Function)];
    }

    /// <summary>
    /// Blocks handed to functions that run them never, once or many times: they write variables around them, some behind a check, also from a loop,
    /// from a block in a block and through a behaviour handed on. Each variable is known before the call and is read after it.
    /// </summary>
    static string[] Blocks(Random rng) {
        T Any<T>(params T[] of) => of[rng.Next(of.Length)];
        // `held` asks about a place, runs a block and reads the place again; `grown` writes the place that its block reads.
        const string Kit = "struct Cell { a: i32 in -9..=9 b: i32 in -9..=9 } "
            + "fn held(s: &Cell, do: fn(i: u32)) -> i32 { if s.a < 3 and s.b > 0 { do(i = 1) let after = s.a return after + s.b } return 0 } "
            + "fn half(v: u32, top: u32, do: fn(i: u32)) -> u32 where v <= top and result <= v { do(i = 1) return v / 2 } "
            + "fn grown(s: &Cell, to: i32 in -9..=9, do: fn(i: u32)) { do(i = 0) s.a = to do(i = 1) } "
            + "fn each(count: u32 in 0..=5, do: fn(i: u32 in 0..5)) { for i in 0..count { do(i = i) } } "
            + "fn some(count: u32 in 0..=5, test: fn(i: u32 in 0..5) -> bool) -> u32 in 0..=5 { var many: u32 in 0..=5 = 0 for i in 0..count { if test(i = i) and many < 5 { many += 1 } } return many } "
            + "fn picked(count: u32 in 0..=5, by: fn(i: u32) -> i32 in -3..=4) -> i32 in -3..=4 { var least: i32 in -3..=4 = 4 for i in 0..count { least = min(least, by(i = i)) } return least } "
            + "fn on(count: u32 in 0..=5, do: fn(i: u32)) { each(count = count, do = do) each(count = 2, do = (i) { do(i = i + 3) }) } ";
        string Function(int n) {
            var (high, start) = (rng.Next(4, 12), rng.Next(4));
            string[] names = ["x", "y", "z"];
            string Value(string i) => Any(i, $"{i} + 1", $"min({i} * 2, {high})", $"{rng.Next(high + 1)}", $"a % {high}", "y", "z");
            string Write(string i) => rng.Next(3) switch {
                0 => $"if {Any(names)} < {high} {{ {Any("x", "y")} = {Value(i)} }} ",
                1 => $"{Any(names)} = {Value(i)} ",
                _ => $"if x < {high} {{ x += 1 }} ",
            };
            string Many(string i) => string.Concat(Enumerable.Range(0, rng.Next(1, 4)).Select(_ => Write(i)));
            string Given() => rng.Next(10) switch {
                0 => $"let s{n} = some(count = a, test = (i) {{ {Many("i")}{Any("i", "x", "z")} {Any("<", ">=")} {rng.Next(5)} }}) let t{n} = s{n} ",
                1 => $"let p{n} = picked(count = a, by = (i) {{ {Any("", "x = 1 ", "z = 2 ")}clamp(i32(min(i, 9)) - {rng.Next(5)}) }}) let q{n} = p{n} + 3 ",
                2 => $"on(count = a, do = (i) {{ {Many("min(i, 4)")}}}) ",
                3 => $"for k in 0..3 {{ let g{n} = x - y let h{n} = z - y {Any("", Write("k"))}each(count = a, do = (i) {{ {Many("i")}}}) let w{n} = x - z }} ",
                8 or 9 => $"if x <= y {{ let m{n} = half(v = x, top = y, do = (i) {{ {Many("min(i, 4)")}}}) let d{n} = x - m{n} let e{n} = y - m{n} let u{n} = y - x }} ",
                4 => $"let h{n} = held(s = &s, do = (i) {{ {Any("s.a = 9 ", "s.b = -9 ", "if i > 0 { s.a = 5 } ", Many("min(i, 4)"))}}}) ",
                5 => $"if s.{Any("a", "b")} {Any("<", ">")} {rng.Next(-3, 4)} {{ grown(s = &s, to = {Any("9", "-9", "0")}, do = (i) {{ let e{n} = s.a let g{n} = s.b {Any("", "s.b = 3 ")}}}) let u{n} = s.a }} ",
                6 => $"each(count = a, do = (i) {{ each(count = i, do = (j) {{ {Many("j")}}}) {Many("i")}}}) ",
                _ => $"each(count = a, do = (i) {{ {Many("i")}}}) ",
            };
            string Reads(int k) => $"let r{k} = {Any("x - y", "z - x", "y - z", "x + y", "x + 1", "y + z", "z * 2", "x - 1 + 1", "y")} let v{k} = {Any(names)} ";
            return $"fn c{n}(a: u32 in 0..=5, s: &Cell) {{ var x: u32 in 0..={high} = {start} var y: u32 in 0..={high} = {rng.Next(high + 1)} var z: u32 in 0..={high} = {start} {Reads(0)}{Any("", "if x < 2 { y = 0 } ")}{Given()}{Reads(1)}"
                + $"if {Any(names)} {Any("<", ">", "==")} {rng.Next(high)} {{ {Reads(2)}}} }}";
        }
        return ["module Blocks " + Kit, .. Enumerable.Range(0, 40).Select(Function)];
    }

    /// <summary>
    /// Functions that say facts of their parameters and their result, and callers that ask first, take an `else`, or are sure: what the callee, and the caller
    /// after the call, believe of differences and sums has to hold at the last arguments that the facts allow.
    /// </summary>
    static string[] Facts(Random rng) {
        T Any<T>(params T[] of) => of[rng.Next(of.Length)];
        string Function(int n) {
            var kind = Any("i64", "i64", "fixed64", "fixed64", "wide", "unit64");
            string Limits() => kind == "wide" ? "fixed64" : kind == "unit64" ? kind : rng.Next(-9, 9) is var low ? $"{kind} in {low}..={low + rng.Next(1, 20)}" : "";
            string[] types = [Limits(), Limits(), Limits()];
            string Number(int low, int high) => kind == "unit64" ? Any("0.5", "0.25", "1") : $"{rng.Next(low, high)}";
            string Sum(string a, string b, string c) => Any(a, a, $"{a} + {Number(1, 4)}", $"{a} + {b}", $"{a} - {c}", $"2 * {a}");
            string Said(string a, string b, string c) => $"{Sum(a, b, c)} {Any("<", "<=", ">", ">=", "==")} {Any(b, b, $"{b} - {Number(1, 4)}", c, Number(-9, 30))}";
            string[] facts = [.. Enumerable.Range(0, rng.Next(1, 3)).Select(_ => Said(Any("x", "y"), Any("y", "z"), "z"))];
            string Reads(string mark, string a, string b, string c) => $"let {mark}1 = {a} - {b} let {mark}2 = {b} - {c} let {mark}3 = {a} + {b} - {c} let {mark}4 = {a} - 2 * {c} let {mark}5 = {c} - {a} ";
            var (gives, promise) = Any(("x", ""), ("y - x", " and result == y - x"), ("y - x", " and result + x <= y"), ("min(x, y)", " and result <= y"), ("min(x, y)", " and result <= x"), ("x + y", " and result - x == y"), ("max(y, z) - 1", ""),
                ("max(y, z) - 1", " and result < z + 20"), ("x - 1", " and result < x"), (Any("x", "y", "z"), $" and result {Any("<", "<=", ">=", "==")} {Any("x", "y", "x + y", "z + 1")}"));
            var call = $"g{n}(x = {Any("a", "a", "b", "a + 1")}, y = {Any("b", "b", "a", "b - 1")}, z = c)";
            var asks = string.Join(" and ", facts.Select(f => f.Replace("x", "a", StringComparison.Ordinal).Replace("y", "b", StringComparison.Ordinal).Replace("z", "c", StringComparison.Ordinal)));
            return $"fn g{n}(x: {types[0]}, y: {types[1]}, z: {types[2]}) -> {(kind == "wide" ? "fixed64" : kind)} where {string.Join(" and ", facts)}{promise} {{ {Reads("r", "x", "y", "z")}return {gives} }} "
                + $"fn c{n}(a: {types[0]}, b: {types[1]}, c: {types[2]}) {{ if {asks} {{ let k = g{n}(x = a, y = b, z = c) {Reads("s", "k", "a", "b")}}} "
                + (rng.Next(2) == 0 ? $"let o = {call} else {{ return }} {Reads("t", "o", "b", "c")}{Reads("u", "a", "b", "c")}" : "") + "}";
        }
        return ["module Facts", .. Enumerable.Range(0, 40).Select(Function)];
    }

    /// <summary>
    /// Loops that move names against each other: what holds between two of them before the loop and after one turn is believed in each turn and behind the
    /// loop. Some turns break it only at the last value, some only where the loop is left or a turn is cut short. Half of the names lie near an end of their
    /// type, where `sat`, `wrap` and a fixed-point sum keep no distance.
    /// </summary>
    static string[] Relations(Random rng) {
        T Any<T>(params T[] of) => of[rng.Next(of.Length)];
        string Function(int n) {
            var kind = Any("i64", "i64", "i64", "i8", "u8", "fixed64", "fixed64", "unit64");
            var (whole, far) = (kind[0] is 'i' or 'u' && kind != "unit64", kind != "i64");
            var high = rng.Next(2) == 0;
            string Limits() => kind switch {
                "i64" => rng.Next(-9, 9) is var low ? $"i64 in {low}..={low + rng.Next(1, 20)}" : "",
                "i8" => high ? $"i8 in {rng.Next(118, 123)}..={rng.Next(123, 128)}" : $"i8 in {rng.Next(-128, -123)}..={rng.Next(-123, -118)}", "u8" => high ? $"u8 in {rng.Next(246, 251)}..={rng.Next(251, 256)}" : $"u8 in {rng.Next(5)}..={rng.Next(5, 10)}",
                "unit64" => high ? $"unit64 in {Any("1.5", "1.25")}..={Any("1.75", "1.99")}" : $"unit64 in -2..={Any("-1.75", "-1.5")}",
                _ => high ? $"fixed64 in 14073748835532{rng.Next(5)}..=14073748835532{rng.Next(5, 8)}" : $"fixed64 in -14073748835532{rng.Next(5, 8)}..=-14073748835532{rng.Next(5)}",
            };
            string Name() => Any("v", "w", "v", "w", "u");
            string Number() => kind switch { "i64" => $"{rng.Next(-9, 12)}", "u8" => $"{rng.Next(0, 12)}", "unit64" => Any("0.5", "-0.5", "1", "0"), _ => $"{rng.Next(-9, 12)}" };
            string Beside() => Any("a", "b", Number(), Name());
            string By() => kind == "unit64" ? Any("0.5", "0.25", "1") : $"{rng.Next(1, 3)}";
            // Whole numbers near an end stop there or go around.
            string Held(string sum) => whole && far ? $"{Any("sat", "sat", "wrap")}({sum})" : sum;
            string Step() => Any($"{Held($"{Name()} {Any("+=", "-=")} {By()}")} ", $"{Name()} = {Any(Name(), Name(), Held($"{Name()} + {By()}"), Held($"{Name()} - {By()}"))} ", $"{Name()} = {Any("min", "max")}({Name()}, {Beside()}) ", $"{Name()} = {Beside()} ", Own("v"), Own("w"));
            // A name that is written from itself and others: in its value it means what it was.
            string Own(string x) => far ? $"{x} = {Any(Held($"{x} + {Beside()}"), Held($"{x} - {Beside()}"), Held($"{Beside()} - {x}"), Held($"{x} + {By()}"), Held($"{x} - {By()}"), $"max({x}, {Beside()})")} " : $"{x} = {Any($"{x} + {Beside()}", $"{x} - {Beside()}", $"{Beside()} - {x}", $"sat({x} + {rng.Next(1, 3)})", $"sat({x} - {rng.Next(1, 3)})", $"{x} + {rng.Next(1, 3)} * {Name()}", $"{x} / {rng.Next(1, 4)}", $"{x} + (u - {x}) / 2", $"max({x}, {Beside()}) + 1")} ";
            string Asked() => $"{Name()} {Any("<", "<=", ">", ">=", "==")} {Beside()}{Any("", "", $" - {By()}", $" + {By()}")}";
            // A block runs an unknown number of times, so its steps say how they stay inside the type.
            string Block() => $"each(count = {rng.Next(3)}, do = (j) {{ {Any($"{Name()} = {Any("min", "max")}({Name()}, {Beside()}) ", $"{Name()} = {Beside()} ", Own("v"), Own("w"))}}}) ";
            string Turn() => string.Concat(Enumerable.Range(0, rng.Next(2, 5)).Select(_ => rng.Next(5) switch {
                0 => Step(), 4 => Block(), 1 => $"if {Asked()} {{ {Step()}}} ", 2 => $"if {Asked()} {{ {Step()}}} else {{ {Step()}}} ", _ => $"if {Asked()} {{ {Any("", Step())}{Any("break", "break", "continue")} }} ",
            }));
            string Reads(string mark) => $"let {mark}1 = v - w let {mark}2 = w - u let {mark}3 = v - a let {mark}4 = b - w let {mark}5 = v + w - u ";
            var middle = !far && rng.Next(4) == 0 ? $"while v < w bound {rng.Next(5, 40)} else {{ return }} {{ let m = {Any("v + (w - v) / 2", "v + (w - v) / 3", "v + ((w - v) >> 1)")} let p = w - m let q = m - v {Any("if m < u", "if m < b")} {{ v = m{Any(" + 1", " + 1", "")} }} else {{ w = m{Any("", "", " - 1")} }} }} " : null;
            var loop = middle ?? (rng.Next(3) == 0 ? $"while {Asked()} bound {rng.Next(3, 30)} else {{ return }} {{ {Reads("r")}{Turn()}}} " : $"for i in 0..{Any("5", "n")} {{ {Reads("r")}{Turn()}}} ");
            return $"fn c{n}(a: {Limits()}, b: {Limits()}, n: u32 in 0..=9) {{ var v: {kind} = {Any("a", "b", kind == "i64" ? $"{rng.Next(-5, 6)}" : "a")} var w: {kind} = {Any("b", "a", "v", Held($"v + {By()}"), "max(a, b)")} var u = {Any("a", "b", "v", "w")} "
                + $"{Any("", $"if {Asked()} {{ return }} ")}{Any("", Own("v") + $"let k: {kind} = {Held($"a + {By()}")} let l: {kind} = {Held($"b + {By()}")} ")}{loop}{Reads("s")}}}";
        }
        return ["module Relations fn each(count: u32 in 0..=9, do: fn(j: u32)) { for j in 0..count { do(j = j) } }", .. Enumerable.Range(0, 40).Select(Function)];
    }

    /// <summary>
    /// Structs that say facts of their members: made, handed over by value and by reference, written a member at a time, and read again after other writes.
    /// What the checker believes of two members beside each other has to hold in every struct that a caller could hand over.
    /// </summary>
    static string[] Members(Random rng) {
        T Any<T>(params T[] of) => of[rng.Next(of.Length)];
        string Function(int n) {
            var type = Any("i64 in -20..=20", "i64 in -20..=20", "fixed64 in -20..=20", "fixed64", "fixed64x2 in -20..=20", "fixed64x2", "unit64");
            // A comparison of vectors says it of each lane.
            string Each(string compared) => type.StartsWith("fixed64x2", StringComparison.Ordinal) ? $"all({compared})" : compared;
            string Number(int low, int high) => type == "unit64" ? Any("0.5", "0.25", "1") : $"{rng.Next(low, high)}";
            string Fact(string a, string b) => Each($"{a}{Any("", "", $" + {Number(1, 4)}", " + top")} {Any("<", "<=", "<=", ">=")} {b}{Any("", "", $" + {Number(0, 9)}")}");
            var says = Any(Each("low <= high"), Fact("low", "high"), $"{Fact("low", "high")} and {Fact("high", "top")}", $"{Each("low <= high")} and {Each("high <= top")}", Each("low + top <= high"), "used <= length(room)");
            var made = $"struct S{n} {{ low: {type} high: {type} top: {type} used: u64 in 0..=9 room: [u8] }} where {says}";
            string Of(string s) => $"{s}.{Any("low", "high", "low", "high", "top")}";
            string Reads(string mark, string s) => $"let {mark}1 = {s}.high - {s}.low let {mark}2 = {s}.low - {s}.high let {mark}3 = {s}.top - {s}.high let {mark}4 = {s}.low + {s}.top - {s}.high let {mark}5 = length({s}.room) let {mark}6 = i64({mark}5) - i64({s}.used) ";
            string Held(string value) => type.Contains(" in ", StringComparison.Ordinal) ? $"clamp({value})" : value;
            string Value(string s) => Any(Of(s), "x", Held($"{Of(s)} + {Number(-2, 3)}"), Held($"{Of(s)} + x"), Held($"{Of(s)} - {Of(s)}"), $"min({Of(s)}, {Of(s)})", $"max({Of(s)}, x)");
            string Lane(string s) => $"{s}.{Any("x", "y")}";
            string Write(string s) => type.StartsWith("fixed64x2", StringComparison.Ordinal) && rng.Next(3) == 0 ? $"{Lane(Of(s))} = {Lane(Any(Of(s), "x"))} " : rng.Next(5) == 0 ? $"{s}.used = {Any("0", $"min({s}.used + 1, 9)", $"{s}.used / 2")} " : $"{Of(s)} = {Value(s)} ";
            string Some(string s) => rng.Next(3) == 0 ? $"if {Each($"{Of(s)} {Any("<", "<=", "==")} {Any(Of(s), "x")}")} {{ {Write(s)}}} " : Write(s);
            // Moved as a whole, the members keep their distance, unless one of them stops at the end of the type.
            var parts = rng.Next(3) == 0 && !type.Contains(" in ", StringComparison.Ordinal) ? "low = v.low + x, high = v.high + x, top = v.top + x" : $"low = {Value("w")}, high = {Value("v")}, top = {Value("v")}";
            return $"{made} fn m{n}(s: &S{n}, t: &S{n}, v: S{n}, x: {type}) {{ {Reads("a", "s")}{Some("s")}{Reads("b", "s")}{Any(Some("t"), "t.top = x ", "")}{Reads("c", "s")}{Reads("d", "v")}{Reads("e", "t")}}} "
                + $"fn n{n}(v: S{n}, x: {type}) {{ var w = v {Some("w")}{Reads("a", "w")}let u = S{n}({parts}, used = v.used, room = v.room) else {{ return }} {Reads("b", "u")}}}";
        }
        return ["module Members", .. Enumerable.Range(0, 40).Select(Function)];
    }

    static Tally Round(int kind, int seed, int round) =>
        Asked(Drawn[kind].Lines(new Random((seed * 1009 + round) * Drawn.Length + kind)), Drawn[kind].Runs, seed + round, $"seed {seed}, {Drawn[kind].Name} {round}");

    public static void Hold() => Hold(1, 3, 1, 50);

    public static void Hold(int seed, int rounds, int runs, int most) {
        var said = new List<string>();
        void Say(string name, Tally t) {
            Assert.True(t.Functions > 3 * t.Left.Count, $"seed {seed}, {name}: only {t.Functions} functions ran, and {t.Left.Count} did not: {string.Join(", ", t.Left.Take(20))}");
            Assert.True(t.PuckHeld > 0, $"seed {seed}, {name}: no claim of the checker in Puck was tested. {t.Missing.FirstOrDefault()}");
            var undrawn = t.Undrawn == 0 ? "" : $" ({t.Undrawn} draws gave neither checker a call)";
            said.Add($"{name}: C# {t.Functions} functions, {t.Calls} calls, {t.Held} values; Puck {t.PuckFunctions} functions, {t.PuckCalls} calls, {t.PuckHeld} values{undrawn}{(t.Left.Count == 0 ? "" : $" ({t.Left.Count} of std not run)")}");
            foreach (var line in t.Missing.Order(StringComparer.Ordinal)) Console.WriteLine($"front/ranges-hold: Puck stopped at {line}");
        }
        foreach (var (kind, k) in Drawn.Select((d, k) => (d, k))) {
            var tally = new Tally();
            Each(rounds, round => {
                var own = Round(k, seed, round);
                lock (tally) tally.Add(own);
            });
            Say(kind.Name, tally);
        }
        Say("node and std", Standard(seed, runs, most));
        Console.WriteLine($"front/ranges-hold: seed {seed}; {string.Join("; ", said)}");
    }
}
