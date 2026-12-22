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
            if (calls > 0) new Version(calls, [.. Rewrite.All(f.Body).Where(Usuals.Measure.Takes).Select(did).SelectMany(d => new double[] { d.Part, d.Whole })]).Into(Versions, $"{module}.{own}");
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
                            var to = (i.Mark.At, Reach.Written(Named(module, c.Callee)));
                            Calls[to] = Calls.GetValueOrDefault(to) + runs;
                            break;
                    }
                }
            }
            Walk(f.Body, calls);
            foreach (var (at, count) in here) Statements[at] = Statements.GetValueOrDefault(at) + count;
        }
    }

    /// <summary>How often one version of a function was called, and what <see cref="Usuals.Measure"/> counted in it: two numbers for each instruction that it takes.</summary>
    public sealed record Version(double Calls, double[] Did) {
        /// <summary>Adds this to what <paramref name="to"/> has of <paramref name="name"/>. One of another shape, such as that of a module with other numbers in it, adds only its calls.</summary>
        internal void Into(Dictionary<string, Version> to, string name) => to[name] = to.TryGetValue(name, out var was)
            ? new(was.Calls + Calls, was.Did.Length == Did.Length ? [.. was.Did.Zip(Did, (a, b) => a + b)] : was.Did) : this;

        /// <summary>Returns <paramref name="f"/> with what it did on its instructions, so that its estimate takes that.</summary>
        internal static Function On(Function f, Version? did) {
            var takes = Rewrite.All(f.Body).Where(Usuals.Measure.Takes).Select((i, k) => (i, k)).ToDictionary<(Instr Of, int At), Instr, int>(x => x.Of, x => 2 * x.At, ReferenceEqualityComparer.Instance);
            if (did is not null && did.Did.Length != 2 * takes.Count) return f;
            return f with { Body = Usuals.Mapped(f.Body, i => !takes.TryGetValue(i, out var at) ? i : did is null ? Usuals.Measure.On(i, 0, 0) : Usuals.Measure.On(i, did.Did[at], did.Did[at + 1])) };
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
    /// <summary>Each run, for <see cref="Ran"/>.</summary>
    public List<Played> Plays { get; } = [];
    /// <summary>The functions that changed after the node's calls of them were recorded.</summary>
    public List<string> Changed { get; } = [];

    /// <summary>
    /// Code that ran: a module as it was linked for that, before any call is inlined, with what it did on its instructions (<see cref="Usuals.Measure.On"/>).
    /// </summary>
    /// <param name="Calls">The calls of each function in a tick or, for the compiler, in its job. One that several modules of a world have is told with the first.</param>
    /// <param name="Outside">Those of them that come from the node, or from what asks the compiler.</param>
    internal sealed record Ran(ModuleProduct Of, Module Code, Dictionary<string, double> Calls, Dictionary<string, double> Outside);

    /// <summary>The name of a function in the code of <paramref name="module"/> with that of its module. The types of a version, such as <c>kept'u32.u32</c>, have points too.</summary>
    internal static string Named(string module, string name) => name.Split('\'')[0].Contains('.') ? name : $"{module}.{name}";

    /// <summary>Counts what <paramref name="program"/> does, or takes what is kept of that, and returns the code that ran. That of the library is what the records of <paramref name="worlds"/> hold.</summary>
    internal static List<Ran> CodeOf(ReferencePages.Program program, Compiled made, IReadOnlyCollection<string> worlds, Shelf shelf, out Often often) {
        Module? Pir(string module) => made.Modules.GetValueOrDefault(module)?.Pir;
        often = new();
        if (program.Library) {
            if (Programs.Home() is not { } home) return [];
            var pooled = CallRecords.Pooled(home, (world, how) => how == CallRecords.ByNode && worlds.Contains(world));
            var parts = pooled.GroupBy(p => p.Key[..p.Key.IndexOf('.')]).Where(g => Pir(g.Key) is not null).Select(g => {
                var calls = g.ToDictionary(p => p.Key[(g.Key.Length + 1)..], p => p.Value.Calls / (double)CallRecords.Ticks, StringComparer.Ordinal);
                foreach (var gone in calls.Keys.Except(Pir(g.Key)!.Functions.Select(f => f.Name)).ToList()) calls.Remove(gone);
                return new Ran(made.Modules[g.Key], Usuals.Counted(Bodies.Linked(Pir(g.Key)!, [.. calls.Keys], Pir), g.Key, pooled), calls, []);
            }).ToList();
            // A record holds all calls of a function. What the library calls itself is in the code of its caller, and the rest is the node's.
            var inside = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var p in parts) {
                foreach (var f in p.Code.Functions.Where(f => p.Calls.ContainsKey(f.Name))) {
                    UsedPieces.Walk(f.Body, p.Calls[f.Name], (i, often, _) => {
                        if (i is Call c) inside[Named(p.Of.Name, c.Callee)] = inside.GetValueOrDefault(Named(p.Of.Name, c.Callee)) + often;
                    });
                }
            }
            foreach (var p in parts) foreach (var (name, calls) in p.Calls) if (calls - inside.GetValueOrDefault(Named(p.Of.Name, name)) is >= 0.001 and var own) p.Outside.Add(name, own);
            return parts;
        }
        var ran = new List<Ran>();
        if (made.Modules.GetValueOrDefault("Front") is { } front) {
            const string Read = "read";
            often = Reading([.. program.Sources.Where(s => !s.Standard)], program.Standard, n => made.Modules.TryGetValue(n, out var m) ? (m.Pir!, m.Source!.Path) : null, shelf, false) ?? often;
            foreach (var play in often.Plays) Add(play, [(front, Bodies.Linked(front.Pir!, [Read], Pir), [Read])]);
        } else if (program.Worlds.Count > 0) {
            often = Of([program.Sources], shelf, false)!;
            foreach (var play in often.Plays) {
                var codes = new List<(ModuleProduct, Module, IReadOnlyList<string>)>();
                CallRecords.Play(made.Modules, made.Worlds.First(w => w.World == play.Name), default, 0, (_, m, roots, memory) => {
                    codes.Add((m, Bodies.Linked(m.Pir!, roots, Pir), roots));
                    // Nothing runs in no ticks.
                    return (_, _) => [];
                });
                // Two blocks of one module were counted together.
                Add(play, codes.DistinctBy(c => c.Item1.Name));
            }
        }
        return ran;

        void Add(Played play, IEnumerable<(ModuleProduct Of, Module Code, IReadOnlyList<string> Roots)> codes) {
            var did = play.Files.Values.SelectMany(f => f.Versions).ToDictionary(StringComparer.Ordinal);
            var told = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (of, code, roots) in codes) {
                var calls = code.Functions.Where(f => did.ContainsKey(Named(of.Name, f.Name)) && told.Add(Named(of.Name, f.Name))).ToDictionary(f => f.Name, f => did[Named(of.Name, f.Name)].Calls / Math.Max(play.Ticks, 1), StringComparer.Ordinal);
                ran.Add(new(of, code with { Functions = code.Functions.Select(f => Version.On(f, did.GetValueOrDefault(Named(of.Name, f.Name)))).ToArray() }, calls, roots.Where(calls.ContainsKey).ToDictionary(r => r, r => calls[r], StringComparer.Ordinal)));
            }
        }
    }

    static ulong Scaled(ulong runs, ulong ticks) => (ulong)Math.Round(runs * Unit / Math.Max(ticks, 1));

    Counted File(string path) => Files.TryGetValue(path, out var file) ? file : Files[path] = new();

    void Add(Played p) {
        Worlds.Add(p.Name);
        Plays.Add(p);
        foreach (var (path, from) in p.Files) Add(path, from, p.Ticks);
    }

    void Add(string path, Counted from, ulong ticks) {
        var to = File(path);
        foreach (var (at, c) in from.Statements) to.Statements[at] = to.Statements.GetValueOrDefault(at) + new Count(Scaled(c.Runs, ticks), Scaled(c.Turns, ticks));
        foreach (var (at, runs) in from.Calls) to.Calls[at] = to.Calls.GetValueOrDefault(at) + Scaled(runs, ticks);
        foreach (var (f, calls) in from.Functions) to.Functions[f] = to.Functions.GetValueOrDefault(f) + Scaled(calls, ticks);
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
        var code = Own(Bodies.Linked(front.Code, [Read], n => Of(n)?.Code));
        var files = new Dictionary<string, Counted>(StringComparer.Ordinal);
        // The longest files first, so that none of them runs alone at the end.
        Parallel.ForEach(sources.OrderByDescending(s => s.Text.Length), new ParallelOptions { MaxDegreeOfParallelism = 6 }, source => {
            var one = new Run("Front", code);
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
            // Each run holds the tables of the whole front end, so it is counted and let go before the next one.
            using (one) lock (files) one.Into(files, n => n == "Front" ? front.Path : Of(n)?.Path);
        });
        var did = new Played("the reader", 1, files);
        var bytes = did.Encode();
        shelf.Keep("reading", key, () => bytes);
        all.Add(did);
        return all;
    }

    /// <summary>The code with an instruction of its own at each place, since counts are kept by instruction and lowering can put one in two places.</summary>
    static Module Own(Module code) {
        var had = new HashSet<Instr>(ReferenceEqualityComparer.Instance);
        return code with { Functions = [.. code.Functions.Select(f => f with { Body = Usuals.Mapped(f.Body, i => had.Add(i) ? i : i with { }) })] };
    }

    /// <summary>Whether this counts the job of <see cref="Reading"/>, and not ticks of worlds.</summary>
    public bool Reads { get; private init; }

    /// <summary>One interpreter's code, the calls of each function and what each branch and loop did.</summary>
    sealed record Run(string Module, Module Code) : IDisposable {
        Interpreter? run;

        /// <summary>An interpreter of the code that counts into this.</summary>
        public Interpreter Watched(byte[] memory, Func<BigInteger, BigInteger[][], BigInteger[][]?>? outside = null) => run = Usuals.Watched(Code, memory, outside);

        public void Dispose() => run?.Dispose();

        /// <summary>Adds what ran to the files, by the path that a module has.</summary>
        public void Into(Dictionary<string, Counted> files, Func<string, string?> pathOf) {
            var did = run!.Counts.ToDictionary(c => c.Of, c => c.Did, (IEqualityComparer<Instr>)ReferenceEqualityComparer.Instance);
            var calls = run.Calls.ToDictionary(c => c.Name, c => c.Calls, StringComparer.Ordinal);
            foreach (var f in Code.Functions) {
                var dot = f.Name.IndexOf('.');
                var (home, own) = dot < 0 ? (Module, f.Name) : (f.Name[..dot], f.Name[(dot + 1)..]);
                if (pathOf(home) is not { } path) continue;
                if (!files.TryGetValue(path, out var file)) files.Add(path, file = new());
                file.Add(f, own, home, calls[f.Name], i => did.GetValueOrDefault(i) is var (part, whole) ? new(part, whole) : default);
            }
        }
    }

    /// <summary>Plays <paramref name="world"/> for <paramref name="ticks"/> ticks and counts.</summary>
    internal static Played Play(IReadOnlyDictionary<string, ModuleProduct> modules, WorldProduct world, ulong ticks) {
        var runs = new List<Run>();
        CallRecords.Play(modules, world, Digest.Of(System.Text.Encoding.UTF8.GetBytes(world.World)), ticks, (b, m, roots, memory) => {
            var one = new Run(m.Name, Own(Bodies.Linked(m.Pir!, roots, n => modules.GetValueOrDefault(n)?.Pir)));
            runs.Add(one);
            return one.Watched(memory).Within(CallRecords.MostSteps);
        });
        var files = new Dictionary<string, Counted>(StringComparer.Ordinal);
        foreach (var one in runs) using (one) one.Into(files, n => modules.GetValueOrDefault(n)?.Symbol?.Source.Path);
        return new(world.World, ticks, files);
    }
}
