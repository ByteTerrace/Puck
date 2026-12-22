using System.Buffers.Binary;
using System.Numerics;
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
        /// <summary>The same by <c>Module.function</c> with its version.</summary>
        public Dictionary<string, Version> Versions { get; } = new(StringComparer.Ordinal);

        /// <summary>Adds one function of <paramref name="module"/> that began <paramref name="calls"/> times and whose branches and loops did what <paramref name="did"/> says.</summary>
        internal void Add(Function f, string own, string module, ulong calls, Func<Instr, CallRecords.Count> did) {
            var name = Reach.Written(own);
            Functions[name] = Functions.GetValueOrDefault(name) + calls;
            if (calls > 0) new Version(calls, [.. Weighed(f).Select(did).SelectMany(d => new double[] { d.Part, d.Whole })]).Into(Versions, $"{module}.{own}", 1);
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

    /// <summary>The branches and loops of a function, whose shares and turns a play counts.</summary>
    internal static IEnumerable<Instr> Weighed(Function f) => Rewrite.All(f.Body).Where(i => i is If or Loop);

    /// <summary>How often one version of a function was called, and for each of <see cref="Weighed"/> the runs that held or the turns, followed by the times that it was asked or begun.</summary>
    public sealed record Version(double Calls, double[] Did) {
        /// <summary>Adds this to what <paramref name="to"/> has of <paramref name="name"/>. One of another shape, such as that of a module with other numbers in it, adds only its calls.</summary>
        internal void Into(Dictionary<string, Version> to, string name, double times) {
            var was = to.GetValueOrDefault(name) ?? new(0, new double[Did.Length]);
            to[name] = new(was.Calls + times * Calls, was.Did.Length == Did.Length ? [.. was.Did.Zip(Did, (a, b) => a + times * b)] : was.Did);
        }

        /// <summary>Returns <paramref name="f"/> with these shares and turns on its branches and loops, so that its estimate takes them.</summary>
        internal Function On(Function f) {
            var at = 0;
            var did = Weighed(f).ToDictionary<Instr, Instr, (double Part, double Whole)>(i => i, _ => (Part: Did.ElementAtOrDefault(at++), Whole: Did.ElementAtOrDefault(at++)), ReferenceEqualityComparer.Instance);
            return 2 * did.Count != Did.Length ? f : f with { Body = Usuals.Mapped(f.Body, i => !did.TryGetValue(i, out var d) ? i : i switch {
                If x => d.Whole > 0 ? x with { Holds = d.Part / d.Whole } : x,
                Loop l => l with { Usual = d.Whole > 0 ? d.Part / d.Whole : 0 },
                _ => i,
            }) };
        }
    }

    /// <summary>One run: its ticks, and what was counted in each file, by its path below the root of the program.</summary>
    public sealed record Played(string Name, ulong Ticks, IReadOnlyDictionary<string, Counted> Files) {
        public byte[] Encode() => new ByteWriter().Text(Name).U64(Ticks).Each(Files, static (w, f) => w.Text(f.Key)
            .Each(f.Value.Statements, static (w, s) => w.I32(s.Key).U64(s.Value.Runs).U64(s.Value.Turns))
            .Each(f.Value.Calls, static (w, c) => w.I32(c.Key.At).Text(c.Key.Callee).U64(c.Value))
            .Each(f.Value.Functions, static (w, c) => w.Text(c.Key).U64(c.Value))
            .Each(f.Value.Versions, static (w, v) => w.Text(v.Key).U64(BitConverter.DoubleToUInt64Bits(v.Value.Calls)).Each(v.Value.Did, static (w, d) => w.U64(BitConverter.DoubleToUInt64Bits(d))))).ToArray();

        internal static Played Decode(ref ByteReader r) {
            var (name, ticks) = (r.Text(), r.U64("ticks"));
            return new(name, ticks, r.Each(static (ref ByteReader r) => {
                var (path, file) = (r.Text(), new Counted());
                foreach (var (at, count) in r.Each(static (ref ByteReader r) => ((int)r.U32("place"), new Count(r.U64("runs"), r.U64("turns"))))) file.Statements.Add(at, count);
                foreach (var (at, callee, runs) in r.Each(static (ref ByteReader r) => ((int)r.U32("place"), r.Text(), r.U64("runs")))) file.Calls.Add((at, callee), runs);
                foreach (var (function, calls) in r.Each(static (ref ByteReader r) => (r.Text(), r.U64("calls")))) file.Functions.Add(function, calls);
                foreach (var (function, did) in r.Each(static (ref ByteReader r) => (r.Text(), new Version(Double(ref r), r.Each(Double))))) file.Versions.Add(function, did);
                return (path, file);
            }).ToDictionary(f => f.path, f => f.file, StringComparer.Ordinal));
            static double Double(ref ByteReader r) => BitConverter.UInt64BitsToDouble(r.U64("runs"));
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
    /// <summary>What each version of a function did in a tick or, for a count that <see cref="Reads"/>, in the job.</summary>
    public Dictionary<string, Version> Versions { get; } = new(StringComparer.Ordinal);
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
        foreach (var (f, did) in from.Versions) did.Into(Versions, f, 1.0 / Math.Max(ticks, 1));
    }

    /// <summary>
    /// Counts what the worlds among <paramref name="programs"/> do, each alone. A play is kept on <paramref name="shelf"/>
    /// by the text of its program.
    /// </summary>
    /// <param name="only">Takes what is kept and plays nothing. The answer is then null where a play is missing.</param>
    internal static Often? Of(IReadOnlyList<IReadOnlyList<Source>> programs, Shelf shelf, bool only) {
        var all = new Often();
        // The interpreter makes a lot of garbage, so only this many worlds play side by side. The one with crowds takes as long as all others together.
        var seats = new SemaphoreSlim(3);
        Session? session = null;
        var plays = new List<Task>();
        foreach (var program in programs) {
            var text = new ByteWriter().U64(Ticks);
            foreach (var s in program.OrderBy(s => s.Path, StringComparer.Ordinal)) text.Text(s.Path).Text(s.Text);
            var key = Digest.Of(text.ToArray());
            if (shelf.Take("plays", key) is { } kept) {
                var r = new ByteReader(kept, "OFT01", "counted runs");
                var (did, why) = (r.Each(static (ref ByteReader r) => Played.Decode(ref r)), r.Each(static (ref ByteReader r) => r.Text()));
                lock (all) {
                    foreach (var p in did) all.Add(p);
                    all.Silent.AddRange(why);
                }
                continue;
            }
            if (only) return null;
            // One session checks the library once. It keeps all that it compiled, and goes when this returns.
            var made = (session ??= new Session()).Compile(program, true);
            // A mistake is told when the programs are checked for their names.
            if (made.All.Count > 0) continue;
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
            plays.Add(Task.WhenAll(mine).ContinueWith(done => {
                var bytes = new ByteWriter().Each(done.Result.Select(m => m.Did).OfType<Played>(), static (w, p) => w.Bytes(p.Encode())).Each(done.Result.Select(m => m.Why).OfType<string>(), static (w, why) => w.Text(why)).ToArray();
                lock (all) {
                    foreach (var (did, why) in done.Result) {
                        if (did is not null) all.Add(did);
                        if (why is not null) all.Silent.Add(why);
                    }
                    shelf.Keep("plays", key, () => bytes);
                }
            }, TaskScheduler.Default));
        }
        Task.WaitAll(plays);
        return all;
    }

    /// <summary>Adds what the node called while it ran the worlds that played, by their records: the calls of each function, and what its branches and loops did.</summary>
    /// <param name="standard">Finds the symbol of a module of the library.</param>
    internal void Recorded(string home, Func<string, ModuleSymbol?> standard) {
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

    /// <summary>
    /// Counts what the compiler's own code in Puck does in one ordinary job: <c>read</c> of <c>src/compiler/front.puck</c> reads and formats every file of <paramref name="sources"/>
    /// in the interpreter. The counts are of the whole job, and are kept on <paramref name="shelf"/> by the text of it and of the compiler.
    /// </summary>
    /// <param name="module">Gives the PIR and the path of a module of the compiler or the library.</param>
    internal static Often? Reading(IReadOnlyList<Source> compiler, IReadOnlyList<Source> sources, Func<string, (Module Code, string Path)?> module, Shelf shelf, bool only) {
        var text = new ByteWriter();
        foreach (var s in compiler.Concat(sources).OrderBy(s => s.Path, StringComparer.Ordinal)) text.Text(s.Path).Text(s.Text);
        var (key, all) = (Digest.Of(text.ToArray()), new Often { Reads = true });
        if (shelf.Take("reading", key) is { } kept) {
            var r = new ByteReader(kept, "OFT02", "counted runs");
            all.Add(Played.Decode(ref r));
            return all;
        }
        if (only || module("Front") is not { } front) return null;
        const string Read = "read";
        var modules = new Dictionary<string, (Module Code, string Path)?>(StringComparer.Ordinal);
        (Module Code, string Path)? Of(string name) => modules.TryGetValue(name, out var had) ? had : modules[name] = module(name);
        var code = Bodies.Linked(front.Code, [Read], n => Of(n)?.Code);
        var (runs, files) = (new List<Run>(), new Dictionary<string, Counted>(StringComparer.Ordinal));
        // The longest files first, so that none of them runs alone at the end.
        Parallel.ForEach(sources.OrderByDescending(s => s.Text.Length), new ParallelOptions { MaxDegreeOfParallelism = 6 }, source => {
            var one = new Run("Front", code, new(StringComparer.Ordinal) { [Read] = 1 });
            // A `Pages.System` of Windows, whose two functions are answered here: the first range is that of the file, and the second that of the work.
            const int Step = 1 << 16, System = CallRecords.Begins, Takes = 1, Gives = 2;
            var bytes = global::System.Text.Encoding.UTF8.GetBytes(source.Text);
            var (begins, kept, work) = (System + 64 + bytes.Length + Step & -Step, (64 * bytes.Length / Step + 16) * Step, (400 * bytes.Length / Step + 64) * Step);
            var memory = new byte[begins + kept + work - CallRecords.Begins];
            BinaryPrimitives.WriteUInt32LittleEndian(memory, 1);
            BinaryPrimitives.WriteUInt64LittleEndian(memory.AsSpan(8), Takes);
            BinaryPrimitives.WriteUInt64LittleEndian(memory.AsSpan(16), Gives);
            bytes.CopyTo(memory.AsSpan(64));
            var (ends, ranges) = (begins + kept + work, 0);
            BigInteger[][] Asked(BigInteger function, BigInteger[][] with) {
                var (at, size) = ((long)with[0][0], (long)with[1][0]);
                if (function == Gives) {
                    if (size > 0) memory.AsSpan((int)at - CallRecords.Begins, (int)size).Clear();
                    return [[1]];
                }
                if (at != 0) return [[at + size <= (at < begins + kept ? begins + kept : ends) ? at : 0]];
                return [[ranges++ switch { 0 => begins, 1 => begins + kept, _ => 0 }]];
            }
            var run = one.Watched(memory, Asked);
            run.Steps = long.MaxValue / 2;
            const int TreeAndText = 3;
            if (run.Call(Read, [[System + 64], [bytes.Length], [TreeAndText], [System]])[0][0].IsZero) throw new InvalidOperationException($"`{source.Path}` was not read in the {memory.Length:N0} bytes that this gives it");
            lock (runs) runs.Add(one);
        });
        foreach (var one in runs) one.Into(files, n => n == "Front" ? front.Path : Of(n)?.Path);
        var did = new Played("the reader", 1, files);
        var bytes = did.Encode();
        shelf.Keep("reading", key, () => bytes);
        all.Add(did);
        return all;
    }

    /// <summary>Whether this counts the job of <see cref="Reading"/>, and not ticks of worlds.</summary>
    public bool Reads { get; private init; }

    /// <summary>One interpreter's code, the calls of each function and what each branch and loop did.</summary>
    sealed record Run(string Module, Module Code, Dictionary<string, ulong> Calls) {
        readonly Dictionary<Instr, CallRecords.Count> did = new(ReferenceEqualityComparer.Instance);
        void Add(Instr i, ulong part) => did[i] = did.GetValueOrDefault(i) + new CallRecords.Count(part, 1);

        /// <summary>An interpreter of the code that counts into this.</summary>
        public Interpreter Watched(byte[] memory, Func<BigInteger, BigInteger[][], BigInteger[][]?>? outside = null) => new(Code, memory) {
            Outside = outside,
            MemoryBase = CallRecords.Begins,
            Calling = (to, _) => Calls[to] = Calls.GetValueOrDefault(to) + 1,
            Chose = (i, holds) => Add(i, holds ? 1UL : 0),
            Turned = (l, n) => Add(l, (ulong)n),
        };

        /// <summary>Adds what ran to the files, by the path that a module has.</summary>
        public void Into(Dictionary<string, Counted> files, Func<string, string?> pathOf) {
            foreach (var f in Code.Functions) {
                var dot = f.Name.IndexOf('.');
                var (home, own) = dot < 0 ? (Module, f.Name) : (f.Name[..dot], f.Name[(dot + 1)..]);
                if (pathOf(home) is not { } path) continue;
                if (!files.TryGetValue(path, out var file)) files.Add(path, file = new());
                file.Add(f, own, home, Calls.GetValueOrDefault(f.Name), i => did.GetValueOrDefault(i));
            }
        }
    }

    /// <summary>Plays <paramref name="world"/> for <paramref name="ticks"/> ticks and counts.</summary>
    internal static Played Play(IReadOnlyDictionary<string, ModuleProduct> modules, WorldProduct world, ulong ticks) {
        var runs = new List<Run>();
        CallRecords.Play(modules, world, Digest.Of(System.Text.Encoding.UTF8.GetBytes(world.World)), ticks, (b, m, roots, memory) => {
            var one = new Run(m.Name, Bodies.Linked(m.Pir!, roots, n => modules.GetValueOrDefault(n)?.Pir), new(StringComparer.Ordinal));
            // `begin` runs once and `tick` each tick, as the node calls them.
            if (b.Tick != Block.None) one.Calls["tick"] = ticks;
            if (roots.Contains("begin")) one.Calls["begin"] = 1;
            runs.Add(one);
            return one.Watched(memory);
        });
        var files = new Dictionary<string, Counted>(StringComparer.Ordinal);
        foreach (var one in runs) one.Into(files, n => modules.GetValueOrDefault(n)?.Symbol?.Source.Path);
        return new(world.World, ticks, files);
    }
}
