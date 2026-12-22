using System.Collections.Concurrent;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>What the compiler knows of one function at one target when it has made its machine code, and what a tick spends in it.</summary>
/// <remarks>
/// A function that stands in the image of its own module is told as it stands there. One that every caller has the body of, and a version that a caller made for its types, are told as
/// they would stand alone.
/// </remarks>
public sealed record FunctionFacts(string File, string Name) {
    /// <summary>Something in the code that has a place in the sources: a check, a dear instruction.</summary>
    public readonly record struct Spot(string What, string File, int Line);

    /// <summary>The line of the declaration, or 0 for what has none.</summary>
    public int Line { get; init; }
    /// <summary>The digest of the function after the passes, without its own name.</summary>
    public Digest Code { get; init; }
    public bool Exported { get; init; }
    /// <summary>In how many images it stands as a function. In the others every caller has its body.</summary>
    public int Stands { get; init; }
    /// <summary>The PIR operations after the passes, without constants, proofs and what ends a region.</summary>
    public int Operations { get; init; }
    public int Bytes { get; init; }
    public int Instructions { get; init; }
    /// <summary>The registers that hold values, and the most bytes of stack with those of the functions that it calls in its image.</summary>
    public int Registers { get; init; }
    public ulong Stack { get; init; }
    /// <summary>Instructions that write and that read a slot on the stack where a value lies for want of a register.</summary>
    public int Spills { get; init; }
    public int Reloads { get; init; }
    public int Calls { get; init; }
    /// <summary>The bytes of the widest vector, or 0.</summary>
    public int Vector { get; init; }
    public int Branches { get; init; }
    public int Loops { get; init; }
    /// <summary>Picoseconds of a call. <see cref="Assumed"/> says that a loop has no number of turns that anybody knows, and that <see cref="Cost.Few"/> are taken.</summary>
    public ulong Usual { get; init; }
    public ulong Longest { get; init; }
    public bool Assumed { get; init; }
    /// <summary>The branches that ask whether something fits, is there or goes on, which the passes could not prove.</summary>
    public IReadOnlyList<Spot> Checks { get; init; } = [];
    public IReadOnlyList<Spot> Dear { get; init; } = [];
    /// <summary>Calls in a tick and the picoseconds that they take with what they call, by the branches and turns that were counted.</summary>
    public double Runs { get; init; }
    public double Spent { get; init; }
    /// <summary>The same in the job of the compiler that <see cref="Often.Reading"/> plays.</summary>
    public double JobRuns { get; init; }
    public double JobSpent { get; init; }

    public bool Leaf => Calls == 0;
    public string Module => Name[..Name.IndexOf('.')];
    /// <summary>The usual picoseconds of a call: as it was counted, or by the price model alone where nothing ran it.</summary>
    public double Each => Runs > 0 ? Spent / Runs : JobRuns > 0 ? JobSpent / JobRuns : Usual;

    internal void To(ByteWriter w, Func<string, int> text) {
        void Spots(IReadOnlyList<Spot> all) => w.Each(all, (w, s) => w.I32(text(s.What)).I32(text(s.File)).I32(s.Line));
        w.I32(text(File)).I32(text(Name)).I32(Line).D(Code).U8(Exported ? 1 : 0).I32(Stands).I32(Operations).I32(Bytes).I32(Instructions).I32(Registers).U64(Stack).I32(Spills).I32(Reloads).I32(Calls).I32(Vector)
            .I32(Branches).I32(Loops).U64(Usual).U64(Longest).U8(Assumed ? 1 : 0);
        Spots(Checks);
        Spots(Dear);
        foreach (var n in new[] { Runs, Spent, JobRuns, JobSpent }) w.U64(BitConverter.DoubleToUInt64Bits(n));
    }

