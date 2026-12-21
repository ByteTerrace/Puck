using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// The calls of standard functions that a world makes, recorded by running it, and the text that keeps them (spec/budget.md §2). A <c>usual</c> block is
/// checked against the records of the worlds that call its function: a block is a claim about real calls, and a record is what the calls were.
/// </summary>
public static class CallRecords {
    /// <summary>The one command that refreshes every record.</summary>
    public const string Refresh = "dotnet run --project bootstrap/Laws -c Release --no-build -- --record";
    /// <summary>Where the records live, one file a world, relative to the vNext checkout.</summary>
    public const string Folder = "spec/records";

    /// <summary>The records' folder: <see cref="Folder"/>, or PUCK_RECORDS where it is set, so that a trial can make records beside the kept ones.</summary>
    public static string FolderOf(string home) => Environment.GetEnvironmentVariable("PUCK_RECORDS") is { Length: > 0 } other ? other : Path.Combine(home, Folder);

    /// <summary>
    /// The processor features a record is made with: the target's, the Steam Deck's Zen 2, whatever machine makes it. Of the optional features the
    /// node chooses by (Cpu.features), Zen 2 has SHA and no AVX-512; AVX2 and BMI2 are the baseline every node needs.
    /// </summary>
    public const string Target = "the target's features (Zen 2: sha, no avx512)";

    /// <summary>
    /// What a record is keyed by: the code images that shape the calls it holds, the world's and the node's. Not the plan, since a plan also carries
    /// the price model's estimate of its tick, which moves when the model does while no call changes.
    /// </summary>
    public static Digest Shaping(params Plan[] plans) => Digest.Of(Encoding.ASCII.GetBytes(string.Join("\n",
        plans.SelectMany(p => p.Code.SelectMany(c => c.Images.Select(i => i.Image.ToString()))).Order(StringComparer.Ordinal))));

    /// <summary>
    /// The source position that a function's questions and loops are counted from: the least position in its own body. A record keys them by their
    /// distance from it, so that an edit above the function in its file moves nothing.
    /// </summary>
    public static int Base(Function f) => Rewrite.All(f.Body).Select(i => i.Mark.At).Where(a => a > 0).DefaultIfEmpty(0).Min();
    /// <summary>Ticks that a record runs: ten seconds at 60 Hz.</summary>
    public const ulong Ticks = 600;
    /// <summary>The most common argument tuples counted exactly for each function.</summary>
    public const int Exact = 32;
    /// <summary>The tuples drawn from the rest of a function's calls by their counts.</summary>
    public const int Drawn = 32;
    /// <summary>How a part of a record was made: a world's own ticks in the interpreter.</summary>
    public const string ByInterpreter = "the interpreter, running the world's own ticks";
    /// <summary>How a part of a record was made: the node's calls, in the native node that NodeHost runs.</summary>
    public const string ByNode = "NodeHost, running the native node";

    /// <summary>
    /// The calls of one function: how many, its arguments named, the most common tuples of their values counted exactly and a sample drawn from the
    /// rest by their counts, and how often each question of its own code held and each of its loops turned in the run itself.
    /// </summary>
    /// <param name="Exact">How many of <paramref name="Tuples"/> are counted exactly; each after them is drawn from the other calls and stands for its
    /// share of them.</param>
    public sealed record Calls(string Function, ulong Count, IReadOnlyList<string> Names, IReadOnlyList<(string Values, ulong Count)> Tuples, int Exact) {
        /// <summary>The arguments that every call site in the run's code writes as a constant, which the callers' copies have compiled in.</summary>
        public IReadOnlyList<string> Written { get; init; } = [];
        /// <summary>Each question of the function's own code, by its source position: how often it held and how often it was asked in the run.</summary>
        public IReadOnlyList<(int At, ulong Held, ulong Asked)> Asks { get; init; } = [];
        /// <summary>Each loop of the function's own code, by its source position: its turns and how often it ran in the run.</summary>
        public IReadOnlyList<(int At, ulong Turns, ulong Runs)> Loops { get; init; } = [];
    }

    /// <summary>The calls that one way of running a world recorded.</summary>
    public sealed record Part(string How, ulong Ticks, IReadOnlyList<Calls> Functions);

    /// <summary>A world's record: the plan it was made from, so that a changed world shows its record stale, and each part.</summary>
    /// <param name="Code">The code that shaped the calls (<see cref="Shaping"/>).</param>
    public sealed record Record(string World, Digest Code, IReadOnlyList<Part> Parts) {
        /// <summary>The processor the record was made on, and the features the node was given.</summary>
        public string Machine { get; init; } = "";

