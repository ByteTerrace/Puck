using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// How often each place of the sources runs: each world plays its own ticks alone, from its beginning and without input, and what the node calls of
/// the standard library comes from the call records (<see cref="CallRecords"/>). Nothing is estimated. A place that neither reaches has no number.
/// </summary>
/// <remarks>
/// The worlds run in the interpreter, before any call is written into its caller, so that a place keeps its function. An instruction knows the
/// statement that it was made of, and the instructions of a region run as often as it does, since a function of the intermediate code leaves only at its end.
/// </remarks>
public sealed class Often {
    /// <summary>The runs of one statement, and those of its body where it is a loop.</summary>
    public readonly record struct Count(ulong Runs, ulong Turns) {
        public static Count operator +(Count a, Count b) => new(a.Runs + b.Runs, a.Turns + b.Turns);
    }

    /// <summary>What was counted in one source file: the statements by where they begin, the calls that each makes, and how often each function was called.</summary>
    public sealed class Counted {
        public Dictionary<int, Count> Statements { get; } = [];
        public Dictionary<(int At, string Callee), ulong> Calls { get; } = [];
        public Dictionary<string, ulong> Functions { get; } = new(StringComparer.Ordinal);

        /// <summary>Adds one function of <paramref name="module"/> that began <paramref name="calls"/> times and whose branches and loops did what <paramref name="did"/> says.</summary>
        internal void Add(Function f, string own, string module, ulong calls, Func<Instr, CallRecords.Count> did) {
            var name = Reach.Written(own);
            Functions[name] = Functions.GetValueOrDefault(name) + calls;
            var here = new Dictionary<int, Count>();
            void Walk(Region r, ulong runs) {
                foreach (var i in r.Body) {
                    // The first instruction of a statement stands in the region of the statement; the others may stand in a branch of it.
                    if (i.Mark.At > 0) here.TryAdd(i.Mark.At, new(runs, 0));
                    switch (i) {
                        case If x:
                            var held = did(x).Part;
                            Walk(x.Then, held);
                            if (x.Else is { } other) Walk(other, runs - Math.Min(runs, held));
                            break;
                        case Loop l:
                            var turns = did(l).Part;
                            if (i.Mark.At > 0) here[i.Mark.At] += new Count(0, turns);
                            Walk(l.Body, turns);
                            break;
                        case Call c:
                            var to = (i.Mark.At, Reach.Written(c.Callee.Contains('.') ? c.Callee : $"{module}.{c.Callee}"));
                            Calls[to] = Calls.GetValueOrDefault(to) + runs;
                            break;
                    }
                }
            }
            Walk(f.Body, calls);
            foreach (var (at, count) in here) Statements[at] = Statements.GetValueOrDefault(at) + count;
        }
    }

    /// <summary>One run: its ticks, and what was counted in each file, by its path below the root of the program.</summary>
    public sealed record Played(string Name, ulong Ticks, IReadOnlyDictionary<string, Counted> Files) {
        public byte[] Encode() => new ByteWriter().Text(Name).U64(Ticks).Each(Files, static (w, f) => w.Text(f.Key)
            .Each(f.Value.Statements, static (w, s) => w.I32(s.Key).U64(s.Value.Runs).U64(s.Value.Turns))
            .Each(f.Value.Calls, static (w, c) => w.I32(c.Key.At).Text(c.Key.Callee).U64(c.Value))
            .Each(f.Value.Functions, static (w, c) => w.Text(c.Key).U64(c.Value))).ToArray();

        internal static Played Decode(ref ByteReader r) {
            var (name, ticks) = (r.Text(), r.U64("ticks"));
            return new(name, ticks, r.Each(static (ref ByteReader r) => {
                var (path, file) = (r.Text(), new Counted());
                foreach (var (at, count) in r.Each(static (ref ByteReader r) => ((int)r.U32("place"), new Count(r.U64("runs"), r.U64("turns"))))) file.Statements.Add(at, count);
                foreach (var (at, callee, runs) in r.Each(static (ref ByteReader r) => ((int)r.U32("place"), r.Text(), r.U64("runs")))) file.Calls.Add((at, callee), runs);
                foreach (var (function, calls) in r.Each(static (ref ByteReader r) => (r.Text(), r.U64("calls")))) file.Functions.Add(function, calls);
                return (path, file);
            }).ToDictionary(f => f.path, f => f.file, StringComparer.Ordinal));
        }
    }