    internal static FunctionFacts From(ref ByteReader r, string[] texts) {
        Spot[] Spots(ref ByteReader r) => r.Each((ref ByteReader r) => new Spot(texts[r.I32("what")], texts[r.I32("file")], r.I32("line")));
        static double Double(ref ByteReader r) => BitConverter.UInt64BitsToDouble(r.U64("number"));
        return new(texts[r.I32("file")], texts[r.I32("name")]) {
            Line = r.I32("line"), Code = r.D("code"), Exported = r.U8("exported") != 0, Stands = r.I32("images"), Operations = r.I32("operations"), Bytes = r.I32("bytes"), Instructions = r.I32("instructions"),
            Registers = r.I32("registers"), Stack = r.U64("stack"), Spills = r.I32("spills"), Reloads = r.I32("reloads"), Calls = r.I32("calls"), Vector = r.I32("vector"), Branches = r.I32("branches"), Loops = r.I32("loops"),
            Usual = r.U64("usual"), Longest = r.U64("longest"), Assumed = r.U8("assumed") != 0, Checks = Spots(ref r), Dear = Spots(ref r),
            Runs = Double(ref r), Spent = Double(ref r), JobRuns = Double(ref r), JobSpent = Double(ref r),
        };
    }
}

/// <summary>
/// A function after the passes as text, and for each of its operations, in the order of <see cref="Rewrite.All"/>, the statement that wrote it and the bytes of code that it became:
/// the way from an operation to its line and to its instructions.
/// </summary>
/// <param name="Fact">The function that it is of, by its number in <see cref="Facts.All"/>.</param>
public sealed record FunctionText(int Fact, string Text, FunctionText.Op[] Ops) {
    /// <param name="File">The file of the statement, by its number in <see cref="Facts.Files"/>, or -1 where the compiler wrote the operation.</param>
    /// <param name="At">Where the statement begins in it.</param>
    /// <param name="From">The first of its bytes in the code and <paramref name="To"/> the one after the last. Both are 0 for one that has none of its own.</param>
    /// <param name="Runs">How often it runs in a tick.</param>
    public readonly record struct Op(int File, int At, int From, int To, float Runs);
}

/// <summary>The facts of the functions of one or more programs. Those of a program are kept in the build cache by its text, so that asking again costs nothing for what has not changed.</summary>
public sealed class Facts {
    public List<FunctionFacts> All { get; } = [];
    public List<FunctionText> Bodies { get; } = [];
    public List<string> Files { get; } = [];
    /// <summary>The worlds that played, and those that cannot play alone, each with the reason.</summary>
    public List<string> Worlds { get; } = [];
    public List<string> Silent { get; } = [];

    // ---- what is kept of a program

    byte[] Encode() {
        var (texts, places) = (new List<string>(), new Dictionary<string, int>(StringComparer.Ordinal));
        int Text(string s) {
            if (places.TryGetValue(s, out var at)) return at;
            texts.Add(s);
            return places[s] = texts.Count - 1;
        }
        var body = new ByteWriter().Each(All, (w, f) => f.To(w, Text));
        return new ByteWriter().Each(texts, static (w, t) => w.Text(t)).Bytes(body.ToArray()).Each(Files, static (w, f) => w.Text(f)).Each(Worlds, static (w, x) => w.Text(x)).Each(Silent, static (w, x) => w.Text(x)).ToArray();
    }

    static Facts Decode(byte[] bytes) {
        var r = Records.Reader(bytes);
        var of = new Facts();
        var texts = r.Each(static (ref ByteReader r) => r.Text());
        of.All.AddRange(r.Each((ref ByteReader r) => FunctionFacts.From(ref r, texts)));
        of.Files.AddRange(r.Each(static (ref ByteReader r) => r.Text()));
        of.Worlds.AddRange(r.Each(static (ref ByteReader r) => r.Text()));
        of.Silent.AddRange(r.Each(static (ref ByteReader r) => r.Text()));
        return of;
    }

    byte[] EncodeBodies() => new ByteWriter().Each(Bodies, static (w, b) => w.I32(b.Fact).Text(b.Text).Each(b.Ops, static (w, o) => w.I32(o.File).I32(o.At).I32(o.From).I32(o.To).F32(o.Runs))).ToArray();
    static FunctionText[] DecodeBodies(byte[] bytes) {
        var r = Records.Reader(bytes);
        return r.Each(static (ref ByteReader r) => new FunctionText(r.I32("fact"), r.Text(), r.Each(static (ref ByteReader r) => new FunctionText.Op(r.I32("file"), r.I32("at"), r.I32("from"), r.I32("to"), r.F32("runs")))));
    }