        public string Text {
            get {
                var s = new StringBuilder();
                s.Append("# The calls of standard functions that this world makes, as recorded. Refresh every record with:\n");
                s.Append($"#   {Refresh}\n");
                s.Append("# A tuple with × is counted exactly; one with ~ is drawn from the other calls and stands for that many of them. ask and loop\n");
                s.Append("# lines say how often a question of the function's own code held and was asked, and how a loop turned, in the run itself.\n");
                s.Append($"world {World}, code {Code}\n");
                if (Machine.Length > 0) s.Append($"machine {Machine}\n");
                foreach (var part in Parts) {
                    s.Append($"by {part.How}, {part.Ticks} ticks\n");
                    foreach (var f in part.Functions) {
                        var rate = ((double)f.Count / Math.Max(part.Ticks, 1)).ToString("0.00", CultureInfo.InvariantCulture);
                        s.Append($"{f.Function} {rate} a tick, {f.Count} calls ({string.Join(", ", f.Names)}){(f.Written.Count > 0 ? " written " + string.Join(", ", f.Written) : "")}\n");
                        for (var k = 0; k < f.Tuples.Count; k++) s.Append($"  {f.Tuples[k].Values} {(k < f.Exact ? "×" : "~")} {f.Tuples[k].Count}\n");
                        foreach (var (at, held, asked) in f.Asks) s.Append($"  ask {at}: {held} / {asked}\n");
                        foreach (var (at, turns, runs) in f.Loops) s.Append($"  loop {at}: {turns} / {runs}\n");
                    }
                }
                return s.ToString();
            }
        }

        public static Record Parse(string text) {
            var (world, plan, machine) = ("", Digest.Zero, "");
            var parts = new List<Part>();
            List<Calls>? functions = null;
            var (how, ticks) = ("", 0UL);
            Calls? one = null;
            var (tuples, asks, loops, exact) = (new List<(string, ulong)>(), new List<(int, ulong, ulong)>(), new List<(int, ulong, ulong)>(), 0);
            void Close() {
                if (one is not null) functions!.Add(one with { Tuples = [.. tuples], Exact = exact, Asks = [.. asks], Loops = [.. loops] });
                (one, tuples, asks, loops, exact) = (null, [], [], [], 0);
            }
            void End() {
                Close();
                if (functions is not null) parts.Add(new(how, ticks, functions));
                functions = null;
            }
            static ulong Number(string x) => ulong.Parse(x, CultureInfo.InvariantCulture);
            foreach (var line in text.Split('\n')) {
                if (line.Length == 0 || line.StartsWith('#')) continue;
                if (line.StartsWith("machine ", StringComparison.Ordinal)) {
                    machine = line[8..];
                } else if (line.StartsWith("world ", StringComparison.Ordinal)) {
                    // A record made before records were keyed by their code names a plan: it reads as made from no code, so stale.
                    var at = line.IndexOf(", code ", StringComparison.Ordinal);
                    (world, plan) = at < 0 ? (line[6..line.IndexOf(',')], Digest.Zero) : (line[6..at], Digest.Parse(line[(at + 7)..], "REC01", "record code"));
                } else if (line.StartsWith("by ", StringComparison.Ordinal)) {
                    End();
                    var at = line.LastIndexOf(", ", StringComparison.Ordinal);
                    (how, ticks, functions) = (line[3..at], Number(line[(at + 2)..].Split(' ')[0]), []);
                } else if (line.StartsWith("  ask ", StringComparison.Ordinal) || line.StartsWith("  loop ", StringComparison.Ordinal)) {
                    var colon = line.IndexOf(':');
                    var at = int.Parse(line[(line.IndexOf(' ', 2) + 1)..colon], CultureInfo.InvariantCulture);
                    var pair = line[(colon + 2)..].Split(" / ");
                    (line[2] == 'a' ? asks : loops).Add((at, Number(pair[0]), Number(pair[1])));
                } else if (line.StartsWith("  ", StringComparison.Ordinal)) {
                    var sampled = line.LastIndexOf(" ~ ", StringComparison.Ordinal);
                    var at = sampled >= 0 ? sampled : line.LastIndexOf(" × ", StringComparison.Ordinal);
                    tuples.Add((line[2..at], Number(line[(at + 3)..])));
                    if (sampled < 0) exact++;
                } else {
                    Close();
                    var open = line.IndexOf(" (", StringComparison.Ordinal);
                    var close = line.IndexOf(')', open);
                    var names = line[(open + 2)..close];
                    var count = line[..open];
                    count = count[(count.LastIndexOf(", ", StringComparison.Ordinal) + 2)..].Split(' ')[0];
                    var written = line[(close + 1)..].StartsWith(" written ", StringComparison.Ordinal) ? line[(close + 10)..].Split(", ").ToList() : [];
                    one = new(line[..line.IndexOf(' ')], Number(count), names.Length == 0 ? [] : [.. names.Split(", ")], [], 0) { Written = written };
                }
            }
            End();
            return new(world, plan, parts) { Machine = machine };
        }
    }

    /// <summary>
    /// One value that a record keeps of a call: a parameter that is not a pointer, or what the function reads through a reference parameter, at
    /// <paramref name="Through"/> bytes past it. An item whose type is a pointer is not kept; it says where a view's buffer goes when a call is run again.
    /// </summary>
    /// <param name="Width">For a view's pointer (named by the view, and not kept): the bytes of an element, found from how the code walks the view.</param>
    public sealed record Item(string Name, int Param, int? Through, PType Type, int Width = 1) {
        public bool Kept => Type.Kind != Kind.Ptr;
    }

