using System.Numerics;
using System.Text;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Prices the <c>usual</c> blocks of a module (spec/lang.md, "Documentation"; spec/budget.md §2). Each block draws its cases from a seeded stream, runs them in
/// the interpreter and prices the copy of its call that a caller gets, with each jump's share and each loop's turns from those runs.
/// </summary>
public static class Usuals {
    /// <summary>Cases that a block's price stands on.</summary>
    public const int Cases = 1000;
    /// <summary>A block that has to draw more than this many times its cases is refused: it rejects most of its draws.</summary>
    const int Draws = 2;

    /// <summary>A block's price in picoseconds, what its cases did, and why it is refused, if it is.</summary>
    /// <param name="Jumps">The share of cases in which each question of the copy held, in the order of the code, the compiler's own checks left out.</param>
    /// <param name="None">The share of calls that gave <c>none</c>, or null if the function cannot.</param>
    /// <param name="Turns">The turns that each loop of the copy took on average.</param>
    public sealed record Priced(string Function, string? Name, ulong Usual, ulong Longest, double Redraws, double? None, IReadOnlyList<double> Jumps, IReadOnlyList<double> Turns,
        FunctionSymbol Block, string? Refused = null) {
        /// <summary>The <c>X010</c> refusal of a block that rejects most of its draws, or null if it is priced.</summary>
        public Diagnostic? Refusal => Refused is { } why
            ? new("X010", Block.Syntax.Tree.Source, Block.Syntax.Span, new($"`usual` block of `{Function}` is refused because {why}") {
                Help = "Draw from narrower ranges, so that fewer cases are returned from.",
            }, [])
            : null;

        /// <summary>Runs recorded calls through this block's copy, given the record's names for the arguments and its tuples.</summary>
        public Func<IReadOnlyList<string>, IEnumerable<(string Values, ulong Count)>, Replay>? Again { get; init; }

        /// <summary>What the cases did, for the board.</summary>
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

    /// <summary>True for the function of a <c>usual</c> block that draws a case (not its copy).</summary>
    public static bool IsBlock(string name) => name.Contains(FunctionSymbol.Usual, StringComparison.Ordinal) && !name.EndsWith(FunctionSymbol.Copy, StringComparison.Ordinal);

    /// <summary>The function a block stands beside, and the block's name.</summary>
    public static (string Function, string? Name) Beside(string block) {
        var at = block.IndexOf(FunctionSymbol.Usual, StringComparison.Ordinal);
        var rest = block[(at + FunctionSymbol.Usual.Length)..];
        return (block[..at], rest.StartsWith('.') ? rest[1..] : null);
    }

    /// <summary>Prices every <c>usual</c> block of <paramref name="module"/>, each alone.</summary>
    /// <param name="woven">False keeps every call of the copy a call (<see cref="Inliner.Run"/>'s <c>keep</c>), so that each function the block reaches
    /// is priced as its own body, called: the sum of its parts on the same cases, against which the woven copy is judged (<c>puckc prices --weave</c>).</param>
    public static List<Priced> Price(IReadOnlyDictionary<string, ModuleProduct> modules, ModuleProduct module, X64.Core core, X64.Tier tier, bool woven = true) {
        if (module.Examples is not { } examples || !examples.Functions.Any(f => IsBlock(f.Name))) return [];
        var pir = Lowering.Lower(examples);
        Module Linked(string root) => Bodies.Linked(pir, [root], n => modules.GetValueOrDefault(n)?.Pir);
        var all = examples.Functions.Where(f => IsBlock(f.Name)).Select(f => One(f, Linked(f.Name),
            Inliner.Run(WorkedOut.In(Linked(f.Name + FunctionSymbol.Copy)), [f.Name + FunctionSymbol.Copy], woven ? null : _ => true), modules, core, tier)).ToList();
        if (!Plants.Has(Plants.Blended)) return all;
        // Planted: one price for all the blocks of a function, as a law must notice.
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
            var given = parameters.Select(p => Draw(p.Type, ref random)).Append([4096]).ToArray();
            var line = draws.Call(block.Name, given)[0][0];
            if (line != 0 || caught is null) {
                redrawn++;
                continue;
            }
            cases.Add((caught, stacked));
        }
        var redraws = drawn == 0 ? 0 : (double)redrawn / drawn;
        if (cases.Count < Cases) {
            return new(function, name, 0, 0, redraws, null, [], [], block, $"it drew {drawn} cases and kept {cases.Count}, so most of its draws are rejected");
        }

        // Run the copy over the cases: how often each question holds and how many turns each loop takes.
        var maybe = copy.Functions.First(f => f.Name == call).Results is [.., { Kind: Kind.Bool }] && Returns(copy, call);
        var own = Measured(copy, call, memory, maybe, cases.Select(c => (c.Args, (Action<Interpreter>)(r => r.Stacked = c.Stacked), 1.0)));
        // Planted: rejected draws counted as cases, so that every share is too small, as a law must notice.
        var scale = (double)cases.Count / (cases.Count + (Plants.Has(Plants.RedrawAsCase) ? redrawn : 0));
        var shared = own.Shared(copy, scale);
        var cost = Costed(shared, call, modules, core, tier);

        Replay Again(IReadOnlyList<string> names, IEnumerable<(string Values, ulong Count)> tuples) => Replayed(copy, call, modules, names, tuples, core, tier, own, scale);
        return new(function, name, cost.Time(call, false), cost.Time(call, true), redraws, maybe ? own.Nones / own.Cases * scale : null, Jumps(shared), Turns(shared), block) {
            Again = Again,
        };
    }