    // ---- the facts of several programs together

    /// <summary>The facts of <paramref name="programs"/>, from the build cache where it has them.</summary>
    /// <param name="upper">Whether they are of the code for the upper target, and not of that for the baseline target.</param>
    /// <param name="bodies">Whether <see cref="Bodies"/> is wanted too.</param>
    /// <param name="wrong">The mistakes of the first program that has any.</param>
    internal static Facts? Of(IReadOnlyList<ReferencePages.Program> programs, Shelf shelf, bool upper, bool bodies, out IReadOnlyList<Diagnostic> wrong) {
        var home = Programs.Home();
        var records = home is not null && Directory.Exists(CallRecords.FolderOf(home)) ? Directory.GetFiles(CallRecords.FolderOf(home), "*.txt").Order(StringComparer.Ordinal).Select(System.IO.File.ReadAllText).ToList() : [];
        var digests = programs.SelectMany(p => p.Sources).Distinct().AsParallel().ToDictionary(s => s, s => Digest.Of(System.Runtime.InteropServices.MemoryMarshal.AsBytes(s.Text.AsSpan())));
        string[] worlds = [.. programs.SelectMany(p => p.Worlds).Distinct().Order(StringComparer.Ordinal)];
        var all = new Facts();
        var places = new Dictionary<(string File, string Name), int>();
        Session? session = null;
        wrong = [];
        foreach (var program in programs) {
            var text = new ByteWriter().U8(upper ? 1 : 0);
            foreach (var s in program.Sources.OrderBy(s => s.Path, StringComparer.Ordinal)) text.Text(s.Path).D(digests[s]);
            if (program.Library) {
                foreach (var t in records.Concat(worlds)) text.Text(t);
            }
            var key = Digest.Of(text.ToArray());
            Facts one;
            if (shelf.Take("facts", key) is { } kept && (!bodies || shelf.Take("bodies", key) is not null)) {
                one = Decode(kept);
                if (bodies) one.Bodies.AddRange(DecodeBodies(shelf.Take("bodies", key)!));
            } else {
                Emitter.Keeps.Value = true;
                try {
                    var made = (session ??= new Session()).Compile(program.Sources, true);
                    if (made.All.Count > 0) {
                        wrong = made.All;
                        return null;
                    }
                    one = new Making(program, made, home, worlds, shelf, upper).Run();
                } finally {
                    Emitter.Keeps.Value = false;
                }
                shelf.Keep("facts", key, one.Encode);
                shelf.Keep("bodies", key, one.EncodeBodies);
                shelf.Write();
            }
            all.Add(one, places);
        }
        return all;
    }

    /// <summary>Adds the facts of another program. A function of the library that a world runs is one with that of the library.</summary>
    void Add(Facts of, Dictionary<(string, string), int> places) {
        foreach (var f in of.Files.Except(Files).ToList()) Files.Add(f);
        var files = of.Files.Select(f => Files.IndexOf(f)).ToArray();
        var numbers = new int[of.All.Count];
        for (var k = 0; k < numbers.Length; k++) {
            var f = of.All[k];
            if (places.TryGetValue((f.File, f.Name), out var at)) {
                var was = All[at];
                // What stands in the image of its own module says how it is.
                var (told, other) = was.Stands == 0 && f.Stands > 0 ? (f, was) : (was, f);
                All[at] = told with { Stands = was.Stands + f.Stands, Runs = was.Runs + f.Runs, Spent = was.Spent + f.Spent, JobRuns = was.JobRuns + f.JobRuns, JobSpent = was.JobSpent + f.JobSpent };
                numbers[k] = at;
            } else {
                places.Add((f.File, f.Name), numbers[k] = All.Count);
                All.Add(f);
            }
        }
        Bodies.AddRange(of.Bodies.Select(b => b with { Fact = numbers[b.Fact], Ops = [.. b.Ops.Select(o => o.File < 0 ? o : o with { File = files[o.File] })] }));
        Worlds.AddRange(of.Worlds);
        Silent.AddRange(of.Silent);
    }