    /// <summary>
    /// What a record keeps of a call of <paramref name="f"/>, in order: each parameter that is not a pointer (a view by its length), then for each
    /// parameter that refers to memory, each value the function reads through it, in the order of the offsets, so that a slot that runs out of room
    /// keeps the arguments themselves: loads from it, from pointers offset from
    /// it, and from the same parameter of each function in <paramref name="m"/> that it is passed to. A pointer read there and followed by a length
    /// eight bytes on is a view, named by its length; a pointer is not kept.
    /// </summary>
    public static IReadOnlyList<Item> Shape(Module m, Function f) {
        var ps = f.Params;
        var (items, through) = (new List<Item>(), new List<Item>());
        var functions = m.Functions.ToDictionary(g => g.Name, StringComparer.Ordinal);
        for (var i = 0; i < ps.Count; i++) {
            var p = ps[i];
            var stem = p.Name.EndsWith("'1", StringComparison.Ordinal) ? p.Name[..^2] : null;
            if (p.Type.Kind != Kind.Ptr) {
                items.Add(new(stem is not null && i > 0 && ps[i - 1].Type.Kind == Kind.Ptr && ps[i - 1].Name == stem + "'0" ? stem + ".length" : p.Name.Replace('\'', '.'), i, null, p.Type));
                continue;
            }
            if (p.Name.EndsWith("'0", StringComparison.Ordinal) && i + 1 < ps.Count && ps[i + 1].Name == p.Name[..^1] + "1") {
                // A view's length counts elements: its pointer says how wide they are, so that a replay gives it a buffer of the right size.
                through.Add(new(p.Name[..^2], i, null, p.Type, Stride(f, p, 0) ?? 1));
                continue;
            }
            var reads = new SortedDictionary<int, PType>();
            Walk(f, p, 0, 0);
            foreach (var (at, t) in reads) {
                var view = t == PType.Of(Kind.U64) && reads.TryGetValue(at - 8, out var before) && before.Kind == Kind.Ptr;
                through.Add(new(view ? $"{p.Name}[{at - 8}].length" : $"{p.Name}[{at}]", i, at, t));
            }

            void Walk(Function g, Value v, int past, int depth) {
                foreach (var instr in Rewrite.All(g.Body)) {
                    switch (instr) {
                        case Load l when l.Address == v:
                            reads.TryAdd(past + l.Offset, l.Result.Type);
                            break;
                        case Offset o when o.Address == v:
                            Walk(g, o.Result, past + o.Bytes, depth);
                            break;
                        case Puck.Pir.Call c when depth < 4 && functions.TryGetValue(c.Callee, out var h):
                            for (var k = 0; k < c.Args.Count && k < h.Params.Count; k++) {
                                if (c.Args[k] == v) Walk(h, h.Params[k], past, depth + 1);
                            }
                            break;
                    }
                }
            }
        }
        return [.. items, .. through];

        // The stride of the first walk of a view's pointer: by index, or by a load from it, in the function or in those it is passed to.
        int? Stride(Function g, Value v, int depth) {
            foreach (var instr in Rewrite.All(g.Body)) {
                switch (instr) {
                    case Indexed x when x.Address == v:
                        return x.Stride;
                    case Load l when l.Address == v:
                        return l.Result.Type.Kind.Size;
                    case Puck.Pir.Call c when depth < 4 && functions.TryGetValue(c.Callee, out var h):
                        for (var k = 0; k < c.Args.Count && k < h.Params.Count; k++) {
                            if (c.Args[k] == v && Stride(h, h.Params[k], depth + 1) is { } w) return w;
                        }
                        break;
                }
            }
            return null;
        }
    }

    /// <summary>Names and values of what a record keeps of a call (<see cref="Shape"/>); reading through a reference needs the memory the call sees.</summary>
    /// <param name="source">The function as checked, if known: each of its views of whole numbers is also kept by what its contents are like (<see cref="Contents"/>).</param>
    public static (string[] Names, Func<BigInteger[][], Func<PType, ulong, BigInteger[]>, string> Values) Reducer(Module m, Function f, FunctionSymbol? source = null) {
        var kept = Shape(m, f).Where(i => i.Kept).ToList();
        var contents = Contents(f, source);
        static string Lanes(BigInteger[] v) => v.Length == 1 ? v[0].ToString(CultureInfo.InvariantCulture) : $"({string.Join(" ", v.Select(x => x.ToString(CultureInfo.InvariantCulture)))})";
        string[] names = [.. kept.Select(i => i.Name), .. contents.SelectMany(c => new[] { c.Name + ".sorted", c.Name + ".span", c.Name + ".width" })];
        return (names, (args, peek) => string.Join(", ", kept.Select(i => Lanes(i.Through is { } at ? peek(i.Type, (ulong)(args[i.Param][0] + at)) : args[i.Param]))
            .Concat(contents.SelectMany(c => Described(c.Element, (ulong)args[c.Param][0], (long)args[c.Param + 1][0], peek)))));
    }

    /// <summary>
    /// The views of whole numbers among <paramref name="f"/>'s parameters, by the pointer parameter of each and its element type: a function's questions
    /// may read their contents (Sorts.by_key takes insertion for keys that come nearly sorted and radix otherwise, by the bits the keys differ in), and a
    /// view replayed zeroed would answer them otherwise.
    /// </summary>
    public static IReadOnlyList<(string Name, int Param, PType Element)> Contents(Function f, FunctionSymbol? source) {
        if (source is null) return [];
        var found = new List<(string, int, PType)>();
        foreach (var v in source.Parameters) {
            if (v.Type is not Ty.View { Element: Ty.Plain { Type: { IsInt: true, Lanes: 1 } element } }) continue;
            var at = f.Params.ToList().FindIndex(p => p.Name == v.Name + "'0");
            if (at >= 0 && at + 1 < f.Params.Count && f.Params[at + 1].Name == v.Name + "'1") found.Add((v.Name, at, element));
        }
        return found;
    }

