using System.Numerics;
using System.Text;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Estimates <c>workload</c> blocks for a module (<c>spec/lang.md</c>, "Documentation"; <c>spec/budget.md §2</c>) by drawing seeded inputs, running them in the interpreter, and timing the resulting call copy with measured branch probabilities and loop iteration counts.
/// </summary>
public static class Usuals {
    /// <summary>Number of accepted inputs required per block estimate.</summary>
    public const int Cases = 1000;
    /// <summary>Maximum draw multiplier before refusing a block for rejecting more than half its draws.</summary>
    const int Draws = 2;

    /// <summary>Timing estimate in picoseconds, measured workload statistics, and optional refusal reason for one <c>workload</c> block.</summary>
    /// <param name="Jumps">True-branch ratios for non-synthetic branches in code order.</param>
    /// <param name="None">Fraction of calls returning <c>none</c>, or null if the function is not optional.</param>
    /// <param name="Turns">Average iteration count per loop in the call copy.</param>
    public sealed record Priced(string Function, string? Name, ulong Usual, ulong Longest, double Redraws, double? None, IReadOnlyList<double> Jumps, IReadOnlyList<double> Turns,
        FunctionSymbol Block, string? Refused = null) {
        /// <summary>Returns the <c>X010</c> diagnostic when too many draws are rejected, or null if estimated.</summary>
        public Diagnostic? Refusal => Refused is { } why
            ? new("X010", Block.Syntax.Tree.Source, Block.Syntax.Span, new($"`workload` block of `{Function}` rejected too many inputs") {
                Note = why,
                Help = "Narrow parameter ranges so at least half reach the call.",
            }, [])
            : null;

        /// <summary>Replays recorded world calls through this block's call copy using the record's parameter names and tuples.</summary>
        public Func<IReadOnlyList<string>, IEnumerable<(string Values, ulong Count)>, Replay>? Again { get; init; }

        /// <summary>Formats workload statistics for <c>spec/prices.txt</c>.</summary>
        public string Shares {
            get {
                var said = new List<string>();
                if (Jumps.Count > 0) said.Add("jumps " + string.Join(" ", Jumps.Select(j => j.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture))));
                if (None is { } none) said.Add($"none {none.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}");
                if (Turns.Count > 0) said.Add("turns " + string.Join(" ", Turns.Select(t => t.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture))));
                if (Redraws > 0) said.Add($"redraws {Redraws.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}");
                return string.Join(", ", said);
            }
        }
    }

    /// <summary>Returns whether <paramref name="name"/> is a <c>workload</c> input-generator block (not its call copy).</summary>
    public static bool IsBlock(string name) => name.Contains(FunctionSymbol.Usual, StringComparison.Ordinal) && !name.EndsWith(FunctionSymbol.Copy, StringComparison.Ordinal);

    /// <summary>Splits a <c>workload</c> block name into its target function name and optional block name.</summary>
    public static (string Function, string? Name) Beside(string block) {
        var at = block.IndexOf(FunctionSymbol.Usual, StringComparison.Ordinal);
        var rest = block[(at + FunctionSymbol.Usual.Length)..];
        return (block[..at], rest.StartsWith('.') ? rest[1..] : null);
    }

    /// <summary>Estimates every <c>workload</c> block of <paramref name="module"/> independently.</summary>
    /// <param name="woven">False keeps every call out-of-line (<see cref="Inliner.Run"/>'s <c>keep</c>) so each reachable callee is estimated separately (<c>puckc prices --weave</c>).</param>
    public static List<Priced> Price(IReadOnlyDictionary<string, ModuleProduct> modules, ModuleProduct module, X64.Core core, X64.Tier tier, bool woven = true) {
        if (module.Examples is not { } examples || !examples.Functions.Any(f => IsBlock(f.Name))) return [];
        var pir = Lowering.Lower(examples);
        Module Linked(string root) => Bodies.Linked(pir, [root], n => modules.GetValueOrDefault(n)?.Pir);
        var all = examples.Functions.Where(f => IsBlock(f.Name)).Select(f => One(f, Linked(f.Name),
            Inliner.Run(WorkedOut.In(Linked(f.Name + FunctionSymbol.Copy)), [f.Name + FunctionSymbol.Copy], woven ? null : _ => true), modules, core, tier)).ToList();
        if (!Plants.Has(Plants.Blended)) return all;
        // Fault injection: averages estimates across all blocks of a function for test verification.
        return [.. all.GroupBy(p => p.Function).SelectMany(g => g.Select(p => p with { Usual = (ulong)g.Average(o => (double)o.Usual) }))];
    }

    static Priced One(FunctionSymbol block, Module prepare, Module copy, IReadOnlyDictionary<string, ModuleProduct> modules, X64.Core core, X64.Tier tier) {
        var (function, name) = Beside(block.Name);
        var call = block.Name + FunctionSymbol.Copy;
        var cases = new List<(BigInteger[][] Args, (byte[], int) Stacked)>();
        BigInteger[][]? caught = null;
        var stacked = (Array.Empty<byte>(), 0);
        // One memory for both: views and references that the lines make point into it, and the copy reads them there.
        var memory = new byte[1 << 16];
        Interpreter? draws = null;
        draws = new Interpreter(prepare, memory) { MemoryBase = 4096, Calling = (to, args) => { if (to == call) (caught, stacked) = (args, draws!.Stacked); } };
        var parameters = block.Parameters.SkipLast(1).ToList();
        var random = Pcg32.Seed(Seed(block.Name), 1);
        var (drawn, redrawn) = (0, 0);
        while (cases.Count < Cases && drawn < Draws * Cases) {
            drawn++;
            caught = null;
            draws.Steps = 10_000_000;
            var given = parameters.SelectMany(p => Registers(p.Type, Draw(p.Type, ref random))).Append([4096]).ToArray();
            var line = draws.Call(block.Name, given)[0][0];
            if (line != 0 || caught is null) {
                redrawn++;
                continue;
            }
            cases.Add((caught, stacked));
        }
        var redraws = drawn == 0 ? 0 : (double)redrawn / drawn;
        if (cases.Count < Cases) {
            return new(function, name, 0, 0, redraws, null, [], [], block, $"Only {cases.Count} of {drawn} draws reached the call (at least {Cases} required).");
        }

        // Run the call copy over accepted inputs to record branch ratios and loop iterations.
        var maybe = copy.Functions.First(f => f.Name == call).Results is [.., { Kind: Kind.Bool }] && Returns(copy, call);
        var own = Measured(copy, call, memory, maybe, cases.Select(c => (c.Args, (Action<Interpreter>)(r => r.Stacked = c.Stacked), 1.0)));
        // Fault injection: counts rejected draws as accepted cases so ratios skew low for test verification.
        var scale = (double)cases.Count / (cases.Count + (Plants.Has(Plants.RedrawAsCase) ? redrawn : 0));
        var shared = own.Shared(copy, scale);
        var cost = Costed(shared, call, modules, core, tier);

        Replay Again(IReadOnlyList<string> names, IEnumerable<(string Values, ulong Count)> tuples) => Replayed(copy, call, modules, names, tuples, core, tier, own, scale);
        return new(function, name, cost.Time(call, false), cost.Time(call, true), redraws, maybe ? own.Nones / own.Cases * scale : null, Jumps(shared), Turns(shared), block) {
            Again = Again,
        };
    }

    // Replay recorded calls using CallRecords.Shape names: views allocate zeroed buffers of recorded length, and references populate read offsets.
    // Arguments compiled into the call copy as constants are excluded from replay inputs and returned in Written.