    // ---- making them

    /// <summary>Makes the facts of one program that was compiled with <see cref="Emitter.Keeps"/>.</summary>
    sealed class Making(ReferencePages.Program program, Compiled made, string? home, IReadOnlyList<string> worlds, Shelf shelf, bool upper) {
        readonly Tier tier = upper ? Tier.Upper : Tier.Low;
        readonly Core core = upper ? Zen4.Core : Zen2.Core;
        readonly ConcurrentDictionary<string, (FunctionFacts Fact, FunctionText? Body)> all = new();
        readonly List<string> files = [];

        public Facts Run() {
            var facts = new Facts();
            // The libraries of a world and of the node are told with the library. A world's module is told with the numbers that the world gives it.
            var given = made.Worlds.SelectMany(w => w.Made.Values).DistinctBy(m => m.Name).ToDictionary(m => m.Name, StringComparer.Ordinal);
            var own = made.Modules.Values.Where(m => m.Source is { } s && (program.Library || !s.Standard) && m.Symbol is not null).Select(m => given.GetValueOrDefault(m.Name) ?? m).ToList();
            files.AddRange(made.Modules.Values.Select(m => m.Source?.Path ?? "").Distinct());
            Parallel.ForEach(own.SelectMany(m => Versions(m)), v => Tell(v.Of, v.Name, v.Code, v.Stands));

            var often = Played();
            facts.Worlds.AddRange(often.Worlds);
            facts.Silent.AddRange(often.Silent);
            // What ran, with the shares and turns that were counted: the time of a call, and the code of what stands nowhere.
            var ran = new HashSet<string>(StringComparer.Ordinal);
            var asked = new List<(ModuleProduct Of, Module Code, string Name, Often.Version Did)>();
            foreach (var (of, code) in Codes(often)) {
                var counted = code with { Functions = code.Functions.Select(f => often.Versions.GetValueOrDefault(Full(of, f.Name)) is { } did ? did.On(f) : f with { Body = Usuals.Mapped(f.Body, i => i is Loop l ? l with { Usual = 0 } : i) }).ToArray() };
                asked.AddRange(code.Functions.Where(f => often.Versions.ContainsKey(Full(of, f.Name)) && ran.Add(Full(of, f.Name))).Select(f => (of, counted, f.Name, often.Versions[Full(of, f.Name)])));
            }
            Parallel.ForEach(asked, a => {
                var name = Full(a.Of, a.Name);
                if (a.Code.Functions.First(f => f.Name == a.Name) is { Stage: not Stage.None } or { Effect: Effect.Gpu }) return;
                var alone = Alone(a.Code, a.Name);
                Tell(a.Of, a.Name, alone, false);
                var each = Timed(alone, a.Name, false);
                all.AddOrUpdate(name, _ => throw new InvalidOperationException(name), (_, was) => (often.Reads ? was.Fact with { JobRuns = a.Did.Calls, JobSpent = a.Did.Calls * each } : was.Fact with { Runs = a.Did.Calls, Spent = a.Did.Calls * each },
                    BodyOf(a.Of, alone.Function(a.Name).Work!, a.Did.Calls)));
            });
            foreach (var (fact, body) in all.Values.OrderBy(f => f.Fact.File, StringComparer.Ordinal).ThenBy(f => f.Fact.Name, StringComparer.Ordinal)) {
                if (body is not null) facts.Bodies.Add(body with { Fact = facts.All.Count });
                facts.All.Add(fact);
            }
            facts.Files.AddRange(files);
            shelf.Keep("times", TimesOf(program, upper), () => new ByteWriter().Each(times, static (w, t) => w.D(t.Key).U64(t.Value)).ToArray());
            return facts;
        }

        static string Full(ModuleProduct of, string name) => name.Contains('.') ? name : $"{of.Name}.{name}";

