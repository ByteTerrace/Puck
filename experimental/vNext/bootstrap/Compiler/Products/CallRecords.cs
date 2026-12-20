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
    /// <summary>Ticks that a record runs: ten seconds at 60 Hz.</summary>
    public const ulong Ticks = 600;
    /// <summary>The most common argument tuples kept for each function. The rest are counted together as <c>other</c>.</summary>
    public const int Kept = 64;
    /// <summary>How a part of a record was made: a world's own ticks in the interpreter.</summary>
    public const string ByInterpreter = "the interpreter, running the world's own ticks";
    /// <summary>How a part of a record was made: the node's calls, in the native node that NodeHost runs.</summary>
    public const string ByNode = "NodeHost, running the native node";

    /// <summary>The calls of one function: how many, with its arguments named and the most common tuples of their values.</summary>
    public sealed record Calls(string Function, ulong Count, IReadOnlyList<string> Names, IReadOnlyList<(string Values, ulong Count)> Tuples, ulong Other) {
        /// <summary>The arguments that every call site in the run's code writes as a constant, which the callers' copies have compiled in.</summary>
        public IReadOnlyList<string> Written { get; init; } = [];
    }

    /// <summary>The calls that one way of running a world recorded.</summary>
    public sealed record Part(string How, ulong Ticks, IReadOnlyList<Calls> Functions);

    /// <summary>A world's record: the plan it was made from, so that a changed world shows its record stale, and each part.</summary>
    public sealed record Record(string World, Digest Plan, IReadOnlyList<Part> Parts) {
        public string Text {
            get {
                var s = new StringBuilder();
                s.Append("# The calls of standard functions that this world makes, as recorded. Refresh every record with:\n");
                s.Append($"#   {Refresh}\n");
                s.Append($"world {World}, plan {Plan}\n");
                foreach (var part in Parts) {
                    s.Append($"by {part.How}, {part.Ticks} ticks\n");
                    foreach (var f in part.Functions) {
                        var rate = ((double)f.Count / Math.Max(part.Ticks, 1)).ToString("0.00", CultureInfo.InvariantCulture);
                        s.Append($"{f.Function} {rate} a tick ({string.Join(", ", f.Names)}){(f.Written.Count > 0 ? " written " + string.Join(", ", f.Written) : "")}\n");
                        foreach (var (values, count) in f.Tuples) s.Append($"  {values} × {count}\n");
                        if (f.Other > 0) s.Append($"  other × {f.Other}\n");
                    }
                }
                return s.ToString();
            }
        }

        public static Record Parse(string text) {
            var (world, plan) = ("", Digest.Zero);
            var parts = new List<Part>();
            List<Calls>? functions = null;
            var (how, ticks) = ("", 0UL);
            (string Name, List<string> Names, List<(string, ulong)> Tuples, ulong Other, List<string> Written)? one = null;
            void Close() {
                if (one is { } f) functions!.Add(new(f.Name, (ulong)f.Tuples.Sum(t => (decimal)t.Item2) + f.Other, f.Names, f.Tuples, f.Other) { Written = f.Written });
                one = null;
            }
            void End() {
                Close();
                if (functions is not null) parts.Add(new(how, ticks, functions));
                functions = null;
            }
            foreach (var line in text.Split('\n')) {
                if (line.Length == 0 || line.StartsWith('#')) continue;
                if (line.StartsWith("world ", StringComparison.Ordinal)) {
                    var at = line.IndexOf(", plan ", StringComparison.Ordinal);
                    (world, plan) = (line[6..at], Digest.Parse(line[(at + 7)..], "REC01", "record plan"));
                } else if (line.StartsWith("by ", StringComparison.Ordinal)) {
                    End();
                    var at = line.LastIndexOf(", ", StringComparison.Ordinal);
                    (how, ticks, functions) = (line[3..at], ulong.Parse(line[(at + 2)..].Split(' ')[0], CultureInfo.InvariantCulture), []);
                } else if (line.StartsWith("  ", StringComparison.Ordinal)) {
                    var at = line.LastIndexOf(" × ", StringComparison.Ordinal);
                    var (values, count) = (line[2..at], ulong.Parse(line[(at + 3)..], CultureInfo.InvariantCulture));
                    if (values == "other") one = one!.Value with { Other = count };
                    else one!.Value.Tuples.Add((values, count));
                } else {
                    Close();
                    var open = line.IndexOf(" (", StringComparison.Ordinal);
                    var close = line.IndexOf(')', open);
                    var names = line[(open + 2)..close];
                    var written = line[(close + 1)..].StartsWith(" written ", StringComparison.Ordinal) ? line[(close + 10)..].Split(", ").ToList() : [];
                    one = (line[..line.IndexOf(' ')], names.Length == 0 ? [] : [.. names.Split(", ")], [], 0, written);
                }
            }
            End();
            return new(world, plan, parts);
        }
    }

    /// <summary>
    /// One value that a record keeps of a call: a parameter that is not a pointer, or what the function reads through a reference parameter, at
    /// <paramref name="Through"/> bytes past it. An item whose type is a pointer is not kept; it says where a view's buffer goes when a call is run again.
    /// </summary>
    public sealed record Item(string Name, int Param, int? Through, PType Type) {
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
            if (p.Name.EndsWith("'0", StringComparison.Ordinal) && i + 1 < ps.Count && ps[i + 1].Name == p.Name[..^1] + "1") continue;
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
    }

    /// <summary>Names and values of what a record keeps of a call (<see cref="Shape"/>); reading through a reference needs the memory the call sees.</summary>
    public static (string[] Names, Func<BigInteger[][], Func<PType, ulong, BigInteger[]>, string> Values) Reducer(Module m, Function f) {
        var kept = Shape(m, f).Where(i => i.Kept).ToList();
        static string Lanes(BigInteger[] v) => v.Length == 1 ? v[0].ToString(CultureInfo.InvariantCulture) : $"({string.Join(" ", v.Select(x => x.ToString(CultureInfo.InvariantCulture)))})";
        return ([.. kept.Select(i => i.Name)], (args, peek) => string.Join(", ", kept.Select(i => Lanes(i.Through is { } at ? peek(i.Type, (ulong)(args[i.Param][0] + at)) : args[i.Param]))));
    }

    /// <summary>The recording build being made, if one is: set only by a recording run around its compile of the node.</summary>
    public static Recording? Recorded { get; set; }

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
        /// <summary>Bytes of the ring: the counts, then the slots.</summary>
        public const int Bytes = Counts + Slots * Slot;
        const string Taking = "record'slot";
        const string Helper = """
            raw module Ring

            export fn slot(at: u64 in 0..=0x7FFFFFFFFFFF, id: u32 in 0..2047) -> ptr {
              add(u64, ptr(at + 8 + u64(id) * 8), 1)
              let n = add(u64, ptr(at), 1)
              let s = ptr(at + 16384 + (n & 131071) * 128)
              store(u32, s, id)
              return s
            }
            """;
        readonly Function slot;
        readonly List<Noting> noted = [];

        /// <summary>A noted function: its name as recorded, and where each kept item of a call lies in its slot.</summary>
        public sealed record Noting(string Name, IReadOnlyList<(Item Item, int Offset)> Slots) {
            public string[] Names => [.. Slots.Select(s => s.Item.Name)];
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
                var name = Named(pir.Name, f.Name);
                int id;
                lock (noted) {
                    // One function seen from two images has one shape; a second shape, if ever, is noted as another function of the same name.
                    id = noted.FindIndex(n => n.Name == name && n.Names.SequenceEqual(laid.Select(l => l.Item.Name)));
                    if (id < 0) {
                        id = noted.Count;
                        noted.Add(new(name, laid));
                    }
                }
                Require.That(id < Most, "REC02", $"A recording build notes at most {Most} functions");
                any = true;
                var (at, number, into) = (new Value("record'at", new PType(Kind.U64)), new Value("record'id", new PType(Kind.U32)), new Value("record'into", new PType(Kind.Ptr)));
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
                return f with { Body = f.Body with { Body = note.Concat(f.Body.Body).ToArray() } };
            }).ToArray();
            return any ? pir with { Functions = functions.Append(slot).ToArray() } : pir;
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
    public static Dictionary<string, (IReadOnlyList<string> Names, List<(string Values, ulong Count)> Tuples, ulong Calls, ulong Ticks, IReadOnlyList<string> Written)> Pooled(string home) {
        var pooled = new Dictionary<string, (IReadOnlyList<string> Names, Dictionary<string, ulong> Tuples, ulong Calls, ulong Ticks, IReadOnlyList<string> Written)>(StringComparer.Ordinal);
        var folder = Path.Combine(home, Folder);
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
                }
            }
        }
        return pooled.ToDictionary(p => p.Key, p => (p.Value.Names, p.Value.Tuples.Select(t => (t.Key, t.Value)).ToList(), p.Value.Calls, p.Value.Ticks, p.Value.Written), StringComparer.Ordinal);
    }

    /// <summary>Counts calls by function and argument tuple, as a run makes them.</summary>
    public sealed class Tally {
        readonly Dictionary<string, (string[] Names, Dictionary<string, ulong> Tuples)> calls = new(StringComparer.Ordinal);

        public void Add(string function, string[] names, string values) {
            if (!calls.TryGetValue(function, out var one)) calls[function] = one = (names, new(StringComparer.Ordinal));
            one.Tuples[values] = one.Tuples.GetValueOrDefault(values) + 1;
        }

        public Part Part(string how, ulong ticks, IReadOnlyDictionary<string, IReadOnlyList<string>>? written = null) => new(how, ticks, [.. calls.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => {
            var ordered = c.Value.Tuples.OrderByDescending(t => t.Value).ThenBy(t => t.Key, StringComparer.Ordinal).ToList();
            var kept = ordered.Take(Kept).Select(t => (t.Key, t.Value)).ToList();
            var other = ordered.Skip(Kept).Aggregate(0UL, (s, t) => s + t.Value);
            return new Calls(c.Key, kept.Aggregate(0UL, (s, t) => s + t.Value) + other, c.Value.Names, kept, other) { Written = written?.GetValueOrDefault(c.Key) ?? [] };
        })]);
    }

    /// <summary>
    /// Runs a composed world's own <c>begin</c> and <c>tick</c> in the interpreter from genesis, as the node would: the whole arena in one memory, and each
    /// block's environment wired as <c>Plans.wire</c> does, its tick counted from 1. Counts every call of a standard function.
    /// </summary>
    public static Part Ticked(IReadOnlyDictionary<string, ModuleProduct> modules, WorldProduct world, ulong ticks) {
        const int Base = 4096;
        var plan = world.Plan;
        var arena = Arena.Genesis(plan, d => world.Layouts[d], Digest.Of(Encoding.UTF8.GetBytes(world.World)));
        var code = plan.Blocks.Where(b => b.Tick != Block.None).ToList();
        var envs = (arena.Length + 7) / 8 * 8;
        var memory = new byte[envs + code.Sum(b => 24 + 8 * (b.Reads.Count + b.Writes.Count))];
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
            var linked = Bodies.Linked(m.Pir!, roots, n => modules.GetValueOrDefault(n)?.Pir);
            var callees = linked.Functions.ToDictionary(f => f.Name, f => Reducer(linked, f), StringComparer.Ordinal);
            foreach (var (name, names) in Written([linked], n => linked.Functions.FirstOrDefault(f => f.Name == n) is { } f ? (linked, f) : null)) written.TryAdd(name, names);
            Interpreter? run = null;
            run = new Interpreter(linked, memory) {
                MemoryBase = Base,
                Calling = (to, args) => {
                    if (to.IndexOf('.') is > 0 and var dot && standard.Contains(to[..dot]) && callees.TryGetValue(to, out var r)) tally.Add(to, r.Names, r.Values(args, run!.Peek));
                },
            };
            BinaryPrimitives.WriteUInt32LittleEndian(memory.AsSpan(at + 16), (uint)b.Reads.Count);
            BinaryPrimitives.WriteUInt32LittleEndian(memory.AsSpan(at + 20), (uint)b.Writes.Count);
            var list = at + 24;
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
