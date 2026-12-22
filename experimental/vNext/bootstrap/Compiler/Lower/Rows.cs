using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary><c>Front.Passes</c>, which says in which order they run.</summary>
[Flags]
public enum Passes : uint { Carry = 1, Thread = 2, Choose = 4, Group = 8, Widen = 16, Tabulate = 32, Tables = 64, Unroll = 128, Pair = 256, Deposit = 512, Number = 1024, Clean = 2048, Told = 4096, Find = 8192, Inline = 16384 }

/// <summary>A function as the rows of <c>Pir</c>, for the passes that <c>src/compiler</c> holds, and what they make of it as a function again.</summary>
public sealed unsafe class Rows {
    [StructLayout(LayoutKind.Sequential)]
    struct Span { public uint At, Count; }

    /// <summary><c>Pir.Step</c>. Here <c>Symbol</c> is the number, from 1, of the <see cref="Instr"/> that holds what no pass reads, and <c>Mark</c> that of the one whose <see cref="Instr.Mark"/> it has.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Stage {
        public byte Op, Mode, Answers, Convention, Traits;
        public Span Results, Operands, Extra;
        public uint Region, Other, Symbol, Member, Shape, Holds, Buffer, Carried, Shared, Mark;
        public long Number;
    }

    /// <summary><c>Pir.Value</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Held { public byte Kind, Lanes; public ushort Open; public Span Name; public uint Step, Region; }

    /// <summary><c>Pir.Region</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Part { public Span Params; public uint First, End, Owner, Parent; }

    /// <summary><c>Pir.Param</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Given { public uint Name, Number, Numbered, Holds, Times, Behind; }

    /// <summary><c>Pir.Function</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Whole {
        public uint Name, Kinds, Push, X, Y, Z, Depth;
        public ulong Calls;
        public Span Params, Gives, Takes, Steps, Values, Regions, Operands, Numbers, Distances, Fillers, Names;
    }

    /// <summary><c>Inliner.Says</c>.</summary>
    [Flags]
    public enum Says : byte { None, Kept = 1, Stays = 2 }

    /// <summary><c>Front.Passing</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Passing {
        public Tree.View Params, Steps, Values, Regions, Operands, Numbers, Distances, Fillers, Names;
        public Tree.View MadeSteps, MadeValues, MadeRegions, MadeOperands, MadeNumbers, MadeNames;
        public nint Worked;
        public ulong Start;
        public Passes Which;
        [MarshalAs(UnmanagedType.I1)] public bool Changed, FindsTables;
        public uint Way;
        public nint Rules;
        public Tree.View Tables, Found, Functions, Says;
    }

    /// <summary>Where the passes of this thread work.</summary>
    [ThreadStatic] static (nint Worked, ulong Start) worked;

    /// <summary>
    /// Runs passes over <paramref name="f"/>, which comes back itself if they change nothing. Says too whether <see cref="Passes.Tabulate"/> finds something to do, which it does only with
    /// <see cref="Passes.Tables"/>. A compiler whose seed is from before the passes leaves the function as it is.
    /// </summary>
    /// <param name="module">What <paramref name="f"/> calls and reads, for <see cref="Passes.Number"/>.</param>
    /// <param name="rules">The rules to go by (<see cref="Front.Rule"/>), or 0 for those of the compiler.</param>
    public static (Function Made, bool FindsTables) Passed(Function f, Passes which, uint way = 0, Module? module = null, nint rules = 0) {
        var (made, finds, _) = Passed(f, which, way, module, rules, false);
        return (made, finds);
    }

    /// <summary>
    /// The places in <paramref name="f"/> of the expression <paramref name="asked"/> (<see cref="Front.Rule"/>): each time the operations it is made of, the outermost last.
    /// </summary>
    public static List<Instr[]> Places(Module module, Function f, nint asked) => Passed(f, Passes.Number | Passes.Find, 0, module, asked, true).Found;

    static (Function Made, bool FindsTables, List<Instr[]> Found) Passed(Function f, Passes which, uint way, Module? module, nint rules, bool finds) {
        if (Front.Passed(null)) return (f, false, []);
        var rows = new Rows(f, module);
        Passing job = new() { Which = which, Way = way, Worked = worked.Worked, Start = worked.Start, Rules = rules != 0 || module is null ? rules : Front.Ruled };
        rows.Pass(ref job);
        var found = new List<Instr[]>();
        if (finds) {
            for (var all = job.Found.Of<uint>(); all.Length != 0; all = all[(1 + (int)all[0])..]) {
                var place = all[1..(1 + (int)all[0])].ToArray();
                found.Add([.. place.Select(k => rows.instructions[(int)k - 1])]);
            }
        }
        return (job.Changed ? rows.Back(f, job) : f, job.FindsTables, found);
    }

    void Pass(ref Passing job) {
        fixed (Span* tables = CollectionsMarshal.AsSpan(Tables))
        fixed (Stage* steps = CollectionsMarshal.AsSpan(Steps))
        fixed (Held* values = CollectionsMarshal.AsSpan(Values))
        fixed (Part* regions = CollectionsMarshal.AsSpan(Regions))
        fixed (uint* operands = CollectionsMarshal.AsSpan(Operands))
        fixed (UInt128* numbers = CollectionsMarshal.AsSpan(Numbers))
        fixed (byte* names = CollectionsMarshal.AsSpan(Names))
        fixed (Passing* at = &job) {
            (job.Steps, job.Values, job.Regions) = (new(steps, Steps.Count), new(values, Values.Count), new(regions, Regions.Count));
            (job.Operands, job.Numbers, job.Names) = (new(operands, Operands.Count), new(numbers, Numbers.Count), new(names, Names.Count));
            job.Tables = new(tables, Tables.Count);
            Front.Passed(at);
        }
        worked = (job.Worked, job.Start);
    }

    /// <summary>
    /// Puts small functions of <paramref name="m"/> into those that call them (<c>Inliner.run</c>). A function that nothing changes comes back itself.
    /// </summary>
    public static Module Inlined(Module m, Func<Function, Says> says) {
        if (Front.Passed(null) || m.Functions.Count == 0) return m;
        var rows = new Rows(m);
        var said = m.Functions.Select(says).ToArray();
        var wholes = rows.wholes.ToArray();
        Passing job = new() { Which = Passes.Inline, Worked = worked.Worked, Start = worked.Start };
        fixed (Whole* functions = wholes)
        fixed (Says* each = said)
        fixed (Given* givens = CollectionsMarshal.AsSpan(rows.givens)) {
            (job.Functions, job.Says, job.Params) = (new(functions, wholes.Length), new(each, said.Length), new(givens, rows.givens.Count));
            rows.Pass(ref job);
        }
        return m with { Functions = m.Functions.Select((f, k) => wholes[k].Steps.At == rows.wholes[k].Steps.At ? f : f with { Body = new Reading(rows, job, wholes[k], f.Name).Region(0) }).ToArray() };
    }

    static Function Passed(Function f, Passes which, Func<Instr, bool> any) => Rewrite.All(f.Body).Any(any) ? Passed(f, which).Made : f;

    /// <summary>Carries the vectors of loops lane by lane and writes out short loops (<c>Regions.carry</c>, <c>Loops.unroll</c>).</summary>
    public static Function Unrolled(Function f) => Passed(f, Passes.Carry | Passes.Unroll, i => i is Loop);

    /// <summary>All that <see cref="Unrolled"/> and <see cref="Finished"/> write out of the loops of <paramref name="f"/>, to see how large it gets.</summary>
    public static Function WrittenOut(Function f) => Passed(f, Passes.Unroll | Passes.Pair, i => i is Loop);

    /// <summary>
    /// All that is left before instructions are chosen, in the order of <see cref="Passes"/> in <c>src/compiler/front.puck</c>. Deposits become plain steps where <paramref name="tier"/> has no
    /// instructions for them that pay, and logic of vectors is covered with tables where it has them.
    /// </summary>
    public static Function Finished(Module module, Function f, X64.Asking tier) {
        var moves = Rewrite.All(f.Body).Any(i => i is Deposit) && !tier.Scatters;
        var (made, finds) = Passed(f, Passes.Pair | Passes.Thread | Passes.Choose | (moves ? Passes.Deposit : 0) | Passes.Number | Passes.Clean | Passes.Group | Passes.Widen | Passes.Tabulate, 0, module);
        return finds && tier.Tables ? Passed(made, Passes.Tabulate | Passes.Tables).Made : made;
    }

    /// <summary>Does deposits with plain steps, those with a known mask the <c>Deposits.Way</c> <paramref name="way"/>, or the shortest for 0.</summary>
    public static Function Deposited(Function f, uint way = 0) => Passed(f, Passes.Deposit, way).Made;

    /// <summary>Gives equal values one name, applies the rules and takes out what nothing reads (<c>Values.number</c>, <c>Unused.remove</c>).</summary>
    /// <param name="also">What else is to run, and <see cref="Passes.Told"/> where what an <c>offset</c> says of its result is still asked for. Else no such <c>offset</c> is left.</param>
    /// <param name="rules">The rules to go by (<see cref="Front.Rule"/>), or 0 for those of the compiler.</param>
    public static Function Numbered(Module module, Function f, Passes also = 0, nint rules = 0) => Passed(f, Passes.Number | Passes.Clean | also, 0, module, rules).Made;

    /// <summary>Takes out what nothing reads (<c>Unused.remove</c>).</summary>
    public static Function Cleaned(Function f) => Passed(f, Passes.Clean).Made;

    readonly List<Stage> Steps = [];
    readonly List<Held> Values = [];
    readonly List<Part> Regions = [];
    readonly List<uint> Operands = [];
    readonly List<UInt128> Numbers = [];
    readonly List<byte> Names = [];
    readonly List<Instr> instructions = [];
    /// <summary>The numbers of the tables that the function looks up, and the number from 1 of each such table, of each other symbol and of each function without effects that it calls.</summary>
    readonly List<Span> Tables = [];
    readonly Dictionary<string, uint> members = new(StringComparer.Ordinal);
    readonly Module? module;
    readonly List<Value> named = [];
    readonly Dictionary<string, uint> at = new(StringComparer.Ordinal);

    /// <summary>For the rows of a module: each function, what is said of the parameters of all, the function that each instruction is of, and the numbers of functions from 1.</summary>
    readonly List<Whole> wholes = [];
    readonly List<Given> givens = [];
    readonly List<string> homes = [];
    readonly Dictionary<string, uint>? callees;
    /// <summary>Where the rows of the function begin that is being added. Its numbers count from there.</summary>
    Whole own;

    Rows(Function f, Module? module) {
        this.module = module;
        Add(f.Body, uint.MaxValue, 0);
    }

    Rows(Module m) {
        callees = m.Functions.Select((f, k) => (f.Name, k)).ToDictionary(f => f.Name, f => (uint)f.k + 1, StringComparer.Ordinal);
        foreach (var f in m.Functions) {
            own = new() { Depth = (uint)f.Depth, Params = Here(givens.Count), Steps = Here(Steps.Count), Values = Here(Values.Count), Regions = Here(Regions.Count), Operands = Here(Operands.Count), Numbers = Here(Numbers.Count), Names = Here(Names.Count) };
            var parameters = f.Params.ToList();
            for (var k = 0; k < parameters.Count; k++) {
                var holds = k < f.Holds.Count ? f.Holds[k] : default;
                givens.Add(new() { Holds = (uint)holds.Bytes, Times = holds.Times is { } n ? (uint)parameters.IndexOf(n) : uint.MaxValue });
            }
            Add(f.Body, uint.MaxValue, 0);
            homes.AddRange(Enumerable.Repeat(f.Name, instructions.Count - homes.Count));
            wholes.Add(own with {
                Params = Up(own.Params, givens.Count), Steps = Up(own.Steps, Steps.Count), Values = Up(own.Values, Values.Count), Regions = Up(own.Regions, Regions.Count),
                Operands = Up(own.Operands, Operands.Count), Numbers = Up(own.Numbers, Numbers.Count), Names = Up(own.Names, Names.Count),
            });
        }
        static Span Here(int at) => new() { At = (uint)at };
        static Span Up(Span begun, int end) => begun with { Count = (uint)end - begun.At };
    }

    /// <summary>The number of what <paramref name="i"/> names, or 0 where two that name the same need not give the same.</summary>
    uint Member(Instr i) {
        if (callees is not null) return i is Pir.Call made ? callees.GetValueOrDefault(made.Callee) : 0;
        if (module is null) return 0;
        var name = i switch { Lookup l => "table " + l.Table, AddressOf a => a.Symbol, Pir.Call { Results.Count: > 0 } c => "call " + c.Callee, _ => null };
        if (name is null) return 0;
        if (members.TryGetValue(name, out var member)) return member;
        if (i is Lookup { Table: var table }) {
            Tables.Add(module.Tables.FirstOrDefault(t => t.Name == table) is { } made ? Lanes([.. made.Values]) : default);
            return members[name] = (uint)Tables.Count;
        }
        return members[name] = i is Pir.Call call && module.Functions.FirstOrDefault(f => f.Name == call.Callee)?.Effect != Effect.Pure ? 0 : (uint)members.Count + 1;
    }

    Span Define(IEnumerable<Value> values, uint step, uint region) {
        var from = (uint)Values.Count - own.Values.At;
        var count = 0u;
        foreach (var v in values) {
            at[v.Name] = from + count++;
            named.Add(v);
            var start = Names.Count;
            CollectionsMarshal.SetCount(Names, start + Encoding.UTF8.GetByteCount(v.Name));
            Encoding.UTF8.GetBytes(v.Name, CollectionsMarshal.AsSpan(Names)[start..]);
            Values.Add(new() { Kind = (byte)v.Type.Kind, Lanes = (byte)v.Type.Lanes, Open = (ushort)v.Type.At, Name = new() { At = (uint)start - own.Names.At, Count = (uint)(Names.Count - start) }, Step = step, Region = region });
        }
        return new() { At = from, Count = count };
    }

    uint Add(Region r, uint owner, uint parent) {
        var number = (uint)Regions.Count - own.Regions.At;
        Regions.Add(new() { Params = Define(r.Params, uint.MaxValue, number), First = (uint)Steps.Count - own.Steps.At, Owner = owner, Parent = parent });
        foreach (var i in r.Body) {
            var here = Steps.Count;
            var self = (uint)here - own.Steps.At;
            var step = StepOf(i);
            var from = Operands.Count;
            foreach (var u in i.Uses) Operands.Add(at[u.Name]);
            step.Operands = new() { At = (uint)from - own.Operands.At, Count = (uint)(Operands.Count - from) };
            step.Results = Define(i.Defines, self, number);
            instructions.Add(i);
            step.Symbol = step.Mark = (uint)instructions.Count;
            step.Member = Member(i);
            Steps.Add(step);
            if (i is Loop l) {
                step.Region = Add(l.Body, self, number);
            } else if (i is If x) {
                step.Region = Add(x.Then, self, number);
                step.Other = x.Else is null ? 0 : Add(x.Else, self, number);
            } else {
                continue;
            }
            Steps[here] = step;
        }
        CollectionsMarshal.AsSpan(Regions)[(int)(own.Regions.At + number)].End = (uint)Steps.Count - own.Steps.At;
        return number;
    }

    Span Lanes(params ReadOnlySpan<UInt128> lanes) {
        Numbers.AddRange(lanes);
        return new() { At = (uint)(Numbers.Count - lanes.Length) - own.Numbers.At, Count = (uint)lanes.Length };
    }

    static UInt128 Bits(BigInteger n) => (UInt128)(Int128)BigInteger.Clamp(n, (BigInteger)Int128.MinValue, (BigInteger)Int128.MaxValue);

    Stage StepOf(Instr i) => i switch {
        Const c => new() { Op = 1, Extra = Lanes([.. c.Lanes]) },
        Binary b => new() { Op = (byte)(2 + b.Op), Mode = (byte)b.Mode },
        MultiplyWide m => new() { Op = (byte)(m.Carryless ? 17 : 16) },
        Carry c => new() { Op = (byte)(c.Borrow ? 19 : 18) },
        Deposit d => new() { Op = (byte)(d.Extracts ? 21 : 20) },
        Ternary t => new() { Op = 22, Number = t.Table },
        MatchLanes => new() { Op = 23 },
        BlendLanes => new() { Op = 24 },
        GatherLanes g => new() { Op = (byte)(25 + g.How) },
        Disjoint => new() { Op = 28 },
        Checksum => new() { Op = 29 },
        Unary u => new() { Op = (byte)(30 + u.Op) },
        Sha256Step s => new() { Op = (byte)(40 + s.Op) },
        Xcr0 => new() { Op = 43 },
        CpuId => new() { Op = 44 },
        Compare c => new() { Op = (byte)(45 + c.Op) },
        HashValues h => new() { Op = 51, Traits = (byte)(h.Seed is null ? 0 : 1) },
        Select => new() { Op = 52 },
        Clamp => new() { Op = 53 },
        Shade s => new() { Op = (byte)(54 + s.Op) },
        Conversion c => new() { Op = (byte)(64 + c.Op) },
        Prove p => new() { Op = 70, Traits = (byte)(p.NotZero ? 16 : 0), Extra = Lanes(Bits(p.Low), Bits(p.High)) },
        Construct => new() { Op = 71 },
        Extract e => new() { Op = 72, Number = e.Lane },
        Insert e => new() { Op = 73, Number = e.Lane },
        Pir.Load l => new() { Op = 74, Number = l.Offset, Holds = (uint)l.Holds, Buffer = (uint)l.Buffer },
        Pir.Store s => new() { Op = 75, Number = s.Offset },
        Atomic a => new() { Op = (byte)(76 + a.Op), Number = a.Offset },
        Offset o => new() { Op = 79, Number = o.Bytes, Holds = (uint)o.Holds.Bytes },
        PushLoad => new() { Op = 80 },
        Discard => new() { Op = 81 },
        ShownLoad s => new() { Op = (byte)(s.Computed ? 83 : 82) },
        Lookup => new() { Op = 84 },
        AddressOf => new() { Op = 85 },
        Pir.Stack s => new() { Op = 86, Number = s.Bytes },
        Indexed x => new() { Op = 87, Number = x.Stride },
        Pir.Call => new() { Op = 88 },
        CallPointer => new() { Op = 89 },
        Pir.Split s => new() { Op = 90, Number = s.Grain },
        If x => new() { Op = 91, Answers = (byte)x.Answers },
        Loop l => new() { Op = 92, Number = l.Bound, Traits = (byte)((l.Index ? 2 : 0) | (l.Ends ? 4 : 0)) },
        Pir.Fault => new() { Op = 93 },
        Yield => new() { Op = 94 },
        Next n => new() { Op = 95, Traits = (byte)(n.While is null ? 0 : 1) },
        Return => new() { Op = 96 },
        _ => throw new InvalidOperationException($"no row of PIR for `{i.GetType().Name}`"),
    };

    /// <summary>The function that passes made of <paramref name="f"/>.</summary>
    Function Back(Function f, in Passing job) => f with { Body = new Reading(this, job).Region(0) };

    /// <summary>Reads what passes made. A step or value that was there before is the same one again but for what may have changed.</summary>
    readonly ref struct Reading {
        readonly Rows rows;
        readonly ReadOnlySpan<Stage> steps;
        readonly ReadOnlySpan<Part> regions;
        readonly ReadOnlySpan<uint> operands;
        readonly ReadOnlySpan<UInt128> numbers;
        readonly Value[] values;
        /// <summary>The name of the function that is read, if there are many.</summary>
        readonly string? home;

        public Reading(Rows rows, in Passing job, in Whole of = default, string? home = null) {
            (this.rows, this.home) = (rows, home);
            steps = Its<Stage>(job.MadeSteps, of.Steps);
            regions = Its<Part>(job.MadeRegions, of.Regions);
            operands = Its<uint>(job.MadeOperands, of.Operands);
            numbers = Its<UInt128>(job.MadeNumbers, of.Numbers);
            var from = Its<Held>(job.MadeValues, of.Values);
            var names = Its<byte>(job.MadeNames, of.Names);
            ReadOnlySpan<T> Its<T>(Tree.View all, Span own) where T : unmanaged => home is null ? all.Of<T>() : all.Of<T>().Slice((int)own.At, (int)own.Count);
            // The value whose name begins at a byte.
            var known = new int[home is null ? rows.Names.Count : 0];
            for (var k = 0; known.Length != 0 && k < rows.Values.Count; k++) known[rows.Values[k].Name.At] = k;
            values = new Value[from.Length];
            for (var k = 0; k < values.Length; k++) {
                var v = from[k];
                values[k] = v.Name.At < known.Length ? rows.named[known[v.Name.At]] : new(Encoding.UTF8.GetString(names.Slice((int)v.Name.At, (int)v.Name.Count)), PType.Vec((Kind)v.Kind, v.Lanes));
            }
        }

        Seq<Value> Run(Span s) => values.AsSpan((int)s.At, (int)s.Count).ToArray();

        public Region Region(uint number) {
            var part = regions[(int)number];
            var body = new List<Instr>();
            for (var at = part.First; at < part.End;) {
                var step = steps[(int)at];
                body.Add(Step(step));
                at = step.Region == 0 ? at + 1 : regions[(int)(step.Other != 0 ? step.Other : step.Region)].End;
            }
            return new(Run(part.Params), body.ToArray());
        }

        Instr Step(in Stage s) {
            var made = Made(s);
            if (s.Symbol == s.Mark || s.Symbol == 0) return made;
            // It stood in another function, and stands where that was called.
            var (at, was, of) = (rows.instructions[(int)s.Mark - 1].Mark, made.Mark, rows.homes[(int)s.Symbol - 1]);
            return made with { Mark = new(at.At, was.In ?? of, was.In is null ? was.At : was.Of) };
        }

        Instr Made(in Stage s) {
            var reads = new Value[s.Operands.Count];
            for (var k = 0; k < reads.Length; k++) reads[k] = values[operands[(int)s.Operands.At + k]];
            var gives = Run(s.Results);
            var was = s.Symbol == 0 ? null : rows.instructions[(int)s.Symbol - 1];
            switch (was) {
                case If x: return x with { Results = gives, Cond = reads[0], Then = Region(s.Region), Else = s.Other == 0 ? null : Region(s.Other) };
                case Loop l:
                    var turns = l.Bound == 0 ? 1 : (double)s.Number / l.Bound;
                    return l with { Results = gives, Index = (s.Traits & 2) != 0, Bound = s.Number, Inits = reads, Body = Region(s.Region), Usual = l.Usual * turns };
                case Yield y: return y with { Values = reads };
                case Next n: return n with { Values = n.While is null ? reads : reads[..^1], While = n.While is null ? null : reads[^1] };
                case Binary b: return b with { Result = gives[0], Mode = (Mode)s.Mode, A = reads[0], B = reads[1] };
                case Conversion c: return c with { Result = gives[0], Op = (ConvertOp)(s.Op - 64), A = reads[0] };
                case not null:
                    var (read, give, past) = (0, 0, (int)s.Number);
                    return Rewrite.Map(was, _ => reads[read++], _ => gives[give++], r => r) switch {
                        Pir.Load l => l with { Offset = past },
                        Pir.Store t => t with { Offset = past },
                        Atomic a => a with { Offset = past },
                        var other => other,
                    };
            }
            return New(s, gives, reads) with { Mark = s.Mark == 0 ? default : rows.instructions[(int)s.Mark - 1].Mark };
        }

        /// <summary>A step that a pass made.</summary>
        Instr New(in Stage s, Seq<Value> gives, Value[] reads) => s.Op switch {
            1 => new Const(gives[0], numbers.Slice((int)s.Extra.At, (int)s.Extra.Count).ToArray()),
            >= 2 and < 16 => new Binary(gives[0], (Arith)(s.Op - 2), (Mode)s.Mode, reads[0], reads[1]),
            16 or 17 => new MultiplyWide(gives[0], reads[0], reads[1], s.Op == 17),
            22 => new Ternary(gives[0], (byte)s.Number, reads[0], reads[1], reads[2]),
            >= 30 and < 40 => new Unary(gives[0], (UnaryOp)(s.Op - 30), reads[0]),
            >= 45 and < 51 => new Compare(gives[0], (Cmp)(s.Op - 45), reads[0], reads[1]),
            52 => new Select(gives[0], reads[0], reads[1], reads[2]),
            53 => new Clamp(gives[0], reads[0], reads[1], reads[2]),
            >= 64 and < 70 => new Conversion(gives[0], (ConvertOp)(s.Op - 64), reads[0]),
            70 => new Prove(gives[0], reads[0], (BigInteger)(Int128)numbers[(int)s.Extra.At], (BigInteger)(Int128)numbers[(int)s.Extra.At + 1], (s.Traits & 16) != 0),
            71 => new Construct(gives[0], reads),
            72 => new Extract(gives[0], reads[0], (int)s.Number),
            74 => new Pir.Load(gives[0], reads[0], (int)s.Number),
            75 => new Pir.Store(reads[0], reads[1], (int)s.Number),
            79 => new Offset(gives[0], reads[0], (int)s.Number) { Holds = new((int)s.Holds, reads.Length > 1 ? reads[1] : null) },
            87 => new Indexed(gives[0], reads[0], reads[1], (int)s.Number),
            92 => new Loop(gives, (s.Traits & 2) != 0, s.Number, reads, Region(s.Region)),
            94 => new Yield(reads),
            95 => (s.Traits & 1) == 0 ? new Next(reads, null) : new Next(reads[..^1], reads[^1]),
            _ => throw new InvalidOperationException($"a pass made a step of kind {s.Op}, which `Rows` does not read"),
        };
    }
}