        /// <summary>The functions of a module that have code: those that stand in its image, and each version of a generic one for the types that it names.</summary>
        IEnumerable<(ModuleProduct Of, string Name, MachineCode Code, bool Stands)> Versions(ModuleProduct m) {
            if (m.Machines is not { } both) yield break;
            var code = upper ? both.Upper : both.Low;
            foreach (var f in code.Functions.Where(f => f.Work is not null)) yield return (m, f.Name, code, true);
            foreach (var name in m.Interface.Generics.SelectMany(g => g.Versions).Select(v => v.As.Name).Where(n => m.Pir!.Functions.FirstOrDefault(f => f.Name == n) is { Stage: Stage.None } f && f.Effect != Effect.Gpu)) {
                yield return (m, name, Alone(Compiler.Bodies.Linked(m.Pir!, [name], n => made.Modules.GetValueOrDefault(n)?.Pir), name), false);
            }
        }

        /// <summary>One function of <paramref name="linked"/> as it would stand alone, with the bodies of what it calls.</summary>
        MachineCode Alone(Module linked, string name) => Linker.Compile(Inliner.Run(WorkedOut.In(Compiler.Bodies.Ordered(linked, [name])), [name]), [name], false, tier: tier);

        /// <summary>
        /// Picoseconds of a call of one function of <paramref name="code"/>, as they are kept for what it comes to. Code of more bytes than <see cref="Short"/> or more loops than <see cref="Turning"/>
        /// hardly depends on the slot where it begins, and has too many ways to walk the seldom ones and to watch each loop for long.
        /// </summary>
        ulong Timed(MachineCode code, string name, bool longest) {
            var reached = Reached(code, name);
            var whole = reached.Sum(r => r.Function.Size) <= Short && reached.Sum(r => r.Function.Loops.Count) <= Turning;
            var key = new ByteWriter().U8(whole ? 1 : 0).U8(longest ? 1 : 0).Text(name);
            foreach (var one in reached.Select(r => LooksOf(r.Function)).Order()) key.D(one);
            return times.GetOrAdd(Digest.Of(key.ToArray()), key => kept.TryGetValue(key, out var had) ? had : CostOf(code, whole).Time(name, longest));
        }
        const int Short = 4096, Turning = 6;
        /// <summary>The times that this program took, by the digest of all that they depend on, and those of the last time.</summary>
        readonly ConcurrentDictionary<Digest, ulong> times = new();
        readonly Dictionary<Digest, ulong> kept = shelf.Take("times", TimesOf(program, upper)) is { } bytes ? Read(bytes) : [];
        static Digest TimesOf(ReferencePages.Program program, bool upper) => Digest.Of(new ByteWriter().U8(upper ? 1 : 0).Each(program.Sources, static (w, s) => w.Text(s.Path)).ToArray());
        static Dictionary<Digest, ulong> Read(byte[] bytes) {
            var r = Records.Reader(bytes);
            return r.Each(static (ref ByteReader r) => (r.D("key"), r.U64("time"))).ToDictionary();
        }

        /// <summary>One estimate serves all functions of the same code, so that what they call is timed once.</summary>
        Cost CostOf(MachineCode code, bool whole) => costs.GetOrAdd((code, whole), _ => new(code, core) {
            Elements = Cost.Few, Others = e => Image(e.Library) is { } c ? CostOf(c, whole) : null, Slots = whole ? int.MaxValue : 1, Seldom = whole ? 1.0 / 64 : 1.0 / 8, Watched = whole ? 32 : 8,
        });
        readonly ConcurrentDictionary<(MachineCode Code, bool Whole), Cost> costs = new();
        MachineCode? Image(string module) => made.Modules.GetValueOrDefault(module) is { } m ? upper ? m.Machines?.Upper : m.Machine : null;