    /// <summary>What a view's contents are like: whether its elements come in order, how many low bits they differ in, and the bytes of an element.</summary>
    static IEnumerable<string> Described(PType element, ulong at, long length, Func<PType, ulong, BigInteger[]> peek) {
        var n = (int)Math.Min(length, 4096);
        var width = element.Kind.Size;
        var modulus = BigInteger.One << (8 * width);
        var values = Enumerable.Range(0, n).Select(k => peek(element, at + (ulong)(k * width))[0]).ToList();
        var sorted = values.Zip(values.Skip(1)).All(p => p.First <= p.Second);
        var raw = values.Select(v => (v % modulus + modulus) % modulus).ToList();
        var span = raw.Count == 0 ? 0 : (int)(raw.Max() ^ raw.Min()).GetBitLength();
        return [sorted ? "1" : "0", span.ToString(CultureInfo.InvariantCulture), width.ToString(CultureInfo.InvariantCulture)];
    }

    /// <summary>
    /// A function and what it reaches, inlined as a recording build inlines them: every call of a standard function kept as a call, so that each
    /// standard function's questions and loops stay in its own body and keep their source positions. A record's run in the interpreter and every check
    /// of a replay use this, so that both ask the same questions at the same positions. Calls are not worked out, so that a call keeps the arguments
    /// that its caller writes in, as the source says; the native build may fold some of them, and those questions are then missing from its counts.
    /// </summary>
    public static Module Compiled(Module linked, IReadOnlyList<string> roots, ISet<string> standard) =>
        Inliner.Run(linked, roots, name => name.IndexOf('.') is > 0 and var dot && standard.Contains(name[..dot]));

    /// <summary>Which standard function each question and loop of <paramref name="m"/> belongs to; those of other code and the compiler's own checks are left out.</summary>
    /// <summary>Which standard function each question and loop of <paramref name="m"/> belongs to, and its distance from the function's <see cref="Base"/>.</summary>
    public static Dictionary<Instr, (string Function, int At)> Owners(Module m, ISet<string> standard) {
        var owners = new Dictionary<Instr, (string, int)>(ReferenceEqualityComparer.Instance);
        foreach (var f in m.Functions.Where(f => f.Name.IndexOf('.') is > 0 and var dot && standard.Contains(f.Name[..dot]))) {
            var from = Base(f);
            foreach (var i in Rewrite.All(f.Body).Where(i => i is If { Answers: not Answers.Mostly } or Loop)) owners[i] = (f.Name, i.Mark.At - from);
        }
        return owners;
    }

    /// <summary>
    /// The recording build being made, if one is: set only by a recording run around its compile of the node, and seen by that flow of work
    /// alone, since a recording build's images differ from the node's.
    /// </summary>
    static readonly AsyncLocal<Recording?> recorded = new();
    public static Recording? Recorded { get => recorded.Value; set => recorded.Value = value; }

    /// <summary>
    /// A build of the node that notes each call of some functions in a ring at a fixed address, reserved by the host before the build. At the top of
    /// each recorded function it calls a helper that takes the next slot of the ring and counts the call, then stores what a record keeps of the call
    /// (<see cref="Shape"/>) into the slot, loading what it reads through a reference. The helper is spliced into each module that needs it, so no
    /// module gains an import or a cell and travels as before.
    /// </summary>
    public sealed class Recording {
        /// <summary>Bytes of the counts: the total, then one word for each noted function.</summary>
        const int Counts = 16384;
        /// <summary>Most functions that one build notes.</summary>
        public const int Most = Counts / 8 - 1;
        /// <summary>Slots in the ring. A run that makes more calls keeps the last ones, and the counts keep them all.</summary>
        public const int Slots = 1 << 17;
        /// <summary>Bytes of a slot: the function's number, then what is kept of its call.</summary>
        public const int Slot = 128;
        /// <summary>Counters of questions and loops: each question has two (asked, then held), each loop two (ran, then turned).</summary>
        public const int Counters = 8192;
        /// <summary>Where the counters begin.</summary>
        public const int Counted = Counts;
        /// <summary>Bytes of the ring: the counts, the counters, then the slots.</summary>
        public const int Bytes = Counts + Counters * 8 + Slots * Slot;
        /// <summary>Where the slots begin.</summary>
        public const int Slotted = Counts + Counters * 8;
        const string Taking = "record'slot", Counting = "record'count";
        const string Helper = """
            raw module Ring

            export fn slot(at: u64 in 0..=0x7FFFFFFFFFFF, id: u32 in 0..2047) -> ptr {
              add(u64, ptr(at + 8 + u64(id) * 8), 1)
              let n = add(u64, ptr(at), 1)
              let s = ptr(at + 81920 + (n & 131071) * 128)
              store(u32, s, id)
              return s
            }

            export fn count(at: u64 in 0..=0x7FFFFFFFFFFF, k: u32 in 0..8192) {
              add(u64, ptr(at + 16384 + u64(k) * 8), 1)
            }
            """;
        readonly Function slot, count;
        readonly List<Noting> noted = [];
        int counters;

