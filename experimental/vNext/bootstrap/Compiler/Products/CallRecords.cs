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
    public sealed record Calls(string Function, ulong Count, IReadOnlyList<string> Names, IReadOnlyList<(string Values, ulong Count)> Tuples, ulong Other);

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
                        s.Append($"{f.Function} {rate} a tick ({string.Join(", ", f.Names)})\n");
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
            (string Name, List<string> Names, List<(string, ulong)> Tuples, ulong Other)? one = null;
            void Close() {
                if (one is { } f) functions!.Add(new(f.Name, (ulong)f.Tuples.Sum(t => (decimal)t.Item2) + f.Other, f.Names, f.Tuples, f.Other));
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
                    var names = line[(open + 2)..^1];
                    one = (line[..line.IndexOf(' ')], names.Length == 0 ? [] : [.. names.Split(", ")], [], 0);
                }
            }
            End();
            return new(world, plan, parts);
        }
    }

    /// <summary>
    /// Names and values of the arguments a call is recorded by, read from the callee's own parameters: a pointer is left out, and a view is kept as its
    /// length (the pointer before a <c>'1</c> length), so that a record says what a block can draw.
    /// </summary>
    public static (string[] Names, Func<BigInteger[][], string> Values) Reducer(Function f) {
        var ps = f.Params;
        var kept = new List<int>();
        var names = new List<string>();
        for (var i = 0; i < ps.Count; i++) {
            if (ps[i].Type.Kind == Kind.Ptr) continue;
            var name = ps[i].Name;
            var stem = name.EndsWith("'1", StringComparison.Ordinal) ? name[..^2] : null;
            kept.Add(i);
            names.Add(stem is not null && i > 0 && ps[i - 1].Type.Kind == Kind.Ptr && ps[i - 1].Name == stem + "'0" ? stem + ".length" : name.Replace('\'', '.'));
        }
        static string Lanes(BigInteger[] v) => v.Length == 1 ? v[0].ToString(CultureInfo.InvariantCulture) : $"({string.Join(" ", v.Select(x => x.ToString(CultureInfo.InvariantCulture)))})";
        return ([.. names], args => string.Join(", ", kept.Select(i => Lanes(args[i]))));
    }

    /// <summary>The recording build being made, if one is: set only by a recording run around its compile of the node.</summary>
    public static Recording? Recorded { get; set; }

    /// <summary>
    /// A build of the node that notes each call of some functions in a ring at a fixed address, reserved by the host before the build. At the top of
    /// each recorded function it calls a helper that takes the next slot of the ring and counts the call, then stores the arguments that are not
    /// pointers into the slot. The helper is spliced into each module that needs it, so no module gains an import or a cell and travels as before.
    /// </summary>
    public sealed class Recording {
        /// <summary>Bytes of the ring: a page of counts (the total, then one word for each recorded function), then 2^17 slots of 64 bytes.</summary>
        public const int Bytes = 4096 + (1 << 17) * 64;
        /// <summary>Slots in the ring. A run that makes more calls keeps the last ones, and the counts keep them all.</summary>
        public const int Slots = 1 << 17;
        const string Slot = "record'slot";
        const string Helper = """
            raw module Ring

            export fn slot(at: u64 in 0..=0x7FFFFFFFFFFF, id: u32 in 0..504) -> ptr {
              add(u64, ptr(at + 8 + u64(id) * 8), 1)
              let n = add(u64, ptr(at), 1)
              let s = ptr(at + 4096 + (n & 131071) * 64)
              store(u32, s, id)
              return s
            }
            """;
        readonly Function slot;

        readonly List<(string Name, Function Function)> noted = [];

        public ulong At { get; }
        /// <summary>The functions to record, as <c>Module.name</c>: each version of a generic is recorded as its own function.</summary>
        public IReadOnlyList<string> Functions { get; }
        /// <summary>The functions noted, as <c>Module.name</c> with a generic's version, each as lowered: a function's number is its place here.</summary>
        public IReadOnlyList<(string Name, Function Function)> Noted { get { lock (noted) return [.. noted]; } }

        public Recording(ulong at, IReadOnlyList<string> functions) {
            (At, Functions) = (at, functions);
            var made = new Session().Compile([new Source("ring.puck", Helper)], false);
            slot = made.Modules["Ring"].Pir!.Functions.First(f => f.Name == "slot") with { Name = Slot };
        }

        /// <summary>The arguments of a recorded function that a slot keeps, in order: those that are not pointers, each at its natural alignment from byte 8.</summary>
        public static IEnumerable<(Value Param, int Offset)> Kept(Function f) {
            var offset = 8;
            foreach (var p in f.Params.Where(p => p.Type.Kind != Kind.Ptr)) {
                var size = p.Type.Kind.Size * p.Type.Lanes;
                var align = Math.Min(size, 8);
                offset = (offset + align - 1) / align * align;
                if (offset + size > 64) yield break;
                yield return (p, offset);
                offset += size;
            }
        }

        /// <summary>A function's name as recorded: <c>Module.name</c>, a generic's version included. Functions linked in from another module carry its name.</summary>
        static string Named(string module, string function) => function.Contains('.') ? function : module + "." + function;

        /// <summary>True if <paramref name="function"/>, seen from <paramref name="module"/>, is one that this build records.</summary>
        public bool Records(string module, string function) => Functions.Contains(Named(module, function).Split('\'')[0]);

        /// <summary>
        /// Gives each recorded function of a module its note: the module as the inliner left it, so that no check or pass sees the note, and the calls
        /// of recorded functions all go through their bodies. The helper is put beside them; other modules are left alone.
        /// </summary>
        public Module Insert(Module pir) {
            var any = false;
            var functions = pir.Functions.Select(f => {
                if (!Records(pir.Name, f.Name)) return f;
                var name = Named(pir.Name, f.Name);
                int id;
                lock (noted) {
                    id = noted.FindIndex(n => n.Name == name);
                    if (id < 0) {
                        id = noted.Count;
                        noted.Add((name, f));
                    }
                }
                Require.That(id < 504, "REC02", "A recording build notes at most 504 functions");
                any = true;
                var (at, number, into) = (new Value("record'at", new PType(Kind.U64)), new Value("record'id", new PType(Kind.U32)), new Value("record'into", new PType(Kind.Ptr)));
                List<Instr> note = [new Const(at, new UInt128[] { At }), new Const(number, new UInt128[] { (UInt128)id }), new Puck.Pir.Call(new[] { into }, Slot, new[] { at, number })];
                note.AddRange(Kept(f).Select(k => (Instr)new Puck.Pir.Store(k.Param, into, k.Offset)));
                return f with { Body = f.Body with { Body = note.Concat(f.Body.Body).ToArray() } };
            }).ToArray();
            return any ? pir with { Functions = functions.Append(slot).ToArray() } : pir;
        }
    }

    /// <summary>Counts calls by function and argument tuple, as a run makes them.</summary>
    public sealed class Tally {
        readonly Dictionary<string, (string[] Names, Dictionary<string, ulong> Tuples)> calls = new(StringComparer.Ordinal);

        public void Add(string function, string[] names, string values) {
            if (!calls.TryGetValue(function, out var one)) calls[function] = one = (names, new(StringComparer.Ordinal));
            one.Tuples[values] = one.Tuples.GetValueOrDefault(values) + 1;
        }

        public Part Part(string how, ulong ticks) => new(how, ticks, [.. calls.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => {
            var ordered = c.Value.Tuples.OrderByDescending(t => t.Value).ThenBy(t => t.Key, StringComparer.Ordinal).ToList();
            var kept = ordered.Take(Kept).Select(t => (t.Key, t.Value)).ToList();
            var other = ordered.Skip(Kept).Aggregate(0UL, (s, t) => s + t.Value);
            return new Calls(c.Key, kept.Aggregate(0UL, (s, t) => s + t.Value) + other, c.Value.Names, kept, other);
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
        var steps = new List<(Interpreter Run, int Self, int Env, bool Begins)>();
        var at = envs;
        foreach (var b in code) {
            var digest = plan.Code[(int)b.Code].Images[0].Image;
            var m = modules.Values.First(m => m.Image == digest);
            var roots = m.Pir!.Functions.Where(f => f.Name is "tick" or "begin").Select(f => f.Name).ToList();
            var linked = Bodies.Linked(m.Pir!, roots, n => modules.GetValueOrDefault(n)?.Pir);
            var callees = linked.Functions.ToDictionary(f => f.Name, f => Reducer(f), StringComparer.Ordinal);
            var run = new Interpreter(linked, memory) {
                MemoryBase = Base,
                Calling = (to, args) => {
                    if (to.IndexOf('.') is > 0 and var dot && standard.Contains(to[..dot]) && callees.TryGetValue(to, out var r)) tally.Add(to, r.Names, r.Values(args));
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
        return tally.Part(ByInterpreter, ticks);
    }
}