        /// <summary>The digest of a function with what is known of its branches and loops.</summary>
        Digest LooksOf(PlacedFunction f) => looks.GetOrAdd(f, static f => Digest.Of(new ByteWriter().Text(f.Name).Text(f.Work is { } work ? Printed(work.Of) : "").U64(f.Cycle.Calls).Each(f.Loops, static (w, l) => w.I32(l.At).U64(l.Turns))
            .Each(f.Hints.Taken ?? [], static (w, t) => w.I32(t.At).U64(BitConverter.DoubleToUInt64Bits(t.Share))).Each(f.Hints.Turns ?? [], static (w, t) => w.I32(t.At).U64(BitConverter.DoubleToUInt64Bits(t.Turns))).ToArray()));
        readonly ConcurrentDictionary<PlacedFunction, Digest> looks = new(ReferenceEqualityComparer.Instance);

        /// <summary>The functions that <paramref name="name"/> can come to in the code of the program, itself among them.</summary>
        HashSet<(MachineCode Code, PlacedFunction Function)> Reached(MachineCode code, string name) {
            var all = new HashSet<(MachineCode, PlacedFunction)>();
            void Visit(MachineCode code, PlacedFunction? f) {
                if (f is null || !all.Add((code, f))) return;
                var (inside, beyond) = calls.GetOrAdd((code, f), _ => ([.. Instruction.All(code.Text, f.Offset, f.Offset + f.Size).Where(i => i.IsCall && i.Opcode == 0xE8).Select(i => i.Target).Distinct()],
                    [.. code.Fixups.Where(x => x.At >= f.Offset && x.At < f.Offset + f.Size && x.Target.Kind == SymbolKind.Import).Select(x => code.Imports.FirstOrDefault(e => e.Name == x.Target.Name)).OfType<External>().Where(e => e.Convention == Convention.Puck).Distinct()]));
                foreach (var to in inside) Visit(code, code.Functions.FirstOrDefault(g => g.Offset == to));
                foreach (var e in beyond) if (Image(e.Library) is { } c) Visit(c, c.Functions.FirstOrDefault(g => g.Name == e.Symbol));
            }
            Visit(code, code.Function(name));
            return all;
        }
        readonly ConcurrentDictionary<(MachineCode, PlacedFunction), (int[] Inside, External[] Beyond)> calls = new();

        /// <summary>Whether nothing says how often a loop turns in one of <paramref name="reached"/>.</summary>
        static bool Unknown(IEnumerable<(MachineCode Code, PlacedFunction Function)> reached) => reached.Any(r => r.Function.Loops.Any(l => l.Turns >= uint.MaxValue / 4096));

        /// <summary>The module that <paramref name="name"/>, seen from <paramref name="of"/>, is written in.</summary>
        ModuleProduct? HomeOf(ModuleProduct of, string name) => name.IndexOf('.') is >= 0 and var dot ? made.Modules.GetValueOrDefault(name[..dot]) : of;

        void Tell(ModuleProduct of, string name, MachineCode code, bool stands) {
            if (all.ContainsKey(Full(of, name)) && !stands) return;
            all.AddOrUpdate(Full(of, name), _ => (FactOf(of, name, code, stands), stands ? BodyOf(of, code.Function(name).Work!, 0) : null), (_, was) => (was.Fact with { Stands = was.Fact.Stands + 1 }, was.Body));
        }