        /// <summary>A noted function: its name as recorded, where each kept item of a call lies in its slot, and the counters of its own questions and loops.</summary>
        public sealed record Noting(string Name, IReadOnlyList<(Item Item, int Offset)> Slots) {
            public string[] Names => [.. Slots.Select(s => s.Item.Name)];
            /// <summary>Each question or loop by its source position, and the first of its two counters.</summary>
            public IReadOnlyList<(int At, bool Loop, int First)> Questions { get; init; } = [];
        }

        public ulong At { get; }
        /// <summary>Whether a function, as <c>Module.name</c> without a generic's version, is recorded: each version of a generic is noted alone.</summary>
        public Func<string, bool> Recorded { get; }
        /// <summary>The functions noted: a function's number is its place here.</summary>
        public IReadOnlyList<Noting> Noted { get { lock (noted) return [.. noted]; } }

        public Recording(ulong at, Func<string, bool> recorded) {
            (At, Recorded) = (at, recorded);
            var made = new Session().Compile([new Source("ring.puck", Helper)], false);
            slot = made.Modules["Ring"].Pir!.Functions.First(f => f.Name == "slot") with { Name = Taking };
            count = made.Modules["Ring"].Pir!.Functions.First(f => f.Name == "count") with { Name = Counting };
        }

        /// <summary>Where each kept item of a call of <paramref name="f"/> lies in a slot: at its natural alignment from byte 8, as many as the slot holds.</summary>
        public static List<(Item Item, int Offset)> Laid(Module m, Function f) {
            var (laid, offset) = (new List<(Item, int)>(), 8);
            foreach (var item in Shape(m, f).Where(i => i.Kept)) {
                var size = item.Type.Kind.Size * item.Type.Lanes;
                var align = Math.Min(size, 8);
                offset = (offset + align - 1) / align * align;
                if (offset + size > Slot) break;
                laid.Add((item, offset));
                offset += size;
            }
            return laid;
        }

        /// <summary>A function's name as recorded: <c>Module.name</c>, a generic's version included. Functions linked in from another module carry its name.</summary>
        static string Named(string module, string function) => function.Contains('.') ? function : module + "." + function;

        /// <summary>False for a function that must be copied into each caller (one passing or returning `u64x4`), which a recording build cannot keep as a call.</summary>
        public static bool Keepable(Function f) => !f.Params.Any(p => p.Type is { Kind: Kind.U64, Lanes: 4 }) && !f.Results.Any(r => r is { Kind: Kind.U64, Lanes: 4 });

        /// <summary>True if <paramref name="function"/>, seen from <paramref name="module"/>, is one that this build records.</summary>
        public bool Records(string module, string function) => !function.StartsWith("record'", StringComparison.Ordinal) && Recorded(Named(module, function).Split('\'')[0]);

        /// <summary>
        /// Gives each recorded function of a module its note: the module as the inliner left it, so that no check or pass sees the note, and the calls
        /// of recorded functions all go through their bodies. The helper is put beside them; other modules are left alone.
        /// </summary>
        public Module Insert(Module pir) {
            var any = false;
            var functions = pir.Functions.Select(f => {
                if (!Records(pir.Name, f.Name) || !Keepable(f)) return f;
                var laid = Laid(pir, f);
                var from = Base(f);
                var name = Named(pir.Name, f.Name);
                var at = new Value("record'at", new PType(Kind.U64));
                // Each question of the function's own code counts how often it is asked and how often it holds, each loop how often it runs and turns.
                var questions = new List<(int At, bool Loop, int First)>();
                var made = 0;
                List<Instr> Counter(int k) {
                    var number = new Value($"record'counter'{made++}", new PType(Kind.U32));
                    return [new Const(number, new UInt128[] { (UInt128)k }), new Puck.Pir.Call(Array.Empty<Value>(), Counting, new[] { at, number })];
                }
                Region Counted(Region r, Func<int> next) {
                    var body = new List<Instr>();
                    foreach (var i in r.Body) {
                        switch (i) {
                            case If { Answers: not Answers.Mostly } x: {
                                var k = next();
                                questions.Add((x.Mark.At - from, false, k));
                                body.AddRange(Counter(k));
                                var then = Counted(x.Then, next);
                                body.Add(x with { Then = then with { Body = Counter(k + 1).Concat(then.Body).ToArray() }, Else = x.Else is { } other ? Counted(other, next) : null });
                                break;
                            }
                            case If x:
                                body.Add(x with { Then = Counted(x.Then, next), Else = x.Else is { } otherwise ? Counted(otherwise, next) : null });
                                break;
                            case Loop l: {
                                var k = next();
                                questions.Add((l.Mark.At - from, true, k));
                                body.AddRange(Counter(k));
                                var inner = Counted(l.Body, next);
                                body.Add(l with { Body = inner with { Body = Counter(k + 1).Concat(inner.Body).ToArray() } });
                                break;
                            }
                            default:
                                body.Add(i);
                                break;
                        }
                    }
                    return r with { Body = body.ToArray() };
                }
                int id;
                Region counted;
                lock (noted) {
                    // One function seen from two images has one shape; a second shape, if ever, is noted as another function of the same name.
                    id = noted.FindIndex(n => n.Name == name && n.Names.SequenceEqual(laid.Select(l => l.Item.Name)));
                    var fresh = id < 0;
                    // A function noted before counts into the same counters again, in the same order.
                    var again = fresh ? null : new Queue<int>(noted[id].Questions.Select(q => q.First));
                    counted = Counted(f.Body, () => again?.Count > 0 ? again.Dequeue() : (counters += 2) - 2);
                    if (fresh) {
                        id = noted.Count;
                        noted.Add(new(name, laid) { Questions = [.. questions] });
                    }
                }
                Require.That(counters <= Counters, "REC03", $"A recording build counts at most {Counters / 2} questions and loops");
                Require.That(id < Most, "REC02", $"A recording build notes at most {Most} functions");
                any = true;
                var (number, into) = (new Value("record'id", new PType(Kind.U32)), new Value("record'into", new PType(Kind.Ptr)));
                List<Instr> note = [new Const(at, new UInt128[] { At }), new Const(number, new UInt128[] { (UInt128)id }), new Puck.Pir.Call(new[] { into }, Taking, new[] { at, number })];
                foreach (var ((item, offset), k) in laid.Select((l, k) => (l, k))) {
                    var given = f.Params[item.Param];
                    if (item.Through is { } past) {
                        var read = new Value($"record'read'{k}", item.Type);
                        note.Add(new Load(read, given, past));
                        given = read;
                    }
                    note.Add(new Puck.Pir.Store(given, into, offset));
                }
                return f with { Body = counted with { Body = note.Concat(counted.Body).ToArray() } };
            }).ToArray();
            return any ? pir with { Functions = functions.Append(slot).Append(count).ToArray() } : pir;
        }
    }