    // Recorded calls, fed to the copy by the record's names for what it keeps (CallRecords.Shape): a view as a zeroed buffer of its length, and a
    // reference as a buffer holding the values read through it, its views again zeroed buffers. Arguments that the block writes into its call
    // are compiled into the copy and are not fed; the names of those are given back.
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
            return new([], [], Costed(copy, call, modules, core, tier).Time(call, false), calls, 0, written, $"the record has no `{missing.Name}`");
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
                    // A view of whole numbers that the record describes is filled as described: in order or not, within the bits its values differ in.
                    if (place.ContainsKey(stem + ".sorted") && at <= bytes.Length) Fill(bytes, start, length * width, (int)Given(stem + ".width")[0], (int)Given(stem + ".span")[0], Given(stem + ".sorted")[0] == 1, values);
                } else {
                    var through = shape.Where(x => x.Param == i && x.Through is not null).ToList();
                    var start = Take(through.Select(x => (long)x.Through!.Value + x.Type.Kind.Size * x.Type.Lanes).DefaultIfEmpty(16).Max());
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
            var mine = Rewrite.All(fn.Body).ToHashSet(ReferenceEqualityComparer.Instance);
        var seen = again.Seen.Where(s => mine.Contains(s.Key)).ToList();
        return new(questions, loops, Costed(again.Shared(copy, 1), call, modules, core, tier).Time(call, false), calls, replayed, written, null) {
            Asks = seen.Where(s => s.Key is If { Answers: not Answers.Mostly }).GroupBy(s => s.Key.Mark.At - CallRecords.Base(fn)).ToDictionary(g => g.Key, g => (g.Sum(x => x.Value.Part), g.Sum(x => x.Value.Whole))),
            Turned = seen.Where(s => s.Key is Loop).GroupBy(s => s.Key.Mark.At - CallRecords.Base(fn)).ToDictionary(g => g.Key, g => (g.Sum(x => x.Value.Part), g.Sum(x => x.Value.Whole))),
        };
    }

    /// <summary>A function's price by the calls that the worlds make: alone, and with the arguments that its callers write in written into it.</summary>
    /// <param name="Written">The usual time with each written argument compiled in, weighed by its calls, if callers write any in.</param>
    /// <param name="Names">The arguments taken as written: those that the record shows with at most four values.</param>
    public sealed record ByWorlds(Replay Alone, ulong? Written, IReadOnlyList<string> Names);

    /// <summary>
    /// Prices <paramref name="function"/> of <paramref name="module"/> by recorded calls, as the module compiles it alone. An argument that the calls give
    /// at most four values of is taken as one that callers write in: each set of such values is priced again in a function that calls this one with
    /// them written in, and the inliner and folding make of that what they would make of a caller.
    /// </summary>
    public static ByWorlds Worlds(ModuleProduct module, string function, IReadOnlyDictionary<string, ModuleProduct> modules, IReadOnlyList<string> names,
        IReadOnlyList<(string Values, ulong Count)> tuples, IReadOnlyList<string> written, X64.Core core, X64.Tier tier) {
        var linked = Bodies.Linked(module.Pir!, [function], n => modules.GetValueOrDefault(n)?.Pir);
        var alone = Replayed(Inliner.Run(WorkedOut.In(linked), [function]), function, modules, names, tuples, core, tier);
        var f = linked.Functions.First(x => x.Name == function);
        var shape = CallRecords.Shape(linked, f).Where(i => i.Kept && i.Through is null && !i.Name.EndsWith(".length", StringComparison.Ordinal)).ToList();
        var place = names.Select((n, k) => (n, k)).ToDictionary(x => x.n, x => x.k, StringComparer.Ordinal);
        var split = tuples.Select(t => (Values: t.Values.Length == 0 ? [] : t.Values.Split(", "), t.Count, t.Values)).ToList();
        var given = shape.Where(i => place.ContainsKey(i.Name) && written.Contains(i.Name)).ToList();
        if (given.Count == 0 || alone.Why is not null) return new(alone, null, []);
        var (sum, weight) = (0.0, 0.0);
        foreach (var group in split.GroupBy(t => string.Join(", ", given.Select(i => t.Values[place[i.Name]])))) {
            var values = group.First().Values;
            var kept = f.Params.Where((p, k) => given.All(i => i.Param != k)).ToArray();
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
            var with = f with { Name = With, ParamBindings = kept.Select(_ => (Puck.Pir.Binding?)null).ToArray(), Body = new Region(kept, body.ToArray()) };
            var made = Inliner.Run(WorkedOut.In(linked with { Functions = linked.Functions.Append(with).ToArray() }), [With]);
            var priced = Replayed(made, With, modules, names, group.Select(t => (Values: string.Join(", ", t.Values), t.Count)), core, tier);
            if (priced.Why is not null) return new(alone, null, []);
            var calls = group.Aggregate(0UL, (x, t) => x + t.Count);
            (sum, weight) = (sum + priced.Usual * (double)calls, weight + calls);
        }
        return new(alone, (ulong)(sum / weight), [.. given.Select(i => i.Name)]);
    }

    /// <summary>What a run of a block's copy over some calls did: each question's held and asked, each loop's turns and runs, weighed by the calls.</summary>
    sealed class Measure {
        public readonly Dictionary<Instr, (double Part, double Whole)> Seen = new(ReferenceEqualityComparer.Instance);
        /// <summary>Each division's quotient bits, summed over the runs that divided, and their weight.</summary>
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

        // A loop that no case reached turns no times: the walk, which takes ways no share decides (an exit of a loop, a part of an `and`),
        // charges it one turn where it would otherwise charge the limit of its count. A division takes the quotient bits its runs made.
        public Module Shared(Module copy, double scale) => Mapped(copy, i => i is Binary d && Quotients.TryGetValue(d, out var q) && q.Whole > 0
            ? d with { Bits = (int)Math.Round(q.Bits / q.Whole) }
            : !Seen.TryGetValue(i, out var s) || s.Whole == 0 ? i is Loop never ? never with { Usual = 0 } : i : i switch {
                If x => x with { Holds = s.Part / s.Whole * scale },
                Loop l => l with { Usual = s.Part / s.Whole },
                Compare x => x with { Holds = s.Part / s.Whole * scale },
                Binary x => x with { Holds = s.Part / s.Whole * scale },
                _ => i,
            });
    }

    static Measure Measured(Module copy, string call, byte[] memory, bool maybe, IEnumerable<(BigInteger[][] Args, Action<Interpreter> Prepare, double Weight)> cases) {
        var m = new Measure();
        var weight = 1.0;
        var run = new Interpreter(copy, memory) {
            MemoryBase = 4096,
            Chose = (i, holds) => m.Add(i, holds ? 1 : 0, weight),
            Turned = (l, n) => m.Add(l, n, weight),
            Divided = (b, q) => m.Divided(b, q, weight),
            Valued = (i, v) => {
                if (i is Compare or Binary { Result.Type.Kind: Kind.Bool, Result.Type.Lanes: 1 }) m.Add(i, v[0].IsZero ? 0 : 1, weight);
            },
        };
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

    /// <summary>Fills a view of whole numbers of <paramref name="width"/> bytes: ascending within <paramref name="span"/> bits if it came sorted, else drawn within them.</summary>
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

    static Cost Costed(Module shared, string call, IReadOnlyDictionary<string, ModuleProduct> modules, X64.Core core, X64.Tier tier) {
        var code = X64.Linker.Compile(shared, [call], false, tier: tier);
        var costs = new Dictionary<string, Cost>(StringComparer.Ordinal);
        Cost Of(ModuleProduct m) => costs.TryGetValue(m.Name, out var k) ? k : costs[m.Name] = new(m.Machine!, core) { Others = e => modules.TryGetValue(e.Library, out var x) ? Of(x) : null };
        return new Cost(code, core) { Others = e => modules.TryGetValue(e.Library, out var x) ? Of(x) : null };
    }

    /// <summary>What recorded calls did when run through a block's copy.</summary>
    /// <param name="Questions">Each question that both asked, as the share in which it held in the block's cases and in the calls.</param>
    /// <param name="Loops">Each loop that both turned, as its turns in the block's cases and in the calls.</param>
    /// <param name="Usual">The copy's usual time in picoseconds with the calls' shares.</param>
    /// <param name="Replayed">The calls that ran; a tuple whose views do not fit the interpreter's memory does not.</param>
    /// <param name="Written">Names of the record's arguments that the block writes into its call, so that the copy does not take them.</param>
    public sealed record Replay(IReadOnlyList<(double Block, double Calls)> Questions, IReadOnlyList<(double Block, double Calls)> Loops, ulong Usual, ulong Calls,
        ulong Replayed, IReadOnlyList<string> Written, string? Why) {
        /// <summary>Each question of the called function's own code, by source position: the calls in which it held and in which it was asked, weighed.</summary>
        public IReadOnlyDictionary<int, (double Held, double Asked)> Asks { get; init; } = new Dictionary<int, (double, double)>();
        /// <summary>Each loop of the called function's own code, by source position: its turns and its runs, weighed.</summary>
        public IReadOnlyDictionary<int, (double Turns, double Runs)> Turned { get; init; } = new Dictionary<int, (double, double)>();
    }

    /// <summary>
    /// Where a replay of the recorded calls parts from the run that recorded them, for <paramref name="function"/> of <paramref name="module"/>, both
    /// compiled as <see cref="CallRecords.Compiled"/> compiles them: a question that one asks and the other never does, a question whose share differs by
    /// more than 0.2, or a loop whose turns differ by more than a quarter (and one turn). Questions the run asked fewer than 20 times are not judged on
    /// their share. Empty when the replay is faithful.
    /// </summary>
    public static IReadOnlyList<string> Departures(ModuleProduct module, string function, IReadOnlyDictionary<string, ModuleProduct> modules, CallRecords.Pool pool, ISet<string> standard, X64.Core core, X64.Tier tier) {
        var linked = Bodies.Linked(module.Pir!, [function], n => modules.GetValueOrDefault(n)?.Pir);
        var replay = Replayed(CallRecords.Compiled(linked, [function], standard), function, modules, pool.Names, pool.Tuples, core, tier);
        if (replay.Why is { } why) return [$"it is not run again: {why}"];
        var said = new List<string>();
        var calls = Math.Max(replay.Replayed, 1);
        foreach (var (at, (held, asked)) in pool.Asks) {
            var (h, a) = replay.Asks.GetValueOrDefault(at);
            if (asked == 0 && a > 0) said.Add($"the question at {at} is never asked in the run, and {a / calls:0.00} times a call in the replay");
            else if (asked >= 20 && a == 0) said.Add($"the question at {at} is asked {asked} times in the run and never in the replay");
            else if (asked >= 20 && Math.Abs((double)held / asked - h / a) > 0.2) said.Add($"the question at {at} holds in {(double)held / asked:0.00} of the run and {h / a:0.00} of the replay");
        }
        foreach (var (at, (turns, runs)) in pool.Loops) {
            var (t, r) = replay.Turned.GetValueOrDefault(at);
            if (runs == 0 && r > 0) said.Add($"the loop at {at} never runs in the run, and runs in the replay");
            else if (runs >= 20 && r == 0) said.Add($"the loop at {at} runs {runs} times in the run and never in the replay");
            else if (runs >= 20 && Math.Abs((double)turns / runs - t / r) > Math.Max(1, (double)turns / runs / 4)) said.Add($"the loop at {at} turns {(double)turns / runs:0.0} times in the run and {t / r:0.0} in the replay");
        }
        return said;
    }

    /// <summary>Rebuilds a module with <paramref name="f"/> applied to each instruction, which it sees as it was, before its regions are rebuilt.</summary>
    static Module Mapped(Module m, Func<Instr, Instr> f) {
        Region In(Region r) => r with { Body = r.Body.Select(One).ToArray() };
        Instr One(Instr i) => f(i) switch {
            If x => x with { Then = In(x.Then), Else = x.Else is { } e ? In(e) : null },
            Loop l => l with { Body = In(l.Body) },
            var other => other,
        };
        return m with { Functions = m.Functions.Select(x => x with { Body = In(x.Body) }).ToArray() };
    }

    /// <summary>True if the copy gives an optional value: its result is the callee's, and the callee's ends in a presence flag.</summary>
    static bool Returns(Module copy, string call) => copy.Functions.First(f => f.Name == call).Results.Count > 1;

    static ulong Seed(string name) => BitConverter.ToUInt64(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(name)));

    /// <summary>Draws one value of <paramref name="type"/> evenly within its range, each lane of a vector alone.</summary>
    static BigInteger[] Draw(Ty type, ref Pcg32 random) {
        var p = ((Ty.Plain)type).Type;
        var (low, high) = p.Kind == Kind.Bool ? (BigInteger.Zero, BigInteger.One) : (type.Domain.Low, type.Domain.High);
        var size = high - low + 1;
        var lanes = new BigInteger[p.Lanes];
        for (var k = 0; k < lanes.Length; k++) {
            BigInteger n = 0;
            for (var w = 0; w < 5; w++) n = n << 32 | random.Next();
            lanes[k] = low + n % size;
        }
        return lanes;
    }
}