        FunctionFacts FactOf(ModuleProduct of, string name, MachineCode code, bool stands) {
            var placed = code.Function(name);
            var (work, steps) = (placed.Work!, Instruction.All(code.Text, placed.Offset, placed.Offset + placed.Size));
            var there = HomeOf(of, name);
            var declared = there?.Symbol?.Syntax.Nodes.FirstOrDefault(n => n.Kind == SyntaxKind.Function && n.Declared is { } d && n.TextOf(d) == Reach.Written(name[(name.IndexOf('.') + 1)..]));
            bool Slot(Instruction i) => i.Memory && i.Base == (int)Gpr.Rbp && -i.Disp > work.Slots.From && -i.Disp <= work.Slots.To;
            FunctionFacts.Spot At(int from, string what) {
                var by = work.Ways.LastOrDefault(w => w.From <= from - placed.Offset && from - placed.Offset < w.To).By;
                return Place(of, name, by?.Mark ?? default, what);
            }
            var slots = steps.Where(Slot).ToList();
            return new(there?.Source?.Path ?? "", Full(of, name)) {
                Line = declared is { Tree: not null } d ? d.Tree.Source.Position(d.Span.Start).Line : 0,
                Code = Digest.Of(System.Text.Encoding.UTF8.GetBytes(Printed(work.Of))),
                Exported = declared is { Tree: not null, Exported: true } || name is "tick" or "begin", Stands = stands ? 1 : 0,
                Operations = Rewrite.All(work.Of.Body).Count(i => i is not (Const or Prove) && !i.IsTerminator), Bytes = placed.Size, Instructions = steps.Count, Registers = work.Registers, Stack = placed.Stack,
                Spills = slots.Count(Writes), Reloads = slots.Count(i => !Writes(i)), Calls = steps.Count(i => i.IsCall), Vector = steps.Where(i => i.Size >= 16).Select(i => i.Size).DefaultIfEmpty().Max(),
                Branches = steps.Count(i => i.IsConditional), Loops = placed.Loops.Count, Usual = Timed(code, name, false), Longest = Timed(code, name, true), Assumed = Unknown(Reached(code, name)),
                Checks = [.. Rewrite.All(work.Of.Body).Select(i => (By: i, What: CheckOf(of, name, i))).Where(c => c.What is not null).Select(c => Place(of, name, c.By.Mark, c.What!))],
                Dear = [.. steps.Where(i => core.Of(i).Latency >= Long).Select(i => At(i.At, Listing.Text(i, code.Text, placed.Offset).Split(' ')[0]))],
            };
        }
        /// <summary>The cycles from which on an instruction is a dear one: a division, a root, a <c>pdep</c> of Zen 2.</summary>
        const int Long = 10;

        static string Printed(Function f) => Printer.Print(new Module("", Seq<PushBlock>.Empty, new[] { f with { Name = "f" } }));

        /// <summary>Whether an instruction with a memory operand writes it.</summary>
        static bool Writes(Instruction i) => (i.Map, i.Opcode) switch {
            (0, < 0x40) => (i.Opcode & 2) == 0 && i.Opcode >> 3 != 7, (0, 0x80 or 0x81 or 0x83) => i.Extension != 7, (0, 0x86 or 0x87 or 0x88 or 0x89 or 0xC1 or 0xC7 or 0xD3) => true, (0, 0xF7) => i.Extension is 2 or 3,
            (0, 0xFF) => i.Extension < 2, (1, 0x11 or 0x13 or 0x17 or 0x29 or 0x7F or 0xD6 or 0xE7) => true, (1, 0x7E) => i.Prefix == 0x66, (3, 0x14 or 0x16 or 0x17 or 0x19 or 0x39) => true, _ => false,
        };

        FunctionFacts.Spot Place(ModuleProduct of, string name, Mark mark, string what) =>
            HomeOf(of, mark.In ?? name)?.Source is { } source && (mark.In is null ? mark.At : mark.Of) is > 0 and var at && at < source.Text.Length ? new(what, source.Path, source.Position(at).Line) : new(what, "", 0);