public static Replay Replayed(Module copy, string call, IReadOnlyDictionary<string, ModuleProduct> modules, IReadOnlyList<string> names,
    IEnumerable<(string Values, ulong Count)> tuples, X64.Core core, X64.Tier tier) => Replayed(copy, call, modules, names, tuples, core, tier, null, 1);

static Replay Replayed(Module copy, string call, IReadOnlyDictionary<string, ModuleProduct> modules, IReadOnlyList<string> names,
    IEnumerable<(string Values, ulong Count)> tuples, X64.Core core, X64.Tier tier, Measure? own, double scale) {
        var memory = new byte[1 << 16];
        var maybe = copy.Functions.First(f => f.Name == call).Results is [.., { Kind: Kind.Bool }] && Returns(copy, call);
        var fn = copy.Functions.First(f => f.Name == call);
        var ps = fn.Params;
        var shape = CallRecords.Shape(copy, fn);
        var place = names.Select((n, k) => (n, k)).ToDictionary(x => x.n, x => x.k, StringComparer.Ordinal);
        var taken = shape.Where(i => i.Kept && i.Through is null).Select(i => i.Name).ToHashSet(StringComparer.Ordinal);
        var written = names.Where(n => !n.Contains('[') && !taken.Contains(n)).ToList();
        var all = tuples.ToList();
        var calls = all.Aggregate(0UL, (t, x) => t + x.Count);
        if (shape.FirstOrDefault(i => i.Kept && i.Through is null && !place.ContainsKey(i.Name)) is { } missing) {
            return new([], [], Costed(copy, call, modules, core, tier).Time(call, false), calls, 0, written, $"record is missing argument `{missing.Name}`");
        }
        var fed = new List<(BigInteger[][], Action<Interpreter>, double)>();
        var replayed = 0UL;
        foreach (var (values, count) in all) {
            var given = values.Length == 0 ? [] : values.Split(", ").Select(v => v.TrimStart('(').TrimEnd(')').Split(' ').Select(x => BigInteger.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray()).ToArray();
            BigInteger[] Given(string name) => given[place[name]];
            var bytes = new byte[memory.Length];
            var at = 0L;
            long Take(long size) {
                var start = at;
                at += (Math.Max(size, 1) + 15) / 16 * 16;
                return start;
            }
            var args = new BigInteger[ps.Count][];
            for (var i = 0; i < ps.Count && at <= bytes.Length; i++) {
                var p = ps[i];
                if (p.Type.Kind != Kind.Ptr) {
                    args[i] = shape.First(x => x.Param == i && x.Through is null).Name is var n ? Given(n) : [0];
                } else if (p.Name.EndsWith("'0", StringComparison.Ordinal) && i + 1 < ps.Count && ps[i + 1].Name == p.Name[..^1] + "1") {
                    var stem = p.Name[..^2];
                    var length = (long)Given(stem + ".length")[0];
                    var width = shape.FirstOrDefault(x => x.Param == i && x.Through is null && x.Type.Kind == Kind.Ptr)?.Width ?? 1;
                    var start = Take(length * width);
                    args[i] = [4096 + start];
                    // Populate recorded integer views to preserve sortedness and key bit span.
                    if (place.ContainsKey(stem + ".sorted") && at <= bytes.Length) Fill(bytes, start, length * width, (int)Given(stem + ".width")[0], (int)Given(stem + ".span")[0], Given(stem + ".sorted")[0] == 1, values);
                } else {
                    var through = shape.Where(x => x.Param == i && x.Through is not null).ToList();
                    // Nothing says how much lies at a bare address but a `count` beside it, in bytes.
                    var counted = through.Count == 0 && place.TryGetValue("count", out var said) ? (long)BigInteger.Min(given[said][0], memory.Length + 1) : 0;
                    var start = Take(Math.Max(counted, through.Select(x => (long)x.Through!.Value + x.Type.Kind.Size * x.Type.Lanes).DefaultIfEmpty(16).Max()));
                    args[i] = [4096 + start];
                    foreach (var x in through) {
                        if (start + x.Through!.Value + 8 > bytes.Length) break;
                        if (x.Kept && place.ContainsKey(x.Name)) Poke(bytes, start + x.Through.Value, x.Type, Given(x.Name));
                        else if (place.TryGetValue($"{p.Name}[{x.Through}].length", out var k)) {
                            var buffer = Take((long)given[k][0]);
                            if (at <= bytes.Length) BitConverter.TryWriteBytes(bytes.AsSpan((int)(start + x.Through.Value), 8), (ulong)(4096 + buffer));
                        }
                    }
                }
            }
            if (at > bytes.Length) continue;
            fed.Add((args, r => {
                bytes.CopyTo(memory, 0);
                r.Stacked = (Array.Empty<byte>(), 0);
            }, count));
            replayed += count;
        }
        var again = Measured(copy, call, memory, maybe, fed);
        var (questions, loops) = (new List<(double, double)>(), new List<(double, double)>());
        foreach (var (i, (part, whole)) in (own?.Seen ?? []).Where(x => x.Value.Whole > 0 && again.Seen.TryGetValue(x.Key, out var w) && w.Whole > 0)) {
            var (p, w) = again.Seen[i];
            if (i is If { Answers: not Answers.Mostly }) questions.Add((part / whole * scale, p / w));
            if (i is Loop) loops.Add((part / whole, p / w));
        }
        return new(questions, loops, Costed(again.Shared(copy, 1), call, modules, core, tier).Time(call, false), calls, replayed, written, null);
    }

    /// <summary>What a call of a function takes as the worlds call it: alone, and with the arguments of <paramref name="Names"/> compiled in.</summary>
    /// <param name="Alone">The usual time in picoseconds.</param>
    /// <param name="Written">The usual time in picoseconds with the arguments compiled in that every recorded call site writes out, or null if there are none.</param>
    /// <param name="Names">Those arguments, by the record's <c>written</c> list.</param>
    public sealed record ByWorlds(ulong Alone, ulong? Written, IReadOnlyList<string> Names);

    /// <summary>
    /// Times <paramref name="function"/> of <paramref name="module"/> by what the records counted while the worlds ran: how often each of its branches held,
    /// how many turns each of its loops took and how wide its quotients were, and the same in the standard functions that it calls. No call is run again.
    /// </summary>
    public static ByWorlds Worlds(ModuleProduct module, string function, IReadOnlyDictionary<string, ModuleProduct> modules, IReadOnlyDictionary<string, CallRecords.Pool> pooled, X64.Core core, X64.Tier tier) {
        var linked = Counted(Bodies.Linked(module.Pir!, [function], n => modules.GetValueOrDefault(n)?.Pir), module.Name, pooled);
        ulong Timed(Module m, string call) => Costed(Inliner.Run(WorkedOut.In(m), [call]), call, modules, core, tier).Time(call, false);
        var alone = Timed(linked, function);
        var pool = pooled[$"{module.Name}.{function}"];
        var f = linked.Functions.First(x => x.Name == function);
        var place = pool.Names.Select((n, k) => (n, k)).ToDictionary(x => x.n, x => x.k, StringComparer.Ordinal);
        var given = CallRecords.Shape(linked, f).Where(i => i.Kept && i.Through is null && !i.Name.EndsWith(".length", StringComparison.Ordinal) && place.ContainsKey(i.Name) && pool.Written.Contains(i.Name)).ToList();
        if (given.Count == 0) return new(alone, null, []);
        var (sum, weight) = (0.0, 0.0);
        var split = pool.Tuples.Select(t => (Values: t.Values.Split(", "), t.Count));
        foreach (var group in split.GroupBy(t => string.Join(", ", given.Select(i => t.Values[place[i.Name]])))) {
            var values = group.First().Values;
            var kept = f.Keeping(k => given.All(i => i.Param != k));
            List<Instr> body = [];
            var args = f.Params.Select((p, k) => {
                if (given.FirstOrDefault(i => i.Param == k) is not { } w) return p;
                var constant = new Value(p.Name + "'written", p.Type);
                var lanes = values[place[w.Name]].TrimStart('(').TrimEnd(')').Split(' ').Select(x => BigInteger.Parse(x, System.Globalization.CultureInfo.InvariantCulture));
                body.Add(new Const(constant, lanes.Select(x => (UInt128)(x & ((BigInteger.One << 128) - 1))).ToArray()));
                return constant;
            }).ToArray();
            var results = f.Results.Select((t, k) => new Value($"record'result'{k}", t)).ToArray();
            body.Add(new Call(results, function, args));
            body.Add(new Return(results));
            const string With = "record'with";
            var with = kept with { Name = With, Body = kept.Body with { Body = body.ToArray() } };
            var calls = group.Aggregate(0UL, (x, t) => x + t.Count);
            (sum, weight) = (sum + Timed(linked with { Functions = linked.Functions.Append(with).ToArray() }, With) * (double)calls, weight + calls);
        }
        return new(alone, (ulong)(sum / weight), [.. given.Select(i => i.Name)]);
    }

    /// <summary>
    /// <paramref name="linked"/> with the counts of the records on the branches and loops of each function that has them; a name without a module is one of <paramref name="root"/>.
    /// A record counts a condition of several parts as a whole: its first part gets the whole share, so that the jumps together go as often as the condition holds.
    /// </summary>
    static Module Counted(Module linked, string root, IReadOnlyDictionary<string, CallRecords.Pool> pooled) => linked with {
        Functions = linked.Functions.Select(f => {
            var name = f.Name.Contains('.') ? f.Name : $"{root}.{f.Name}";
            // A helper of a module that the worlds call, without a record of its own, is one that they never came to. A function that no recording build keeps
            // as a call (<see cref="CallRecords.Recording.Keepable"/>) says nothing by that.
            if (!pooled.TryGetValue(name, out var pool)) {
                return !CallRecords.Recording.Keepable(f) ? f : f with { Body = Mapped(f.Body, i => i is Loop l ? l with { Usual = 0 } : i) };
            }
            var places = CallRecords.Places(f).ToList();
            var many = places.ToLookup(p => (p.What, p.At));
            var had = new Dictionary<Instr, CallRecords.Count>(ReferenceEqualityComparer.Instance);
            foreach (var (i, what, at, nth) in places) {
                if (pool.Counts.TryGetValue((what, at), out var each)) had[i] = each.Length == many[(what, at)].Count() ? each[nth] : CallRecords.Count.Sum(each);
            }
            var made = Rewrite.All(f.Body).Where(i => i is Compare or Unary or Binary).ToDictionary(i => i.Defines.First().Name, StringComparer.Ordinal);
            var parts = new Dictionary<Instr, double>(ReferenceEqualityComparer.Instance);
            void Part(Value condition, double holds) {
                switch (made.GetValueOrDefault(condition.Name)) {
                    case Compare c: parts.TryAdd(c, holds); break;
                    case Unary n: Part(n.A, 1 - holds); break;
                    case Binary { Op: Arith.And or Arith.Or } b:
                        Part(b.A, holds);
                        Part(b.B, b.Op == Arith.And ? 1 : 0);
                        break;
                }
            }
            foreach (var (i, asked) in had) {
                if (i is If x && asked.Whole > 0 && made.GetValueOrDefault(x.Cond.Name) is not Compare) Part(x.Cond, asked.Mean);
            }
            return f with { Body = Mapped(f.Body, i => i switch {
                If x when had.TryGetValue(x, out var asked) && asked.Whole > 0 => x with { Holds = asked.Mean },
                Loop l when had.TryGetValue(l, out var turned) => l with { Usual = turned.Mean },
                Binary b when had.TryGetValue(b, out var divided) && divided.Whole > 0 => b with { Bits = (int)Math.Round(divided.Mean) },
                Compare c when parts.TryGetValue(c, out var holds) => c with { Holds = holds },
                _ => i,
            }) };
        }).ToArray(),
    };

    /// <summary>Accumulates weighted branch true/evaluated counts, loop iteration counts, and division quotient bit widths across replayed calls.</summary>
    sealed class Measure {
        public readonly Dictionary<Instr, (double Part, double Whole)> Seen = new(ReferenceEqualityComparer.Instance);
        /// <summary>Weighted sum of quotient bit lengths and total weight per division instruction.</summary>
        public readonly Dictionary<Binary, (double Bits, double Whole)> Quotients = new(ReferenceEqualityComparer.Instance);
        public double Cases, Nones;

        public void Add(Instr i, double part, double weight) {
            var (p, w) = Seen.GetValueOrDefault(i);
            Seen[i] = (p + part * weight, w + weight);
        }

        public void Divided(Binary b, BigInteger quotient, double weight) {
            var (bits, w) = Quotients.GetValueOrDefault(b);
            Quotients[b] = (bits + (double)BigInteger.Abs(quotient).GetBitLength() * weight, w + weight);
        }

        // Unreached loops get 0 iterations so the estimator does not fall back to the full loop bound.
        public Module Shared(Module copy, double scale) => Mapped(copy, i => i is Binary d && Quotients.TryGetValue(d, out var q) && q.Whole > 0
            ? d with { Bits = (int)Math.Round(q.Bits / q.Whole) }
            : !Seen.TryGetValue(i, out var s) || s.Whole == 0 ? i switch { Loop never => never with { Usual = 0 }, Stack { Used: not null } never => never with { Usual = 0 }, _ => i } : i switch {
                If x => x with { Holds = s.Part / s.Whole * scale },
                Loop l => l with { Usual = s.Part / s.Whole },
                Stack x => x with { Usual = s.Part / s.Whole },
                Compare x => x with { Holds = s.Part / s.Whole * scale },
                Binary x => x with { Holds = s.Part / s.Whole * scale },
                _ => i,
            });
    }

    /// <summary>
    /// The usual time of a world's tick in picoseconds: the world plays <paramref name="ticks"/> ticks from its genesis, alone and without input
    /// (<see cref="CallRecords.Ticked"/>), and each block's tick is timed with the branches and turns that it took, as a <c>workload</c> block's copy is with those of its cases.
    /// </summary>
    /// <param name="cores">The cores that share a loop whose steps are free of each other.</param>
    public static ulong Ticked(IReadOnlyDictionary<string, ModuleProduct> modules, WorldProduct world, ulong ticks, X64.Core core, X64.Tier tier, int cores = 1) {
        var played = new List<(Module Copy, Measure Seen)>();
        CallRecords.Play(modules, world, Puck.Formats.Digest.Of(Encoding.UTF8.GetBytes(world.World)), ticks, (b, m, roots, memory) => {
            var folded = WorkedOut.In(Bodies.Linked(m.Pir!, roots, n => modules.GetValueOrDefault(n)?.Pir));
            var copy = Inliner.Run(cores == 1 ? folded : Splitting.Run(folded, roots, new(), null), roots);
            var seen = new Measure();
            if (b.Tick != Block.None) played.Add((copy, seen));
            return Watched(copy, memory, seen, () => 1);
        });
        return played.Aggregate(0UL, (sum, p) => X64.Pipeline.Saturated(sum, Costed(p.Seen.Shared(p.Copy, 1), "tick", modules, core, tier, cores).Time("tick", false)));
    }

    /// <summary>
    /// The code of <paramref name="world"/> as its image holds it before the passes, with what each branch and loop did while it played <paramref name="ticks"/> ticks alone
    /// (as <see cref="Ticked"/>), and how often a tick the node calls its functions.
    /// </summary>
    internal static List<(string Module, Module Code, Dictionary<string, double> Calls)> Weighed(IReadOnlyDictionary<string, ModuleProduct> modules, WorldProduct world, ulong ticks) {
        var played = new List<(string Module, Module Copy, Measure Seen, Dictionary<string, double> Calls)>();
        CallRecords.Play(modules, world, Puck.Formats.Digest.Of(Encoding.UTF8.GetBytes(world.World)), ticks, (b, m, roots, memory) => {
            var copy = Inliner.Run(WorkedOut.In(Bodies.Linked(m.Pir!, roots, n => modules.GetValueOrDefault(n)?.Pir)), roots);
            var (seen, calls) = (new Measure(), new Dictionary<string, double>(StringComparer.Ordinal));
            if (b.Tick != Block.None) calls["tick"] = 1;
            if (roots.Contains("begin")) calls["begin"] = 1.0 / ticks;
            played.Add((m.Name, copy, seen, calls));
            return Watched(copy, memory, seen, () => 1);
        });
        return [.. played.Select(p => (p.Module, p.Seen.Shared(p.Copy, 1), p.Calls))];
    }

    /// <summary>
    /// The functions of the library that the node called itself while it ran <paramref name="worlds"/>, by the records: the code of each, with what it calls inlined into it
    /// and with the counts of the records on its branches and loops, and how often a tick the node calls it.
    /// </summary>
    internal static IEnumerable<(string Module, Module Code, Dictionary<string, double> Calls)> Noded(IReadOnlyDictionary<string, ModuleProduct> library, string home, IReadOnlyCollection<string> worlds) {
        var pooled = CallRecords.Pooled(home, (world, how) => how == CallRecords.ByNode && worlds.Contains(world));
        var known = pooled.Where(p => library.ContainsKey(p.Key[..p.Key.IndexOf('.')])).ToDictionary(p => p.Key, p => (Calls: p.Value.Calls / (double)CallRecords.Ticks, Module: p.Key[..p.Key.IndexOf('.')], Name: p.Key[(p.Key.IndexOf('.') + 1)..]), StringComparer.Ordinal);
        var code = known.Where(k => library[k.Value.Module].Pir!.Functions.Any(f => f.Name == k.Value.Name))
            .ToDictionary(k => k.Key, k => Counted(Bodies.Linked(library[k.Value.Module].Pir!, [k.Value.Name], n => library.GetValueOrDefault(n)?.Pir), k.Value.Module, pooled), StringComparer.Ordinal);
        // A record holds all calls of a function. What the library calls itself is in the code of its caller, and the rest is the node's.
        var inside = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (name, module) in code) {
            UsedPieces.Walk(module.Functions.First(f => f.Name == known[name].Name).Body, known[name].Calls, (i, often, _) => {
                if (i is not Call c) return;
                var callee = c.Callee.Contains('.') ? c.Callee : $"{known[name].Module}.{c.Callee}";
                inside[callee] = inside.GetValueOrDefault(callee) + often;
            });
        }
        foreach (var (name, module) in code) {
            if (known[name].Calls - inside.GetValueOrDefault(name) is var own && own < 0.001) continue;
            string[] root = [known[name].Name];
            yield return (known[name].Module, Inliner.Run(WorkedOut.In(module), root), new(StringComparer.Ordinal) { [root[0]] = own });
        }
    }

    /// <summary>An interpreter of <paramref name="copy"/> that counts into <paramref name="m"/> each branch, turn, clearing and quotient, at the weight of the moment.</summary>
    static Interpreter Watched(Module copy, byte[] memory, Measure m, Func<double> weight) => new(copy, memory) {
        MemoryBase = CallRecords.Begins,
        Chose = (i, holds) => m.Add(i, holds ? 1 : 0, weight()),
        Turned = (l, n) => m.Add(l, n, weight()),
        Cleared = (s, bytes) => m.Add(s, (bytes + 15) / 16, weight()),
        Divided = (b, q) => m.Divided(b, q, weight()),
        Valued = (i, v) => {
            if (i is Compare or Binary { Result.Type.Kind: Kind.Bool, Result.Type.Lanes: 1 }) m.Add(i, v[0].IsZero ? 0 : 1, weight());
        },
    };

    static Measure Measured(Module copy, string call, byte[] memory, bool maybe, IEnumerable<(BigInteger[][] Args, Action<Interpreter> Prepare, double Weight)> cases) {
        var m = new Measure();
        var weight = 1.0;
        var run = Watched(copy, memory, m, () => weight);
        // A module that keeps state in a cell answers a call by what earlier calls left there (Cpu.features caches what cpuid said): each case runs once
        // unweighed first, so that the measured runs see the state that a run of the worlds has after its first calls.
        var all = cases.ToList();
        if (copy.Cells.Count > 0) {
            weight = 0;
            foreach (var (args, prepare, _) in all) {
                run.Steps = 10_000_000;
                prepare(run);
                run.Call(call, args);
            }
        }
        foreach (var (args, prepare, w) in all) {
            weight = w;
            run.Steps = 10_000_000;
            // The lines' `stack` buffers, as they were when the call was made: views among the arguments point into them.
            prepare(run);
            var results = run.Call(call, args);
            m.Cases += w;
            if (maybe && results[^1][0].IsZero) m.Nones += w;
        }
        return m;
    }

    /// <summary>Populates an integer view buffer of element byte width <paramref name="width"/>: ascending across <paramref name="span"/> bits when sorted, otherwise randomly drawn within them.</summary>
    static void Fill(byte[] bytes, long start, long length, int width, int span, bool sorted, string seed) {
        var count = Math.Min(length / Math.Max(width, 1), (bytes.Length - start) / Math.Max(width, 1));
        var top = span >= 64 ? ulong.MaxValue : (1UL << span) - 1;
        var random = Pcg32.Seed(Seed(seed), 2);
        for (var k = 0L; k < count; k++) {
            var v = sorted ? (ulong)((System.UInt128)top * (ulong)k / (ulong)Math.Max(count - 1, 1)) : ((ulong)random.Next() << 32 | random.Next()) & top;
            for (var b = 0; b < width; b++) bytes[start + k * width + b] = (byte)(v >> (8 * b));
        }
    }

    /// <summary>Writes a value of <paramref name="t"/> lane by lane, little-endian, as the interpreter reads it.</summary>
    static void Poke(byte[] bytes, long at, PType t, BigInteger[] lanes) {
        var size = t.Kind.Size;
        for (var k = 0; k < lanes.Length && at + (k + 1) * size <= bytes.Length; k++) {
            var raw = (lanes[k] % (BigInteger.One << (8 * size)) + (BigInteger.One << (8 * size))) % (BigInteger.One << (8 * size));
            var b = raw.ToByteArray(isUnsigned: true);
            b.AsSpan(0, Math.Min(b.Length, size)).CopyTo(bytes.AsSpan((int)(at + k * size), size));
        }
    }

    static List<double> Jumps(Module shared) => [.. shared.Functions.SelectMany(f => Rewrite.All(f.Body)).OfType<If>().Where(x => x.Answers != Answers.Mostly && x.Holds is not null).Select(x => x.Holds!.Value)];

    static List<double> Turns(Module shared) => [.. shared.Functions.SelectMany(f => Rewrite.All(f.Body)).OfType<Loop>().Where(l => l.Usual is not null).Select(l => l.Usual!.Value)];

    static Cost Costed(Module shared, string call, IReadOnlyDictionary<string, ModuleProduct> modules, X64.Core core, X64.Tier tier, int cores = 1) {
        var code = X64.Linker.Compile(shared, [call], false, tier: tier);
        var costs = new Dictionary<string, Cost>(StringComparer.Ordinal);
        Cost Of(ModuleProduct m) => costs.TryGetValue(m.Name, out var k) ? k : costs[m.Name] = new(m.Machine!, core) { Others = e => modules.TryGetValue(e.Library, out var x) ? Of(x) : null };
        return new Cost(code, core) { Cores = cores, Others = e => modules.TryGetValue(e.Library, out var x) ? Of(x) : null };
    }

    /// <summary>Results of replaying recorded calls through a block's call copy.</summary>
    /// <param name="Questions">Paired true-branch ratios (block inputs vs. recorded calls) for branches evaluated by both.</param>
    /// <param name="Loops">Paired average iterations (block inputs vs. recorded calls) for loops entered by both.</param>
    /// <param name="Usual">Estimated usual time in picoseconds using the recorded call ratios.</param>
    /// <param name="Replayed">Number of recorded calls replayed (tuples whose views exceed interpreter memory are skipped).</param>
    /// <param name="Written">Record argument names compiled into the block's call copy and therefore omitted from replay inputs.</param>
    public sealed record Replay(IReadOnlyList<(double Block, double Calls)> Questions, IReadOnlyList<(double Block, double Calls)> Loops, ulong Usual, ulong Calls,
        ulong Replayed, IReadOnlyList<string> Written, string? Why);

    /// <summary>Rebuilds <paramref name="m"/> applying <paramref name="f"/> to each instruction before recursing into its child regions.</summary>
    static Module Mapped(Module m, Func<Instr, Instr> f) => m with { Functions = m.Functions.Select(x => x with { Body = Mapped(x.Body, f) }).ToArray() };

    static Region Mapped(Region r, Func<Instr, Instr> f) => r with {
        Body = r.Body.Select(i => f(i) switch {
            If x => x with { Then = Mapped(x.Then, f), Else = x.Else is { } e ? Mapped(e, f) : null },
            Loop l => l with { Body = Mapped(l.Body, f) },
            var other => other,
        }).ToArray(),
    };

    /// <summary>Returns whether the call copy returns an optional value (trailing presence flag).</summary>
    static bool Returns(Module copy, string call) => copy.Functions.First(f => f.Name == call).Results.Count > 1;

    static ulong Seed(string name) => BitConverter.ToUInt64(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(name)));

    /// <summary>A value as the registers take it: a wide number is four words.</summary>
    static IEnumerable<BigInteger[]> Registers(Ty type, BigInteger[] lanes) => ((Ty.Plain)type).Type is { Kind.IsWide: true } wide ? Literals.Words(wide, lanes[0]).Select(w => new BigInteger[] { w }) : [lanes];

    /// <summary>Draws one value of <paramref name="type"/> evenly within its range, each lane of a vector alone.</summary>
    static BigInteger[] Draw(Ty type, ref Pcg32 random) {
        var p = ((Ty.Plain)type).Type;
        var (low, high) = p.Kind == Kind.Bool ? (BigInteger.Zero, BigInteger.One) : (type.Domain.Low, type.Domain.High);
        var size = high - low + 1;
        var lanes = new BigInteger[p.Lanes];
        for (var k = 0; k < lanes.Length; k++) {
            BigInteger n = 0;
            for (var w = 0; w < Math.Max(5, (p.Element.Width / 32) + 1); w++) n = n << 32 | random.Next();
            lanes[k] = low + n % size;
        }
        return lanes;
    }
}