    /// <summary>
    /// The ticks that a world plays for this: two seconds. The records play ten, which for the one world with crowds takes over a minute in the interpreter.
    /// </summary>
    public const ulong Ticks = 120;
    /// <summary>Counts are kept in thousandths of a run in a tick, so that runs of another length can be added.</summary>
    public const double Unit = 1000;

    /// <summary>What all runs together counted in each file, in thousandths a tick.</summary>
    public Dictionary<string, Counted> Files { get; } = new(StringComparer.Ordinal);
    /// <summary>The worlds that played.</summary>
    public List<string> Worlds { get; } = [];
    /// <summary>The worlds that cannot play alone, each with the reason.</summary>
    public List<string> Silent { get; } = [];
    /// <summary>How often the node calls each function of the standard library, as <c>Module.function</c>, in thousandths a tick.</summary>
    public Dictionary<string, ulong> Node { get; } = new(StringComparer.Ordinal);
    /// <summary>The functions that changed after the node's calls of them were recorded.</summary>
    public List<string> Changed { get; } = [];

    static ulong Scaled(ulong runs, ulong ticks) => (ulong)Math.Round(runs * Unit / Math.Max(ticks, 1));

    Counted File(string path) => Files.TryGetValue(path, out var file) ? file : Files[path] = new();

    void Add(Played p) {
        Worlds.Add(p.Name);
        foreach (var (path, from) in p.Files) Add(path, from, p.Ticks);
    }

    void Add(string path, Counted from, ulong ticks) {
        var to = File(path);
        foreach (var (at, c) in from.Statements) to.Statements[at] = to.Statements.GetValueOrDefault(at) + new Count(Scaled(c.Runs, ticks), Scaled(c.Turns, ticks));
        foreach (var (at, runs) in from.Calls) to.Calls[at] = to.Calls.GetValueOrDefault(at) + Scaled(runs, ticks);
        foreach (var (f, calls) in from.Functions) to.Functions[f] = to.Functions.GetValueOrDefault(f) + Scaled(calls, ticks);
    }

    /// <summary>
    /// Counts what the worlds among <paramref name="programs"/> do, and what the node called in <paramref name="home"/>'s records. A play is kept on <paramref name="shelf"/>
    /// by the text of its program.
    /// </summary>
    /// <param name="standard">Finds the symbol of a module of the standard library, for the records.</param>
    /// <param name="only">Takes what is kept and plays nothing. The answer is then null where a play is missing.</param>
    internal static Often? Of(IReadOnlyList<IReadOnlyList<Source>> programs, Func<string, ModuleSymbol?> standard, string? home, Shelf shelf, bool only) {
        var all = new Often();
        var plays = new List<Task<(Played? Did, string? Why)>>();
        Session? session = null;
        // The interpreter makes a lot of garbage, so only this many worlds play side by side. The one with crowds takes as long as all others together.
        var seats = new SemaphoreSlim(3);
        foreach (var program in programs) {
            var text = new ByteWriter().U64(Ticks);
            foreach (var s in program.OrderBy(s => s.Path, StringComparer.Ordinal)) text.Text(s.Path).Text(s.Text);
            var key = Digest.Of(text.ToArray());
            if (shelf.Take("plays", key) is { } kept) {
                var r = new ByteReader(kept, "OFT01", "counted runs");
                foreach (var p in r.Each(static (ref ByteReader r) => Played.Decode(ref r))) all.Add(p);
                all.Silent.AddRange(r.Each(static (ref ByteReader r) => r.Text()));
                continue;
            }
            if (only) return null;
            // One session checks the library once. Only the plays run side by side.
            var made = (session ??= new Session()).Compile(program, true);
            var mine = made.Worlds.Select(w => Task.Run<(Played? Did, string? Why)>(() => {
                seats.Wait();
                try {
                    return (Play(made.Modules, w, Ticks), null);
                } catch (Exception e) when (e is not OutOfMemoryException) {
                    return (null, $"{w.World}: {e.Message}");
                } finally {
                    seats.Release();
                }
            })).ToArray();
            plays.AddRange(mine);
            shelf.Keep("plays", key, () => new ByteWriter().Each(mine.Select(m => m.Result.Did).OfType<Played>(), static (w, p) => w.Bytes(p.Encode()))
                .Each(mine.Select(m => m.Result.Why).OfType<string>(), static (w, why) => w.Text(why)).ToArray());
        }
        foreach (var play in plays) {
            if (play.Result.Did is { } did) all.Add(did);
            if (play.Result.Why is { } why) all.Silent.Add(why);
        }
        if (home is not null) all.Recorded(home, standard);
        return all;
    }