        /// <summary>What an operation checks, or null: an author's `else`, or a question that the compiler added.</summary>
        string? CheckOf(ModuleProduct of, string name, Instr i) {
            if (i is Pir.Fault) return "stops";
            if (i is not If x) return null;
            if (HomeOf(of, i.Mark.In ?? name)?.Symbol?.Syntax is not { } syntax || (i.Mark.In is null ? i.Mark.At : i.Mark.Of) is not (> 0 and var at)) return x.Answers == Answers.Mostly ? "added" : null;
            var s = syntax;
            while (s.Span.Start != at || s.Kind is not (SyntaxKind.Let or SyntaxKind.Var or SyntaxKind.Assign or SyntaxKind.Return or SyntaxKind.Call or SyntaxKind.If or SyntaxKind.While or SyntaxKind.For or SyntaxKind.Match)) {
                if (s.Nodes.FirstOrDefault(n => n.Span.Start <= at && at < n.Span.End) is not { Tree: not null } inner) return x.Answers == Answers.Mostly ? "added" : null;
                s = inner;
            }
            // The body of a statement has statements of its own.
            var parts = s.Nodes.Where(n => n.Kind != SyntaxKind.Block).SelectMany(Reach.Within).ToList();
            var asks = s.Has("else") && s.Kind is not (SyntaxKind.If or SyntaxKind.Match) || s.Kind == SyntaxKind.If && s.Has("let") || parts.Any(p => p.Kind == SyntaxKind.Instead);
            if (!asks) return x.Answers == Answers.Mostly ? "added" : null;
            return parts.Any(p => p.Kind is SyntaxKind.Element or SyntaxKind.Part) ? "bounds" : parts.Any(p => p.Kind == SyntaxKind.Invoke) ? "none" : "range";
        }

        FunctionText BodyOf(ModuleProduct of, Work work, double calls) {
            var (runs, ways) = (new Dictionary<Instr, double>(ReferenceEqualityComparer.Instance), new Dictionary<Instr, (int From, int To)>(ReferenceEqualityComparer.Instance));
            if (calls > 0) UsedPieces.Walk(work.Of.Body, calls, (i, often, _) => runs[i] = often);
            foreach (var (by, from, to) in work.Ways) ways.TryAdd(by, (from, to));
            return new(0, Printed(work.Of), [.. Rewrite.All(work.Of.Body).Select(i => {
                var source = HomeOf(of, i.Mark.In ?? work.Of.Name)?.Source;
                var (from, to) = ways.GetValueOrDefault(i);
                return (i.Mark.In is null ? i.Mark.At : i.Mark.Of) is > 0 and var at && source is not null ? new FunctionText.Op(files.IndexOf(source.Path), at, from, to, (float)runs.GetValueOrDefault(i)) : new(-1, 0, from, to, (float)runs.GetValueOrDefault(i));
            })]);
        }

        // ---- what ran

        /// <summary>What was counted of this program: the ticks of its worlds, the job of the compiler, or what the node called of the library.</summary>
        Often Played() {
            if (program.Library) {
                var often = new Often();
                often.Worlds.AddRange(worlds);
                if (home is not null) often.Recorded(home, n => made.Modules.GetValueOrDefault(n)?.Symbol);
                often.Worlds.Clear();
                return often;
            }
            if (made.Modules.ContainsKey("Front")) {
                return Often.Reading([.. program.Sources.Where(s => !s.Standard)], program.Standard, n => made.Modules.TryGetValue(n, out var m) ? (m.Pir!, m.Source!.Path) : null, shelf, false) ?? new();
            }
            return program.Worlds.Count > 0 ? Often.Of([program.Sources], shelf, false)! : new();
        }

        /// <summary>The code that ran, as it was linked for that.</summary>
        IEnumerable<(ModuleProduct Of, Module Code)> Codes(Often often) {
            Module Linked(ModuleProduct m, IReadOnlyList<string> roots) => Compiler.Bodies.Linked(m.Pir!, roots, n => made.Modules.GetValueOrDefault(n)?.Pir);
            if (often.Versions.Count == 0) return [];
            if (often.Reads) return [(made.Modules["Front"], Linked(made.Modules["Front"], ["read"]))];
            if (program.Library) {
                return [.. often.Versions.Keys.GroupBy(n => n[..n.IndexOf('.')]).Select(g => (made.Modules[g.Key], Linked(made.Modules[g.Key], [.. g.Select(n => n[(n.IndexOf('.') + 1)..])])))];
            }
            var codes = new List<(ModuleProduct, Module)>();
            foreach (var w in made.Worlds) {
                CallRecords.Play(made.Modules, w, default, 0, (b, m, roots, memory) => {
                    var code = Linked(m, roots);
                    codes.Add((made.Modules.GetValueOrDefault(m.Name) ?? m, code));
                    return new Interpreter(code, memory);
                });
            }
            return codes;
        }
    }
}
