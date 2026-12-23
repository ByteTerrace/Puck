using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Records standard-function calls made by running worlds and serializes them under <c>spec/records/</c> (<c>spec/budget.md §2</c>).
/// </summary>
/// <remarks>A <c>workload</c> block is checked against recorded calls from worlds that invoke its function.</remarks>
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
    /// the price model's estimate of its tick, which moves when the model does while no call changes. The images are those of the baseline target,
    /// which records are made for: the calls are the same at both.
    /// </summary>
    public static Digest Shaping(params Plan[] plans) => Digest.Of(Encoding.ASCII.GetBytes(string.Join("\n",
        plans.SelectMany(p => p.Code.Select(c => c.Image.ToString())).Order(StringComparer.Ordinal))));

    /// <summary>
    /// Returns the source offset from which a function's branch conditions and loops are indexed (the least non-zero mark in its body).
    /// </summary>
    /// <remarks>Relative offsets keep record keys stable across edits above the function.</remarks>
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
    /// What a record stores for one function: call count, parameter names, the most frequent argument tuples counted exactly plus a weighted sample
    /// from the rest, and observed counts for each branch condition and loop in the function's own body.
    /// </summary>
    /// <param name="Exact">Number of leading entries in <paramref name="Tuples"/> counted exactly; trailing entries are sampled and weighted by their share of the remaining calls.</param>
    public sealed record Calls(string Function, ulong Count, IReadOnlyList<string> Names, IReadOnlyList<(string Values, ulong Count)> Tuples, int Exact) {
        /// <summary>Arguments that every call site passes as a constant, which callers inline.</summary>
        public IReadOnlyList<string> Written { get; init; } = [];
        /// <summary>What the branches, loops and divisions of the function's own body did, by relative source offset (<see cref="Places"/>).</summary>
        public IReadOnlyDictionary<(What Of, int At), Count[]> Counts { get; init; } = new Dictionary<(What, int), Count[]>();
    }

    /// <summary>What a record counts in a function's body, by the word that begins its line.</summary>
    public enum What { Ask, Loop, Divide }

    /// <summary>The times that a branch's condition held of those that it was asked, the turns of a loop in all its runs, or the bits of a division's quotients in all of them.</summary>
    public readonly record struct Count(ulong Part, ulong Whole) {
        public double Mean => Whole == 0 ? 0 : (double)Part / Whole;
        public static Count operator +(Count a, Count b) => new(a.Part + b.Part, a.Whole + b.Whole);
        /// <summary>Two counts of one source position together, or the sums if they come from code with another number of branches there.</summary>
        public static Count[] Both(Count[]? a, Count[] b) => a is null ? b : a.Length == b.Length ? [.. a.Zip(b, (x, y) => x + y)] : [Sum(a) + Sum(b)];
        public static Count Sum(Count[] all) => all.Aggregate(default(Count), (x, y) => x + y);
    }

    /// <summary>
    /// The branch conditions, loops and whole divisions of a function's own body that a record counts, each with its source offset from <see cref="Base"/> and its place among those
    /// of its kind at that offset: the arms of an `if ... else if` all stand where the first `if` does.
    /// </summary>
    public static IEnumerable<(Instr Of, What What, int At, int Nth)> Places(Function f) {
        var from = Base(f);
        var had = new Dictionary<(What, int), int>();
        foreach (var i in Rewrite.All(f.Body)) {
            What? what = i switch { If => What.Ask, Loop => What.Loop, Binary { Op: Arith.Div or Arith.Rem, Result.Type: { IsInt: true, Lanes: 1 } } => What.Divide, _ => null };
            if (what is not { } one) continue;
            var at = i.Mark.At - from;
            var nth = had.GetValueOrDefault((one, at));
            had[(one, at)] = nth + 1;
            yield return (i, one, at, nth);
        }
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
                s.Append("# Recorded calls of standard functions made by this world. Refresh every record with:\n");
                s.Append($"#   {Refresh}\n");
                s.Append("# Tuples with × are exact counts; tuples with ~ are weighted samples from the remaining calls. `ask` lines record\n");
                s.Append("# branch true/evaluated counts; `loop` lines record total loop iterations/entries, `divide` lines the bits of all quotients/divisions,\n");
                s.Append("# at relative source offsets, one after the other where several stand at one offset.\n");
                s.Append($"world {World}, code {Code}\n");
                if (Machine.Length > 0) s.Append($"machine {Machine}\n");
                foreach (var part in Parts) {
                    s.Append($"by {part.How}, {part.Ticks} ticks\n");
                    foreach (var f in part.Functions) {
                        var rate = ((double)f.Count / Math.Max(part.Ticks, 1)).ToString("0.00", CultureInfo.InvariantCulture);
                        s.Append($"{f.Function} {rate} a tick, {f.Count} calls ({string.Join(", ", f.Names)}){(f.Written.Count > 0 ? " written " + string.Join(", ", f.Written) : "")}\n");
                        for (var k = 0; k < f.Tuples.Count; k++) s.Append($"  {f.Tuples[k].Values} {(k < f.Exact ? "×" : "~")} {f.Tuples[k].Count}\n");
                        foreach (var ((what, at), each) in f.Counts.OrderBy(c => c.Key)) s.Append($"  {Word(what)} {at}: {string.Join(", ", each.Select(c => $"{c.Part} / {c.Whole}"))}\n");
                    }
                }
                return s.ToString();
            }
        }

        static string Word(What what) => what.ToString().ToLowerInvariant();

        public static Record Parse(string text) {
            var (world, plan, machine) = ("", Digest.Zero, "");
            var parts = new List<Part>();
            List<Calls>? functions = null;
            var (how, ticks) = ("", 0UL);
            Calls? one = null;
            var (tuples, counts, exact) = (new List<(string, ulong)>(), new Dictionary<(What, int), Count[]>(), 0);
            void Close() {
                if (one is not null) functions!.Add(one with { Tuples = [.. tuples], Exact = exact, Counts = counts });
                (one, tuples, counts, exact) = (null, [], [], 0);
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
                } else if (Enum.GetValues<What>().Where(w => line.StartsWith($"  {Word(w)} ", StringComparison.Ordinal)).ToList() is [var what]) {
                    var colon = line.IndexOf(':');
                    var at = int.Parse(line[(line.IndexOf(' ', 2) + 1)..colon], CultureInfo.InvariantCulture);
                    counts.Add((what, at), [.. line[(colon + 2)..].Split(", ").Select(c => c.Split(" / ")).Select(c => new Count(Number(c[0]), Number(c[1])))]);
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
    /// <param name="source">The function signature, if known: each of its views of whole numbers is also kept by what its contents are like (<see cref="Contents"/>).</param>
    public static (string[] Names, Func<BigInteger[][], Func<PType, ulong, BigInteger[]>, string> Values) Reducer(Module m, Function f, InterfaceExport? source = null) {
        var kept = Shape(m, f).Where(i => i.Kept).ToList();
        var contents = Contents(f, source);
        static string Lanes(BigInteger[] v) => v.Length == 1 ? v[0].ToString(CultureInfo.InvariantCulture) : $"({string.Join(" ", v.Select(x => x.ToString(CultureInfo.InvariantCulture)))})";
        string[] names = [.. kept.Select(i => i.Name), .. contents.SelectMany(c => new[] { c.Name + ".sorted", c.Name + ".span", c.Name + ".width" })];
        return (names, (args, peek) => string.Join(", ", kept.Select(i => Lanes(i.Through is { } at ? peek(i.Type, (ulong)(args[i.Param][0] + at)) : args[i.Param]))
            .Concat(contents.SelectMany(c => Described(c.Element, (ulong)args[c.Param][0], (long)args[c.Param + 1][0], peek)))));
    }

    /// <summary>
    /// Integer view parameters of <paramref name="f"/> with each view's pointer parameter index and element type.
    /// </summary>
    /// <remarks>Branches may inspect view contents (for example, <c>Sorts.sort_by_key</c> picks insertion vs. radix sort based on sortedness and key bit span), which zeroed replay buffers would distort.</remarks>
    public static IReadOnlyList<(string Name, int Param, PType Element)> Contents(Function f, InterfaceExport? source) {
        if (source is null) return [];
        var found = new List<(string, int, PType)>();
        for (var i = 0; i < source.Parameters.Count; i++) {
            if (source.Parameters[i] is not Ty.View { Element: Ty.Plain { Type: { IsInt: true, Lanes: 1, Kind.IsWide: false } element } }) continue;
            var name = source.Names?[i] ?? "";
            var at = f.Params.ToList().FindIndex(p => p.Name == name + "'0");
            if (at >= 0 && at + 1 < f.Params.Count && f.Params[at + 1].Name == name + "'1") found.Add((name, at, element));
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
    /// Inlines callees reachable from <paramref name="roots"/> while keeping standard-library calls out-of-line so each keeps its own branch and loop offsets.
    /// </summary>
    /// <remarks>Constant folding across calls is skipped so call sites preserve source arguments; native builds may fold some constants and omit those branches from their counts.</remarks>
    public static Module Compiled(Module linked, IReadOnlyList<string> roots, ISet<string> standard) =>
        Inliner.Run(linked, roots, name => name.IndexOf('.') is > 0 and var dot && standard.Contains(name[..dot]));

    /// <summary>Maps each branch condition, loop and division in standard functions of <paramref name="m"/> to its owning function name and its place there (<see cref="Places"/>).</summary>
    public static Dictionary<Instr, (string Function, What What, int At, int Nth)> Owners(Module m, ISet<string> standard) {
        var owners = new Dictionary<Instr, (string, What, int, int)>(ReferenceEqualityComparer.Instance);
        foreach (var f in m.Functions.Where(f => f.Name.IndexOf('.') is > 0 and var dot && standard.Contains(f.Name[..dot]))) {
            foreach (var (i, what, at, nth) in Places(f)) owners[i] = (f.Name, what, at, nth);
        }
        return owners;
    }

    /// <summary>
    /// Active recording build for the current async context only, because recording builds emit instrumented images distinct from regular builds.
    /// </summary>
    static readonly AsyncLocal<Recording?> recorded = new();
    public static Recording? Recorded { get => recorded.Value; set => recorded.Value = value; }

    /// <summary>
    /// Instruments selected functions to log calls into a fixed-address ring buffer reserved by the host.
    /// </summary>
    /// <remarks>Helpers are spliced into each instrumented module, avoiding new imports or cells so modules stay inlinable.</remarks>
    public sealed class Recording {
        /// <summary>Bytes of the counts: the total, then one word for each noted function.</summary>
        const int Counts = 16384;
        /// <summary>Most functions that one build notes.</summary>
        public const int Most = Counts / 8 - 1;
        /// <summary>Slots in the ring. A run that makes more calls keeps the last ones, and the counts keep them all.</summary>
        public const int Slots = 1 << 17;
        /// <summary>Bytes of a slot: the function's number, then what is kept of its call.</summary>
        public const int Slot = 128;
        /// <summary>Counters for branches and loops: each branch has two (evaluated, true) and each loop has two (entries, iterations).</summary>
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
              atomic_add(u64, ptr(at + 8 + u64(id) * 8), 1)
              let n = atomic_add(u64, ptr(at), 1)
              let s = ptr(at + 81920 + (n & 131071) * 128)
              store(u32, s, id)
              return s
            }

            export fn count(at: u64 in 0..=0x7FFFFFFFFFFF, k: u32 in 0..8192) {
              atomic_add(u64, ptr(at + 16384 + u64(k) * 8), 1)
            }
            """;
        readonly Function slot, count;
        readonly List<Noting> noted = [];
        int counters;

        /// <summary>A noted function: its name as recorded, where each kept item of a call lies in its slot, and the counters of its own questions and loops.</summary>
        public sealed record Noting(string Name, IReadOnlyList<(Item Item, int Offset)> Slots) {
            public string[] Names => [.. Slots.Select(s => s.Item.Name)];
            /// <summary>The place of each branch condition or loop (<see cref="Places"/>), and the index of its first counter.</summary>
            public IReadOnlyList<(What What, int At, int Nth, int First)> Questions { get; init; } = [];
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
                var places = Places(f).ToDictionary<(Instr Of, What What, int At, int Nth), Instr, (int At, int Nth)>(p => p.Of, p => (p.At, p.Nth), ReferenceEqualityComparer.Instance);
                var name = Named(pir.Name, f.Name);
                var at = new Value("record'at", new PType(Kind.U64));
                // Count evaluated/true for each branch condition, and entries/iterations for each loop.
                var questions = new List<(What What, int At, int Nth, int First)>();
                var made = 0;
                List<Instr> Counter(int k) {
                    var number = new Value($"record'counter'{made++}", new PType(Kind.U32));
                    return [new Const(number, new UInt128[] { (UInt128)k }), new Puck.Pir.Call(Array.Empty<Value>(), Counting, new[] { at, number })];
                }
                Region Counted(Region r, Func<int> next) {
                    var body = new List<Instr>();
                    foreach (var i in r.Body) {
                        switch (i) {
                            case If x: {
                                var k = next();
                                questions.Add((What.Ask, places[x].At, places[x].Nth, k));
                                body.AddRange(Counter(k));
                                var then = Counted(x.Then, next);
                                body.Add(x with { Then = then with { Body = Counter(k + 1).Concat(then.Body).ToArray() }, Else = x.Else is { } other ? Counted(other, next) : null });
                                break;
                            }
                            case Loop l: {
                                var k = next();
                                questions.Add((What.Loop, places[l].At, places[l].Nth, k));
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
                Require.That(counters <= Counters, "REC03", $"Recording build exceeded limit of {Counters / 2} branches and loops; narrow the recorded function set");
                Require.That(id < Most, "REC02", $"Recording build exceeded limit of {Most} functions; narrow the recorded function set");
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

    /// <summary>Aggregates recorded calls for one function across all world records, including branch and loop counts.</summary>
    public sealed record Pool(IReadOnlyList<string> Names, List<(string Values, ulong Count)> Tuples, ulong Calls, ulong Ticks, IReadOnlyList<string> Written,
        IReadOnlyDictionary<(What Of, int At), Count[]> Counts);

    public static Dictionary<string, Pool> Pooled(string home, Func<string, string, bool>? only = null) {
        var pooled = new Dictionary<string, (IReadOnlyList<string> Names, Dictionary<string, ulong> Tuples, ulong Calls, ulong Ticks, IReadOnlyList<string> Written)>(StringComparer.Ordinal);
        var counts = new Dictionary<string, Dictionary<(What, int), Count[]>>(StringComparer.Ordinal);
        var folder = FolderOf(home);
        if (!Directory.Exists(folder)) return [];
        foreach (var file in Directory.GetFiles(folder, "*.txt").Order(StringComparer.Ordinal)) {
            var record = Record.Parse(File.ReadAllText(file));
            // A world's ticks count once for a function, whichever parts of its record call it.
            var ticked = new HashSet<string>(StringComparer.Ordinal);
            foreach (var part in record.Parts.Where(p => only?.Invoke(record.World, p.How) != false)) {
                foreach (var c in part.Functions) {
                    if (!pooled.TryGetValue(c.Function, out var one)) pooled[c.Function] = one = (c.Names, new(StringComparer.Ordinal), 0, 0, c.Written);
                    foreach (var (values, count) in c.Tuples) one.Tuples[values] = one.Tuples.GetValueOrDefault(values) + count;
                    pooled[c.Function] = one with { Calls = one.Calls + c.Count, Ticks = one.Ticks + (ticked.Add(c.Function) ? part.Ticks : 0) };
                    if (!counts.TryGetValue(c.Function, out var had)) counts[c.Function] = had = [];
                    foreach (var (place, each) in c.Counts) had[place] = Count.Both(had.GetValueOrDefault(place), each);
                }
            }
        }
        return pooled.ToDictionary(p => p.Key, p => new Pool(p.Value.Names, [.. p.Value.Tuples.Select(t => (t.Key, t.Value))], p.Value.Calls, p.Value.Ticks, p.Value.Written,
            counts[p.Key]), StringComparer.Ordinal);
    }

    /// <summary>Counts calls by function and argument tuple, plus branch and loop outcomes during a run.</summary>
    public sealed class Tally {
        readonly Dictionary<string, (string[] Names, Dictionary<string, ulong> Tuples)> calls = new(StringComparer.Ordinal);
        readonly Dictionary<string, Dictionary<(What, int), List<Count>>> counted = new(StringComparer.Ordinal);

        public void Add(string function, string[] names, string values) {
            if (!calls.TryGetValue(function, out var one)) calls[function] = one = (names, new(StringComparer.Ordinal));
            one.Tuples[values] = one.Tuples.GetValueOrDefault(values) + 1;
        }

        /// <summary>Adds to the count at a place of a function (<see cref="Places"/>); one that is only named so far counts 0 of 0.</summary>
        public void Counted(string function, What what, int at, int nth, Count more) {
            if (!counted.TryGetValue(function, out var one)) counted[function] = one = [];
            if (!one.TryGetValue((what, at), out var each)) one[(what, at)] = each = [];
            while (each.Count <= nth) each.Add(default);
            each[nth] += more;
        }

        /// <summary>
        /// Builds a <see cref="CallRecords.Part"/> keeping the top <see cref="Exact"/> tuples verbatim and <see cref="Drawn"/> weighted samples from the remainder, plus branch and loop counts.
        /// </summary>
        /// <param name="counts">Overrides total call counts when a function was called more times than fit in the tuple ring.</param>
        public Part Part(string how, ulong ticks, IReadOnlyDictionary<string, IReadOnlyList<string>>? written = null, IReadOnlyDictionary<string, (string[] Names, ulong Count)>? counts = null) {
            // Record functions that were seen or counted; branch entries alone for uncalled functions are omitted.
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
                    Counts = counted.GetValueOrDefault(name)?.ToDictionary(p => p.Key, p => p.Value.ToArray()) ?? [],
                };
            })]);
        }
    }
    /// <summary>Where the memory of a played world begins.</summary>
    internal const int Begins = 4096;

    /// <summary>
    /// Runs a composed world's own <c>begin</c> and <c>tick</c> in the interpreter from genesis, as the node would: the whole arena in one memory, and each
    /// block's environment wired as <c>Plans.wire</c> does, its tick counted from 1. Counts every call of a standard function. The world's
    /// identity, for its draws, is the SHA-256 of its name.
    /// </summary>
    public static Part Ticked(IReadOnlyDictionary<string, ModuleProduct> modules, WorldProduct world, ulong ticks) =>
        Played(modules, world, Digest.Of(Encoding.UTF8.GetBytes(world.World)), ticks).Calls;

    /// <summary>Plays a world with the identity <paramref name="id"/> in the interpreter, as <see cref="Ticked"/> says, and also returns its arena after the last tick.</summary>
    internal static (Part Calls, byte[] Arena) Played(IReadOnlyDictionary<string, ModuleProduct> modules, WorldProduct world, Digest id, ulong ticks) {
        var standard = modules.Values.Where(m => m.Source?.Standard == true).Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        var tally = new Tally();
        var written = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var ran = new List<(Interpreter, Dictionary<Instr, (string Function, What What, int At, int Nth)>)>();
        var arena = Play(modules, world, id, ticks, (b, m, roots, memory) => {
            var linked = Compiled(Bodies.Linked(m.Pir!, roots, n => modules.GetValueOrDefault(n)?.Pir), roots, standard);
            InterfaceExport? Source(string name) => name.IndexOf('.') is > 0 and var dot && modules.TryGetValue(name[..dot], out var mp)
                ? mp.Signature(name[(dot + 1)..]) : null;
            var callees = linked.Functions.ToDictionary(f => f.Name, f => Reducer(linked, f, Source(f.Name)), StringComparer.Ordinal);
            foreach (var (name, names) in Written([linked], n => linked.Functions.FirstOrDefault(f => f.Name == n) is { } f ? (linked, f) : null)) written.TryAdd(name, names);
            var owners = Owners(linked, standard);
            // Pre-register every branch and loop so the record distinguishes never-taken paths.
            foreach (var (f, what, at, nth) in owners.Values) tally.Counted(f, what, at, nth, default);
            Interpreter? run = null;
            run = new Interpreter(linked, memory) {
                MemoryBase = Begins, Counting = true,
                Watched = to => to.IndexOf('.') is > 0 and var dot && standard.Contains(to[..dot]) && callees.ContainsKey(to),
                Calling = (to, args) => tally.Add(to, callees[to].Names, callees[to].Values(args, run!.Peek)),
            };
            ran.Add((run, owners));
            return run.Within(MostSteps);
        });
        foreach (var (run, owners) in ran) {
            foreach (var (i, did) in run.Counts) {
                if (i is If or Loop or Binary && owners.TryGetValue(i, out var f)) tally.Counted(f.Function, f.What, f.At, f.Nth, new(did.Part, did.Whole));
            }
        }
        return (tally.Part(ByInterpreter, ticks, written), arena);
    }

    /// <summary>
    /// Plays a world's own <c>begin</c> and <c>tick</c> as <see cref="Ticked"/> says, and returns its arena after the last tick. <paramref name="run"/> makes what
    /// runs each block that has either, from the block, its module, the names of the two that it has, and the memory that all share.
    /// </summary>
    internal static byte[] Play(IReadOnlyDictionary<string, ModuleProduct> modules, WorldProduct world, Digest id, ulong ticks,
        Func<Block, ModuleProduct, IReadOnlyList<string>, byte[], Runs> run) {
        var play = Wire(modules, world, id, run);
        for (var t = 1UL; t <= ticks; t++) play.Advance(t);
        return play.Memory[..(int)world.Plan.ArenaSize];
    }

    /// <summary>Runs a function of a block.</summary>
    internal delegate BigInteger[][] Runs(string name, params BigInteger[][] args);

    /// <summary>The most steps of the interpreter in one call of a block's function.</summary>
    internal const long MostSteps = 1_000_000_000;

    internal sealed record Step(Block Block, Runs Run, int Self, int Env, bool Begins, bool Ticks);

    internal static Playback Wire(IReadOnlyDictionary<string, ModuleProduct> modules, WorldProduct world, Digest id,
        Func<Block, ModuleProduct, IReadOnlyList<string>, byte[], Runs> run, bool decisions = false) {
        var plan = world.Plan;
        var answers = decisions ? plan.Answers.ToLookup(a => plan.Blocks[(int)a.Block].Key) : null;
        var arena = Arena.Genesis(plan, d => world.Layouts[d]);
        // A module that only begins, such as one that draws a map, runs too.
        var code = plan.Blocks.Where(b => b.Code != Block.None)
            .Select(b => (Block: b, Made: world.Made.GetValueOrDefault(b.Key) ?? modules.Values.First(m => m.Image == plan.Code[(int)b.Code].Image)))
            .Where(c => c.Block.Tick != Block.None || c.Made.Begin != Block.None || answers?.Contains(c.Block.Key) == true).ToList();
        var envs = (arena.Length + 7) / 8 * 8;
        var room = decisions ? plan.Answers.Select(a => world.Layout(a.Question).Size).DefaultIfEmpty().Max() : 0;
        var memory = new byte[envs + code.Sum(c => 40 + 8 * c.Block.Inputs.Count) + room];
        arena.CopyTo(memory, 0);
        var steps = new List<Step>();
        var at = envs;
        foreach (var (b, m) in code) {
            var roots = m.Pir!.Functions.Where(f => f.Name is "tick" or "begin").Select(f => f.Name).ToList();
            if (answers is not null) roots.AddRange(answers[b.Key].Select(a => m.Roots[(int)a.Ordinal]));
            var (d0, d1, d2) = Philox.Instance(id.Bytes, b.Was.Count > 0 ? b.Was[0] : b.Key);
            BinaryPrimitives.WriteUInt32LittleEndian(memory.AsSpan(at + 16), d0);
            BinaryPrimitives.WriteUInt32LittleEndian(memory.AsSpan(at + 20), d1);
            BinaryPrimitives.WriteUInt32LittleEndian(memory.AsSpan(at + 24), d2);
            BinaryPrimitives.WriteUInt32LittleEndian(memory.AsSpan(at + 32), (uint)b.Inputs.Count);
            var list = at + 40;
            foreach (var offset in b.Inputs) {
                BinaryPrimitives.WriteUInt64LittleEndian(memory.AsSpan(list), (ulong)(Begins + offset));
                list += 8;
            }
            var one = run(b, m, roots, memory);
            steps.Add(new(b, one, Begins + (int)b.Offset, Begins + at, roots.Contains("begin"), roots.Contains("tick")));
            at = list;
        }
        return new Playback(plan, memory, steps);
    }

    internal sealed class Playback(Plan plan, byte[] memory, List<Step> steps) {
        internal byte[] Memory => memory;
        internal void Advance(ulong t, Action<Step, string>? entering = null, Action<IReadOnlyList<Step>>? decide = null, IReadOnlySet<Block>? added = null, Action<IReadOnlyList<Step>>? answered = null) {
            foreach (var s in steps) BinaryPrimitives.WriteUInt64LittleEndian(memory.AsSpan(s.Env - Begins), t);
            foreach (var s in steps.Where(s => s.Begins && (t == 1 || added?.Contains(s.Block) == true))) {
                entering?.Invoke(s, "begin");
                s.Run("begin", [s.Self], [s.Env]);
            }
            decide?.Invoke(steps);
            foreach (var s in steps.Where(s => s.Ticks)) {
                entering?.Invoke(s, "tick");
                s.Run("tick", [s.Self], [s.Env]);
            }
            answered?.Invoke(steps);
            // The node numbers a new question after the tick that asked it (spec/input.md §5). No other world answers here.
            foreach (var (a, place) in plan.Asks.SelectMany(a => Enumerable.Range(0, (int)a.Places).Select(i => (a, i)))) {
                var record = memory.AsSpan((int)(a.Offset + Ask.RecordAt + (place * a.Stride)));
                if (record[(int)Ask.WaitsAt] != 0 && record[(int)Ask.AskedAt..(int)Ask.AnsweredAt].SequenceEqual(record[(int)Ask.AnsweredAt..(int)Ask.WaitsAt]))
                    BinaryPrimitives.WriteUInt64LittleEndian(record[(int)Ask.AskedAt..], t);
            }
        }
    }
}