    /// <summary>
    /// The arguments of each called function that every call site in <paramref name="callers"/> writes as a constant, by the names a record keeps them
    /// by: an argument the callers' code passes as a constant is compiled into each caller's copy. Only arguments that are not pointers or lengths count.
    /// </summary>
    public static Dictionary<string, IReadOnlyList<string>> Written(IEnumerable<Module> callers, Func<string, (Module Module, Function Function)?> find) {
        var sites = new Dictionary<string, (int Calls, int[] Constant)>(StringComparer.Ordinal);
        foreach (var m in callers) {
            foreach (var g in m.Functions) {
                var constants = Rewrite.All(g.Body).OfType<Const>().Select(c => c.Result).ToHashSet();
                foreach (var c in Rewrite.All(g.Body).OfType<Puck.Pir.Call>()) {
                    var name = c.Callee.Contains('.') ? c.Callee : m.Name + "." + c.Callee;
                    (int Calls, int[] Constant) s = sites.TryGetValue(name, out var had) ? had : (0, new int[c.Args.Count]);
                    if (s.Constant.Length != c.Args.Count) continue;
                    for (var k = 0; k < c.Args.Count; k++) if (constants.Contains(c.Args[k])) s.Constant[k]++;
                    sites[name] = (s.Calls + 1, s.Constant);
                }
            }
        }
        var written = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var (name, (calls, constant)) in sites) {
            if (find(name) is not var (m, f)) continue;
            var names = Shape(m, f).Where(i => i.Kept && i.Through is null && !i.Name.EndsWith(".length", StringComparison.Ordinal) && i.Param < constant.Length && constant[i.Param] == calls)
                .Select(i => i.Name).ToList();
            if (names.Count > 0) written[name] = names;
        }
        return written;
    }

    /// <summary>The calls of each function in every world's record under <paramref name="home"/>, both parts together: its names, its tuples summed, its
    /// calls, and how many worlds call it.</summary>
    /// <summary>A function's calls over every world's record: its names, its tuples, its calls and ticks, what its callers write in, and how its questions and loops went.</summary>
    public sealed record Pool(IReadOnlyList<string> Names, List<(string Values, ulong Count)> Tuples, ulong Calls, ulong Ticks, IReadOnlyList<string> Written,
        IReadOnlyDictionary<int, (ulong Held, ulong Asked)> Asks, IReadOnlyDictionary<int, (ulong Turns, ulong Runs)> Loops);

    public static Dictionary<string, Pool> Pooled(string home) {
        var pooled = new Dictionary<string, (IReadOnlyList<string> Names, Dictionary<string, ulong> Tuples, ulong Calls, ulong Ticks, IReadOnlyList<string> Written)>(StringComparer.Ordinal);
        var asks = new Dictionary<string, Dictionary<int, (ulong Held, ulong Asked)>>(StringComparer.Ordinal);
        var loops = new Dictionary<string, Dictionary<int, (ulong Turns, ulong Runs)>>(StringComparer.Ordinal);
        var folder = FolderOf(home);
        if (!Directory.Exists(folder)) return [];
        foreach (var file in Directory.GetFiles(folder, "*.txt").Order(StringComparer.Ordinal)) {
            var record = Record.Parse(File.ReadAllText(file));
            // A world's ticks count once for a function, whichever parts of its record call it.
            var ticked = new HashSet<string>(StringComparer.Ordinal);
            foreach (var part in record.Parts) {
                foreach (var c in part.Functions) {
                    if (!pooled.TryGetValue(c.Function, out var one)) pooled[c.Function] = one = (c.Names, new(StringComparer.Ordinal), 0, 0, c.Written);
                    foreach (var (values, count) in c.Tuples) one.Tuples[values] = one.Tuples.GetValueOrDefault(values) + count;
                    pooled[c.Function] = one with { Calls = one.Calls + c.Count, Ticks = one.Ticks + (ticked.Add(c.Function) ? part.Ticks : 0) };
                    if (!asks.TryGetValue(c.Function, out var q)) asks[c.Function] = q = [];
                    foreach (var (at, held, asked) in c.Asks) q[at] = (q.GetValueOrDefault(at).Held + held, q.GetValueOrDefault(at).Asked + asked);
                    if (!loops.TryGetValue(c.Function, out var l)) loops[c.Function] = l = [];
                    foreach (var (at, turns, runs) in c.Loops) l[at] = (l.GetValueOrDefault(at).Turns + turns, l.GetValueOrDefault(at).Runs + runs);
                }
            }
        }
        return pooled.ToDictionary(p => p.Key, p => new Pool(p.Value.Names, [.. p.Value.Tuples.Select(t => (t.Key, t.Value))], p.Value.Calls, p.Value.Ticks, p.Value.Written,
            asks[p.Key], loops[p.Key]), StringComparer.Ordinal);
    }

    /// <summary>Counts calls by function and argument tuple, and the outcomes of the questions and loops of each function's own code, as a run makes them.</summary>
    public sealed class Tally {
        readonly Dictionary<string, (string[] Names, Dictionary<string, ulong> Tuples)> calls = new(StringComparer.Ordinal);
        readonly Dictionary<string, SortedDictionary<int, (ulong Held, ulong Asked)>> asks = new(StringComparer.Ordinal);
        readonly Dictionary<string, SortedDictionary<int, (ulong Turns, ulong Runs)>> loops = new(StringComparer.Ordinal);

        public void Add(string function, string[] names, string values) {
            if (!calls.TryGetValue(function, out var one)) calls[function] = one = (names, new(StringComparer.Ordinal));
            one.Tuples[values] = one.Tuples.GetValueOrDefault(values) + 1;
        }

        public void Asked(string function, int at, ulong held, ulong asked) {
            if (!asks.TryGetValue(function, out var one)) asks[function] = one = [];
            var (h, a) = one.GetValueOrDefault(at);
            one[at] = (h + held, a + asked);
        }

        public void Turned(string function, int at, ulong turns, ulong runs) {
            if (!loops.TryGetValue(function, out var one)) loops[function] = one = [];
            var (t, r) = one.GetValueOrDefault(at);
            one[at] = (t + turns, r + runs);
        }

        /// <summary>
        /// The part: each function's most common tuples exactly, then <see cref="Drawn"/> drawn from the rest by their counts, each standing for its share of
        /// them, so that values seldom repeated are not left out of a replay, and how its questions and loops went. <paramref name="counts"/> gives a
        /// function's calls where they are more than its tuples hold.
        /// </summary>
        public Part Part(string how, ulong ticks, IReadOnlyDictionary<string, IReadOnlyList<string>>? written = null, IReadOnlyDictionary<string, (string[] Names, ulong Count)>? counts = null) {
            // A function is listed if a call of it was seen or counted; questions alone, of a function never called, say nothing.
            var names = calls.Keys.Concat(counts?.Keys ?? []).Distinct().Order(StringComparer.Ordinal);
            return new(how, ticks, [.. names.Select(name => {
                var (given, tuples) = calls.TryGetValue(name, out var one) ? one : (counts![name].Names, new Dictionary<string, ulong>());
                var ordered = tuples.OrderByDescending(t => t.Value).ThenBy(t => t.Key, StringComparer.Ordinal).ToList();
                var kept = ordered.Take(Exact).Select(t => (t.Key, t.Value)).ToList();
                var rest = ordered.Skip(Exact).ToList();
                var left = rest.Aggregate(0UL, (s, t) => s + t.Value);
                if (left > 0) {
                    // Draws by count from a stream seeded by the function's name, so that the same run gives the same record.
                    var random = Pcg32.Seed(BitConverter.ToUInt64(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(name))), 1);
                    var drawn = new Dictionary<string, ulong>(StringComparer.Ordinal);
                    for (var k = 0; k < Drawn; k++) {
                        var r = ((ulong)random.Next() << 32 | random.Next()) % left;
                        var at = 0;
                        while (r >= rest[at].Value) r -= rest[at++].Value;
                        var share = left / Drawn + (k == 0 ? left % Drawn : 0);
                        drawn[rest[at].Key] = drawn.GetValueOrDefault(rest[at].Key) + share;
                    }
                    kept.AddRange(drawn.OrderByDescending(x => x.Value).ThenBy(x => x.Key, StringComparer.Ordinal).Select(x => (x.Key, x.Value)));
                }
                var total = counts?.GetValueOrDefault(name).Count is > 0 and var c ? c : tuples.Values.Aggregate(0UL, (s, x) => s + x);
                return new Calls(name, total, given, kept, Math.Min(Exact, ordered.Count)) {
                    Written = written?.GetValueOrDefault(name) ?? [],
                    Asks = asks.TryGetValue(name, out var q) ? [.. q.Select(x => (x.Key, x.Value.Held, x.Value.Asked))] : [],
                    Loops = loops.TryGetValue(name, out var l) ? [.. l.Select(x => (x.Key, x.Value.Turns, x.Value.Runs))] : [],
                };
            })]);
        }
    }
    /// <summary>
    /// Runs a composed world's own <c>begin</c> and <c>tick</c> in the interpreter from genesis, as the node would: the whole arena in one memory, and each
    /// block's environment wired as <c>Plans.wire</c> does, its tick counted from 1. Counts every call of a standard function. The world's
    /// identity, for its draws, is the SHA-256 of its name.
    /// </summary>
    public static Part Ticked(IReadOnlyDictionary<string, ModuleProduct> modules, WorldProduct world, ulong ticks) {
        const int Base = 4096;
        var plan = world.Plan;
        var arena = Arena.Genesis(plan, d => world.Layouts[d]);
        var code = plan.Blocks.Where(b => b.Tick != Block.None).ToList();
        var envs = (arena.Length + 7) / 8 * 8;
        var memory = new byte[envs + code.Sum(b => 40 + 8 * (b.Reads.Count + b.Writes.Count))];
        var id = Digest.Of(Encoding.UTF8.GetBytes(world.World));
        arena.CopyTo(memory, 0);
        var standard = modules.Values.Where(m => m.Symbol?.Source.Standard == true).Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        var tally = new Tally();
        var written = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var steps = new List<(Interpreter Run, int Self, int Env, bool Begins)>();
        var at = envs;
        foreach (var b in code) {
            var digest = plan.Code[(int)b.Code].Images[0].Image;
            var m = modules.Values.First(m => m.Image == digest);
            var roots = m.Pir!.Functions.Where(f => f.Name is "tick" or "begin").Select(f => f.Name).ToList();
            var linked = Compiled(Bodies.Linked(m.Pir!, roots, n => modules.GetValueOrDefault(n)?.Pir), roots, standard);
            FunctionSymbol? Source(string name) => name.IndexOf('.') is > 0 and var dot && modules.TryGetValue(name[..dot], out var mp)
                ? mp.Symbol?.Functions.FirstOrDefault(s => s.Name == name[(dot + 1)..]) : null;
            var callees = linked.Functions.ToDictionary(f => f.Name, f => Reducer(linked, f, Source(f.Name)), StringComparer.Ordinal);
            foreach (var (name, names) in Written([linked], n => linked.Functions.FirstOrDefault(f => f.Name == n) is { } f ? (linked, f) : null)) written.TryAdd(name, names);
            var owners = Owners(linked, standard);
            // Every question and loop of a called function is listed, asked or not, so that a record says which ways the run never took.
            foreach (var (i, (f, place)) in owners) {
                if (i is Loop) tally.Turned(f, place, 0, 0);
                else tally.Asked(f, place, 0, 0);
            }
            Interpreter? run = null;
            run = new Interpreter(linked, memory) {
                MemoryBase = Base,
                Calling = (to, args) => {
                    if (to.IndexOf('.') is > 0 and var dot && standard.Contains(to[..dot]) && callees.TryGetValue(to, out var r)) tally.Add(to, r.Names, r.Values(args, run!.Peek));
                },
                Chose = (i, holds) => {
                    if (owners.TryGetValue(i, out var f)) tally.Asked(f.Function, f.At, holds ? 1UL : 0, 1);
                },
                Turned = (l, n) => {
                    if (owners.TryGetValue(l, out var f)) tally.Turned(f.Function, f.At, (ulong)n, 1);
                },
            };
            var (d0, d1, d2) = Philox.Instance(id.Bytes, b.Was.Count > 0 ? b.Was[0] : b.Key);
            BinaryPrimitives.WriteUInt32LittleEndian(memory.AsSpan(at + 16), d0);
            BinaryPrimitives.WriteUInt32LittleEndian(memory.AsSpan(at + 20), d1);
            BinaryPrimitives.WriteUInt32LittleEndian(memory.AsSpan(at + 24), d2);
            BinaryPrimitives.WriteUInt32LittleEndian(memory.AsSpan(at + 32), (uint)b.Reads.Count);
            BinaryPrimitives.WriteUInt32LittleEndian(memory.AsSpan(at + 36), (uint)b.Writes.Count);
            var list = at + 40;
            foreach (var offset in b.Reads.Concat(b.Writes)) {
                BinaryPrimitives.WriteUInt64LittleEndian(memory.AsSpan(list), (ulong)(Base + offset));
                list += 8;
            }
            steps.Add((run, Base + (int)b.Offset, Base + at, roots.Contains("begin")));
            at = list;
        }
        for (var t = 1UL; t <= ticks; t++) {
            foreach (var s in steps) BinaryPrimitives.WriteUInt64LittleEndian(memory.AsSpan(s.Env - Base), t);
            if (t == 1) {
                foreach (var s in steps.Where(s => s.Begins)) {
                    s.Run.Steps = 1_000_000_000;
                    s.Run.Call("begin", [[s.Self], [s.Env]]);
                }
            }
            foreach (var s in steps) {
                s.Run.Steps = 1_000_000_000;
                s.Run.Call("tick", [[s.Self], [s.Env]]);
            }
        }
        return tally.Part(ByInterpreter, ticks, written);
    }
}