    /// <summary>Adds what the node called while it ran the worlds that played, by their records: the calls of each function, and what its branches and loops did.</summary>
    void Recorded(string home, Func<string, ModuleSymbol?> standard) {
        if (!Directory.Exists(CallRecords.FolderOf(home))) return;
        var made = new Dictionary<string, Module>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(CallRecords.FolderOf(home), "*.txt").Order(StringComparer.Ordinal)) {
            var record = CallRecords.Record.Parse(System.IO.File.ReadAllText(file));
            if (!Worlds.Contains(record.World)) continue;
            foreach (var part in record.Parts.Where(p => p.How == CallRecords.ByNode)) {
                // A record holds all calls of a function. Those that the library makes itself have places of their own, and the rest are the node's.
                var (calls, inside) = (new Dictionary<string, ulong>(StringComparer.Ordinal), new Dictionary<string, ulong>(StringComparer.Ordinal));
                foreach (var c in part.Functions) {
                    var dot = c.Function.IndexOf('.');
                    var (module, name) = (c.Function[..dot], c.Function[(dot + 1)..]);
                    var written = $"{module}.{Reach.Written(name)}";
                    calls[written] = calls.GetValueOrDefault(written) + c.Count;
                    if (standard(module) is not { } symbol) continue;
                    if (!made.TryGetValue(module, out var code)) made.Add(module, code = Lowering.Lower(symbol));
                    if (code.Functions.FirstOrDefault(f => f.Name == name) is not { } f) continue;
                    var places = CallRecords.Places(f).ToDictionary<(Instr Of, CallRecords.What What, int At, int Nth), Instr, (CallRecords.What What, int At, int Nth)>(p => p.Of, p => (p.What, p.At, p.Nth), ReferenceEqualityComparer.Instance);
                    if (c.Counts.Keys.Any(k => !places.Values.Any(p => (p.What, p.At) == k))) {
                        if (!Changed.Contains(written)) Changed.Add(written);
                        continue;
                    }
                    var counted = new Counted();
                    counted.Add(f, name, module, c.Count, i => places.TryGetValue(i, out var p) && c.Counts.TryGetValue((p.What, p.At), out var each) ? p.Nth < each.Length ? each[p.Nth] : default : default);
                    foreach (var ((_, callee), n) in counted.Calls) inside[callee] = inside.GetValueOrDefault(callee) + n;
                    Add(symbol.Source.Path, counted, part.Ticks);
                }
                foreach (var (f, n) in calls) {
                    if (n > inside.GetValueOrDefault(f)) Node[f] = Node.GetValueOrDefault(f) + Scaled(n - inside.GetValueOrDefault(f), part.Ticks);
                }
            }
        }
    }

    /// <summary>The nodes around <paramref name="at"/>, from the outermost on, and the place among them of the innermost statement that made code, or -1.</summary>
    static (List<Syntax> Around, int Statement) Found(Counted file, Syntax syntax, int at) {
        var around = new List<Syntax>();
        for (var s = syntax; ;) {
            around.Add(s);
            if (s.Nodes.FirstOrDefault(n => n.Span.Start <= at && at < n.Span.End) is not { Tree: not null } inner) break;
            s = inner;
        }
        return (around, around.FindLastIndex(s => file.Statements.ContainsKey(s.Span.Start)));
    }

    /// <summary>Where the innermost statement around <paramref name="at"/> that made code begins, or null.</summary>
    public int? Place(Syntax syntax, int at) => Files.TryGetValue(syntax.Tree.Source.Path, out var file) && Found(file, syntax, at) is { Statement: >= 0 } f ? f.Around[f.Statement].Span.Start : null;

    /// <summary>
    /// How often the place <paramref name="at"/> in <paramref name="syntax"/> runs, in thousandths a tick: as often as the innermost statement around it that made
    /// code. For the name of a function that is called there, how often the statement calls it, shared by the <paramref name="same"/> places in it that do. Null where no code was counted.
    /// </summary>
    public ulong? At(Syntax syntax, int at, string? callee, Func<int, int>? same) {
        if (!Files.TryGetValue(syntax.Tree.Source.Path, out var file)) return null;
        var (around, k) = Found(file, syntax, at);
        if (k < 0) return null;
        var (start, kind) = (around[k].Span.Start, around[k].Kind);
        if (callee is not null && file.Calls.TryGetValue((start, callee), out var calls)) return calls / (ulong)Math.Max(1, same?.Invoke(start) ?? 1);
        // What stands in the body of a loop, or in the condition of one that asks before each turn, runs once a turn.
        var count = file.Statements[start];
        return kind == SyntaxKind.While || kind == SyntaxKind.For && k + 1 < around.Count && around[k + 1].Kind == SyntaxKind.Block ? count.Turns : count.Runs;
    }

    /// <summary>Plays <paramref name="world"/> for <paramref name="ticks"/> ticks and counts.</summary>
    internal static Played Play(IReadOnlyDictionary<string, ModuleProduct> modules, WorldProduct world, ulong ticks) {
        var runs = new List<(string Module, Module Code, Dictionary<string, ulong> Calls, Dictionary<Instr, CallRecords.Count> Did)>();
        CallRecords.Play(modules, world, Digest.Of(System.Text.Encoding.UTF8.GetBytes(world.World)), ticks, (b, m, roots, memory) => {
            var code = Bodies.Linked(m.Pir!, roots, n => modules.GetValueOrDefault(n)?.Pir);
            var calls = new Dictionary<string, ulong>(StringComparer.Ordinal);
            var did = new Dictionary<Instr, CallRecords.Count>(ReferenceEqualityComparer.Instance);
            // `begin` runs once and `tick` each tick, as the node calls them.
            if (b.Tick != Block.None) calls["tick"] = ticks;
            if (roots.Contains("begin")) calls["begin"] = 1;
            runs.Add((m.Name, code, calls, did));
            void Add(Instr i, ulong part) => did[i] = did.GetValueOrDefault(i) + new CallRecords.Count(part, 1);
            return new Interpreter(code, memory) {
                MemoryBase = CallRecords.Begins,
                Calling = (to, _) => calls[to] = calls.GetValueOrDefault(to) + 1,
                Chose = (i, holds) => Add(i, holds ? 1UL : 0),
                Turned = (l, n) => Add(l, (ulong)n),
            };
        });
        var files = new Dictionary<string, Counted>(StringComparer.Ordinal);
        foreach (var (module, code, calls, did) in runs) {
            foreach (var f in code.Functions) {
                var dot = f.Name.IndexOf('.');
                var (home, own) = dot < 0 ? (module, f.Name) : (f.Name[..dot], f.Name[(dot + 1)..]);
                if (modules.GetValueOrDefault(home)?.Symbol?.Source.Path is not { } path) continue;
                if (!files.TryGetValue(path, out var file)) files.Add(path, file = new());
                file.Add(f, own, home, calls.GetValueOrDefault(f.Name), i => did.GetValueOrDefault(i));
            }
        }
        return new(world.World, ticks, files);
    }
}
