using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary><c>Front.Passes</c>, which says in which order they run.</summary>
[Flags]
public enum Passes : uint { Carry = 1, Thread = 2, Choose = 4, Group = 8, Widen = 16, Tabulate = 32, Tables = 64, Unroll = 128, Pair = 256, Deposit = 512 }

/// <summary>A function as the rows of <c>Pir</c>, for the passes that <c>src/compiler</c> holds, and what they make of it as a function again.</summary>
public sealed unsafe partial class Rows {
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
    }

    /// <summary>Where the passes of this thread work.</summary>
    [ThreadStatic] static (nint Worked, ulong Start) worked;

    /// <summary>
    /// Runs passes over <paramref name="f"/>, which comes back itself if they change nothing. Says too whether <see cref="Passes.Tabulate"/> finds something to do, which it does only with
    /// <see cref="Passes.Tables"/>. A compiler whose seed is from before the passes leaves the function as it is.
    /// </summary>
    public static (Function Made, bool FindsTables) Passed(Function f, Passes which, uint way = 0) {
        if (Front.Passed(null)) return (f, false);
        var rows = new Rows(f);
        Passing job = new() { Which = which, Way = way, Worked = worked.Worked, Start = worked.Start };
        fixed (Stage* steps = CollectionsMarshal.AsSpan(rows.Steps))
        fixed (Held* values = CollectionsMarshal.AsSpan(rows.Values))
        fixed (Part* regions = CollectionsMarshal.AsSpan(rows.Regions))
        fixed (uint* operands = CollectionsMarshal.AsSpan(rows.Operands))
        fixed (UInt128* numbers = CollectionsMarshal.AsSpan(rows.Numbers))
        fixed (byte* names = CollectionsMarshal.AsSpan(rows.Names)) {
            (job.Steps, job.Values, job.Regions) = (new(steps, rows.Steps.Count), new(values, rows.Values.Count), new(regions, rows.Regions.Count));
            (job.Operands, job.Numbers, job.Names) = (new(operands, rows.Operands.Count), new(numbers, rows.Numbers.Count), new(names, rows.Names.Count));
            Front.Passed(&job);
            worked = (job.Worked, job.Start);
        }
        return (job.Changed ? rows.Back(f, job) : f, job.FindsTables);
    }

    static Function Passed(Function f, Passes which, Func<Instr, bool> any) => Rewrite.All(f.Body).Any(any) ? Passed(f, which).Made : f;

    /// <summary>Carries the vectors of loops lane by lane and writes out short loops (<c>Regions.carry</c>, <c>Loops.unroll</c>).</summary>
    public static Function Unrolled(Function f) => Passed(f, Passes.Carry | Passes.Unroll, i => i is Loop);

    /// <summary>All that <see cref="Unrolled"/> and <see cref="Threaded"/> write out of the loops of <paramref name="f"/>, to see how large it gets.</summary>
    public static Function WrittenOut(Function f) => Passed(f, Passes.Unroll | Passes.Pair, i => i is Loop);

    /// <summary>
    /// Has loops take two turns in one, joins branches of which one decides the other, turns short ones into choices, and does deposits with plain steps where the target has no instructions
    /// for them that pay (<c>Loops.unroll</c>, <c>Regions.thread</c>, <c>Regions.choose</c>, <c>Deposits.lower</c>).
    /// </summary>
    public static Function Threaded(Function f, X64.Asking tier) {
        var (moves, turns) = (false, false);
        foreach (var i in Rewrite.All(f.Body)) (moves, turns) = (moves || i is Deposit, turns || i is If or Loop);
        moves = moves && !tier.Scatters;
        return moves || turns ? Passed(f, Passes.Pair | Passes.Thread | Passes.Choose | (moves ? Passes.Deposit : 0)).Made : f;
    }

    /// <summary>Does deposits with plain steps, those with a known mask the <c>Deposits.Way</c> <paramref name="way"/>, or the shortest for 0.</summary>
    public static Function Deposited(Function f, uint way = 0) => Passed(f, Passes.Deposit, way).Made;

    /// <summary>Joins branches of which one decides the other.</summary>
    public static Function Joined(Function f) => Passed(f, Passes.Thread, i => i is If);

    /// <summary>
    /// Groups chains of logic by when their operands are ready, reads and writes four words as one vector, and covers logic of vectors with tables where <paramref name="tier"/> has them
    /// (<c>Regions.group</c>, <c>Packed.widen</c>, <c>Packed.tabulate</c>).
    /// </summary>
    public static Function Grouped(Function f, X64.Asking tier) {
        if (!Rewrite.All(f.Body).Any(i => i is Binary { Op: Arith.And or Arith.Or or Arith.Xor, Result.Type.Kind: not Kind.Bool } or Construct or Extract or BlendLanes or Unary { Op: UnaryOp.Not, Result.Type.IsVector: true })) return f;
        var (now, finds) = Passed(f, Passes.Group | Passes.Widen | Passes.Tabulate);
        return finds && tier.Tables ? Passed(now, Passes.Tabulate | Passes.Tables).Made : now;
    }

    readonly List<Stage> Steps = [];
    readonly List<Held> Values = [];
    readonly List<Part> Regions = [];
    readonly List<uint> Operands = [];
    readonly List<UInt128> Numbers = [];
    readonly List<byte> Names = [];
    readonly List<Instr> instructions = [];
    readonly List<Value> named = [];
    readonly Dictionary<string, uint> at = new(StringComparer.Ordinal);

    Rows(Function f) => Add(f.Body, uint.MaxValue, 0);

    Span Define(IEnumerable<Value> values, uint step, uint region) {
        var from = named.Count;
        foreach (var v in values) {
            Fresh(v);
            at[v.Name] = (uint)named.Count;
            named.Add(v);
            var start = Names.Count;
            CollectionsMarshal.SetCount(Names, start + Encoding.UTF8.GetByteCount(v.Name));
            Encoding.UTF8.GetBytes(v.Name, CollectionsMarshal.AsSpan(Names)[start..]);
            Values.Add(new() { Kind = (byte)v.Type.Kind, Lanes = (byte)v.Type.Lanes, Open = (ushort)v.Type.At, Name = new() { At = (uint)start, Count = (uint)(Names.Count - start) }, Step = step, Region = region });
        }
        return new() { At = (uint)from, Count = (uint)(named.Count - from) };
    }

    uint Add(Region r, uint owner, uint parent) {
        var number = (uint)Regions.Count;
        Regions.Add(new() { Params = Define(r.Params, uint.MaxValue, number), First = (uint)Steps.Count, Owner = owner, Parent = parent });
        foreach (var i in r.Body) {
            var here = Steps.Count;
            var step = StepOf(i);
            var from = Operands.Count;
            foreach (var u in i.Uses) Operands.Add(Used(u));
            step.Operands = new() { At = (uint)from, Count = (uint)(Operands.Count - from) };
            step.Results = Define(i.Defines, (uint)here, number);
            instructions.Add(i);
            Rest(i, ref step);
            Steps.Add(step);
            if (i is Loop l) {
                step.Region = Add(l.Body, (uint)here, number);
            } else if (i is If x) {
                step.Region = Add(x.Then, (uint)here, number);
                step.Other = x.Else is null ? 0 : Add(x.Else, (uint)here, number);
            } else {
                continue;
            }
            Steps[here] = step;
        }
        CollectionsMarshal.AsSpan(Regions)[(int)number].End = (uint)Steps.Count;
        return number;
    }

    Span Lanes(params ReadOnlySpan<UInt128> lanes) {
        Numbers.AddRange(lanes);
        return new() { At = (uint)(Numbers.Count - lanes.Length), Count = (uint)lanes.Length };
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
        Offset o => new() { Op = 79, Number = o.Bytes },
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
    readonly ref partial struct Reading {
        readonly Rows rows;
        readonly ReadOnlySpan<Stage> steps;
        readonly ReadOnlySpan<Part> regions;
        readonly ReadOnlySpan<uint> operands;
        readonly ReadOnlySpan<UInt128> numbers;
        readonly Value[] values;
        // The module that this reads a function of, or null for what passes made of [rows].
        readonly Read? whole;
        readonly Coded function;

        public Reading(Rows rows, in Passing job) {
            this.rows = rows;
            steps = job.MadeSteps.Of<Stage>();
            regions = job.MadeRegions.Of<Part>();
            operands = job.MadeOperands.Of<uint>();
            numbers = job.MadeNumbers.Of<UInt128>();
            var from = job.MadeValues.Of<Held>();
            var names = job.MadeNames.Of<byte>();
            // The value whose name begins at a byte.
            var known = new int[rows.Names.Count];
            for (var k = 0; k < rows.Values.Count; k++) known[rows.Values[k].Name.At] = k;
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
            var reads = new Value[s.Operands.Count];
            for (var k = 0; k < reads.Length; k++) reads[k] = values[operands[(int)s.Operands.At + k]];
            var gives = Run(s.Results);
            var was = whole is not null || s.Symbol == 0 ? null : rows.instructions[(int)s.Symbol - 1];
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
                    var (read, give) = (0, 0);
                    return Rewrite.Map(was, _ => reads[read++], _ => gives[give++], r => r);
            }
            return (Whole(s, gives, reads) ?? New(s, gives, reads)) with { Mark = s.Mark == 0 ? default : rows.instructions[(int)s.Mark - 1].Mark };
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
            >= 64 and < 70 => new Conversion(gives[0], (ConvertOp)(s.Op - 64), reads[0]),
            70 => new Prove(gives[0], reads[0], Literals.Value(reads[0].Type.Element, numbers[(int)s.Extra.At]), Literals.Value(reads[0].Type.Element, numbers[(int)s.Extra.At + 1]), (s.Traits & 16) != 0),
            71 => new Construct(gives[0], reads),
            72 => new Extract(gives[0], reads[0], (int)s.Number),
            74 => new Pir.Load(gives[0], reads[0], (int)s.Number),
            75 => new Pir.Store(reads[0], reads[1], (int)s.Number),
            92 => new Loop(gives, (s.Traits & 2) != 0, s.Number, reads, Region(s.Region)),
            94 => new Yield(reads),
            95 => (s.Traits & 1) == 0 ? new Next(reads, null) : new Next(reads[..^1], reads[^1]),
            _ => throw new InvalidOperationException($"a pass made a step of kind {s.Op}, which `Front.Passes.cs` does not read"),
        };
    }
}
