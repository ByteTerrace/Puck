global using Interpreter = Puck.Compiler.Rows.Interpreter;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

public sealed unsafe partial class Rows {
    /// <summary>Runs a module of PIR (<c>src/compiler/interpreter.puck</c>) as a reference for machine code, with each lane as a number: an integer, a raw fixed-point value, 0 or 1, or the bits of a <c>float32</c>.</summary>
    /// <remarks>
    /// The caller gives the memory, which begins at the address <see cref="MemoryBase"/>. What code did lies in tables afterwards (<see cref="Counts"/>, <see cref="Calls"/>). Only the questions of
    /// <c>Interpreter.Stop</c> are asked while it runs. An interpreter works for one thread.
    /// </remarks>
    public sealed class Interpreter : IDisposable {
        /// <summary><c>Interpreter.Stop</c>, from the one that a call returns with on.</summary>
        enum Stop : uint { None, Done, AsksPointer, AsksCall, AsksSplit, Fault, Tired, Refused, Astray, Endless, Deep, Many, Unknown, Full }

        /// <summary><c>Interpreter.Seen</c> and <c>Interpreter.Claim</c>.</summary>
        public readonly record struct Seen(ulong Part, ulong Whole);
        [StructLayout(LayoutKind.Sequential)]
        public readonly record struct Claim(Int128 Least, Int128 Greatest, ulong Times);

        /// <summary>What <c>Front.Running</c> begins with. The rest is for Puck alone.</summary>
        [StructLayout(LayoutKind.Sequential)]
        struct Run {
            public readonly Tree.Arena Arena;
            public Tables Module;
            public Tree.View Memory;
            public ulong Base;
            public Tree.View Calls, Seen, Claims;
            public ulong Weight;
            public Tree.View Watched;
            [MarshalAs(UnmanagedType.U1)] public bool Splits;
            public ulong Left;
            public readonly ulong Asked;
            public readonly uint Step;
            public readonly Span Given;
        }

        /// <summary>Where the buffers of <c>stack</c> begin.</summary>
        const ulong Buffers = 1 << 30;
        readonly Module module;
        readonly Whole whole;
        readonly List<nint> room;
        readonly Dictionary<string, uint> numbers = new(StringComparer.Ordinal);
        Run* run;
        uint open;

        public byte[] Memory { get; }
        /// <summary>The address of the first byte of <see cref="Memory"/>.</summary>
        public int MemoryBase { get; init; }
        /// <summary>The steps that may still run. Below zero, the last call took them all.</summary>
        public long Steps { get; set; } = long.MaxValue;
        /// <summary>Whether <see cref="Counts"/> and <see cref="Calls"/> are filled.</summary>
        public bool Counting { get; init; }
        /// <summary>Whether <see cref="Claims"/> is filled.</summary>
        public bool Claiming { get; init; }
        /// <summary>Which functions <see cref="Calling"/> is told of before a call. Without it, that is all of them.</summary>
        public Func<string, bool>? Watched { get; init; }
        /// <summary>Is told of each call by name, with its arguments.</summary>
        public Action<string, BigInteger[][]>? Calling { get; init; }
        /// <summary>Answers a call of an address where no function of the module lies, or gives null for one that it does not know either.</summary>
        public Func<BigInteger, BigInteger[][], BigInteger[][]?>? Outside { get; init; }

        /// <summary>
        /// Chooses the ranges that a <see cref="Pir.Split"/> runs, given its count and grain, in the order in which they run. They must cover every step once.
        /// Without it, one range runs all steps in order.
        /// </summary>
        public Func<uint, int, IEnumerable<(uint From, uint To, uint Place)>>? Ranges { get; init; }

        public Interpreter(Module module, byte[] memory) {
            (this.module, Memory) = (Versions.Made(module), memory);
            whole = new Whole(this.module);
            for (var k = 0; k < this.module.Functions.Count; k++) numbers[this.module.Functions[k].Name] = (uint)k;
            room = whole.Handed(out var tables);
            run = (Run*)Front.Running();
            NativeMemory.Clear(&run->Module, (nuint)(sizeof(Run) - sizeof(Tree.Arena)));
            run->Module = tables;
        }

        T* Room<T>(int count, ref Tree.View to) where T : unmanaged {
            var at = (T*)NativeMemory.AllocZeroed((nuint)Math.Max(count, 1), (nuint)sizeof(T));
            room.Add((nint)at);
            to = new(at, count);
            return at;
        }

        void Open() {
            if (opened) return;
            opened = true;
            run->Base = (ulong)MemoryBase;
            run->Weight = 1;
            if (Counting) {
                Room<ulong>(module.Functions.Count, ref run->Calls);
                Room<Seen>(whole.Instructions.Count, ref run->Seen);
            }
            run->Splits = Ranges is not null;
            if (Claiming) Room<Claim>(whole.Instructions.Count, ref run->Claims);
            if (Calling is not null) {
                var watched = Room<byte>(module.Functions.Count, ref run->Watched);
                for (var k = 0; k < module.Functions.Count; k++) watched[k] = Watched?.Invoke(module.Functions[k].Name) == false ? (byte)0 : (byte)1;
            }
            if (!Front.Ready((nint)run)) throw new InvalidOperationException("the system gave no memory for a module that runs");
        }
        bool opened;

        /// <summary>What each branch, loop, quotient, truth value and cleared buffer did (<c>Interpreter.Seen</c>).</summary>
        public IEnumerable<(Instr Of, Seen Did)> Counts {
            get {
                Open();
                var all = run->Seen.Of<Seen>().ToArray();
                GC.KeepAlive(this);
                return whole.Instructions.Zip(all).Where(x => x.Second.Whole != 0);
            }
        }

        /// <summary>The least and the greatest number that each <c>prove</c> met, and how many it met, of those that ran.</summary>
        public IEnumerable<(Prove Of, Claim Met)> Claims {
            get {
                Open();
                var all = run->Claims.Of<Claim>().ToArray();
                GC.KeepAlive(this);
                return whole.Instructions.Zip(all).Where(x => x.Second.Times != 0).Select(x => ((Prove)x.First, x.Second));
            }
        }

        /// <summary>How often each function was called.</summary>
        public IEnumerable<(string Name, ulong Calls)> Calls {
            get {
                Open();
                var all = run->Calls.Of<ulong>().ToArray();
                GC.KeepAlive(this);
                return module.Functions.Select(f => f.Name).Zip(all);
            }
        }

        /// <summary>The <c>stack</c> buffers that are open, for another interpreter that reads their addresses. The next call begins with them.</summary>
        public byte[] Stacked {
            get => Front.Entered("stacked", (nint)run, 0) is not 0 and var count ? At(Buffers, (int)count).ToArray() : [];
            set {
                Open();
                var to = Front.Entered("stack_on", (nint)run, (uint)value.Length);
                if (to == 0) throw Why(Stop.Full, null!);
                value.CopyTo(new Span<byte>((void*)to, value.Length));
                GC.KeepAlive(this);
            }
        }

        /// <summary>How much each time counts in <see cref="Counts"/> from now on.</summary>
        public ulong Weight { set { Open(); run->Weight = value; } }

        /// <summary>Calls functions with at most <paramref name="steps"/> steps each.</summary>
        internal CallRecords.Runs Within(long steps) => (name, args) => {
            Steps = steps;
            return Call(name, args);
        };

        public BigInteger[][] Call(string name, params BigInteger[][] args) {
            // Declared interface methods have no body until a plan binds the implementing module.
            if (!numbers.TryGetValue(name, out var function)) throw new InvalidOperationException($"`{string.Join('.', name.Split('.').TakeLast(2))}` is no function of the program");
            Open();
            var f = module.Functions[(int)function];
            fixed (byte* memory = Memory) {
                run->Memory = new(memory, Memory.Length);
                if (open == 0) run->Left = (ulong)Math.Max(Steps, 0);
                Hand(f.Params.Select(p => p.Type), args);
                var (outer, before) = (open++, (uint)Front.Entered("open_calls", (nint)run, 0));
                try {
                    var stop = (Stop)Front.Entered("enter", (nint)run, function);
                    while (true) {
                        if (stop == Stop.Done) return Handed(f.Results);
                        stop = (Stop)Front.Entered("answer", (nint)run, (uint)Answered(stop));
                    }
                } finally {
                    open = outer;
                    if (outer == 0) Steps = Steps < 0 ? Steps : (long)run->Left;
                    Front.Entered("unwind", (nint)run, before);
                    // Otherwise the finalizer could free what the code still runs on.
                    GC.KeepAlive(this);
                }
            }
        }

        Stop Answered(Stop stop) {
            var i = whole.Instructions[(int)run->Step];
            switch (stop) {
                case Stop.AsksCall:
                    var called = module.Functions[(int)run->Asked];
                    Calling!(called.Name, Handed(called.Params.Select(p => p.Type)));
                    return stop;
                case Stop.AsksSplit:
                    var s = (Pir.Split)i;
                    var asked = Handed([s.Context.Type, s.Count.Type]);
                    Hand([s.Result.Type], [[Split(s, asked[0], (uint)asked[1][0])]]);
                    return stop;
                case Stop.AsksPointer when i is CallPointer c:
                    var given = Outside?.Invoke(run->Asked, Handed(c.Args.Select(a => a.Type))) ?? throw new InvalidOperationException($"no function of the program lies at the address {run->Asked} that is called");
                    Hand(c.Results.Select(r => r.Type), given);
                    return stop;
                case Stop.AsksPointer:
                    throw new InvalidOperationException($"`{string.Join('.', ((Pir.Call)i).Callee.Split('.').TakeLast(2))}` is no function of the program");
            }
            throw Why(stop, i);
        }

        /// <summary>Runs the chosen ranges and returns the first step that left the loop. Of the faults, that of the first range counts which had one.</summary>
        uint Split(Pir.Split s, BigInteger[] context, uint count) {
            var (left, wrong) = (count, (Refusal?)null);
            foreach (var (from, to, place) in Ranges!(count, s.Grain)) {
                if (from >= to || to > count || place >= Pir.Split.Places) {
                    throw new InvalidOperationException($"A range of `split` must hold a step, end by {count} and have a place below {Pir.Split.Places}; found {from}..{to} at place {place}");
                }
                if (from > left) continue;
                try {
                    var at = (uint)Call(s.Body, context, [from], [to], [place])[0][0];
                    if (at < from || at > to) throw new InvalidOperationException($"`@{s.Body}` ran the steps {from}..{to} and returned {at}");
                    if (at < to) (left, wrong) = (at, null);
                } catch (Refusal r) when (r.Code == "fault") {
                    (left, wrong) = (from, r);
                }
            }
            return wrong is null ? left : throw wrong;
        }

        /// <summary>Why the run cannot go on.</summary>
        Exception Why(Stop stop, Instr i) {
            var f = i is Loop l ? l.Bound : 0;
            switch (stop) {
                case Stop.Fault: return new Refusal("fault", Text(run->Asked));
                case Stop.Endless: return new Refusal("PIR07", $"Loop with `ends` requested another iteration at its limit of `{f}`");
                case Stop.Deep: return new Refusal("PIR09", $"a call states `depth {run->Asked}`, and more of its calls are open at once");
                case Stop.Many: return new Refusal("PIR09", "a call states how many `calls` its cycle makes, and it makes more");
                case Stop.Tired:
                    Steps = -1;
                    return new InvalidOperationException("PIR execution exceeded the instruction limit");
                case Stop.Astray: return new InvalidOperationException($"`{i.GetType().Name.ToLowerInvariant()}` reaches an address at which the program has no memory");
                case Stop.Unknown: return new NotSupportedException($"PIR interpreter does not support this `{i.GetType().Name}` instruction");
                case Stop.Full: return new InvalidOperationException("the system gave no memory for a module that runs");
                case Stop.Refused: break;
                default: return new UnreachableException($"the interpreter stopped with {stop}");
            }
            var given = Handed(i.Uses.Select(u => u.Type));
            string Said(BigInteger[] v) => string.Join(", ", v);
            var name = (i switch { Binary b => b.Op.ToString(), Unary u => u.Op.ToString(), Conversion c => c.Op.ToString(), _ => i.GetType().Name }).ToLowerInvariant();
            // `spec/arithmetic.md` names the codes.
            var (code, why) = i switch {
                Prove p => ("PIR13", $"Runtime proof violation for `{p.Result}`: expected `{p.Low}..={p.High}`{(p.NotZero ? " (nonzero)" : "")}, found `{Said(given[0])}`"),
                Binary { Op: Arith.Div or Arith.Rem } when given[1].Any(v => v.IsZero) => ("FIX02", $"The divisor of `{name}` is zero. Check for zero before computing the result and handle it separately."),
                Binary { Op: Arith.Div or Arith.Rem, Result.Type.IsFixed: false } b => ("FIX07", $"Signed division `{b.Result.Type}` `MIN / -1` overflows. Prove the divisor is not `-1` or the dividend is not `MIN`."),
                Binary { Op: Arith.Shl or Arith.Shr } b when given[1].Any(v => v < 0 || v >= b.Result.Type.Element.Width) => ("FIX08", $"Shift count `{Said(given[1])}` is outside `0..={b.Result.Type.Element.Width - 1}` for `{b.Result.Type.Element}`"),
                Clamp => ("FIX04", $"Lower `clamp` bound `{Said(given[1])}` exceeds upper bound `{Said(given[2])}`"),
                Unary { Op: UnaryOp.Sqrt } => ("FIX05", $"Cannot take the square root of the negative value `{Said(given[0])}`"),
                BlendLanes => ("PIR07", "A lane of a mask has some bits set and some not"),
                _ => ("FIX06", $"Result of `{name}` overflows `{i.Defines.First().Type}` for `{string.Join("` and `", given.Select(Said))}`"),
            };
            return new Refusal(code, why);
        }

        string Text(ulong at) {
            var text = new StringBuilder();
            for (; Peek(PType.Of(Kind.U8), at)[0] is { IsZero: false } c; at++) text.Append((char)(byte)c);
            return text.ToString();
        }

        void Hand(IEnumerable<PType> types, BigInteger[][] values) {
            var lanes = types.Zip(values).SelectMany(v => v.Second.Select(x => Literals.Bits(v.First.Element, x))).ToArray();
            var to = (UInt128*)Front.Entered("arguments", (nint)run, (uint)lanes.Length);
            if (to == null) throw Why(Stop.Full, null!);
            for (var k = 0; k < lanes.Length; k++) to[k] = lanes[k];
        }

        BigInteger[][] Handed(IEnumerable<PType> types) {
            var from = (UInt128*)Front.Entered("handed", (nint)run, 0);
            var all = new List<BigInteger[]>();
            foreach (var t in types) {
                var lanes = new BigInteger[t.Lanes];
                for (var k = 0; k < lanes.Length; k++) lanes[k] = Literals.Value(t.Element, *from++);
                all.Add(lanes);
            }
            return [.. all];
        }

        /// <summary>The value of <paramref name="t"/> that the program has at <paramref name="address"/>.</summary>
        public BigInteger[] Peek(PType t, ulong address) {
            var size = t.Kind.Size;
            var bytes = At(address, size * t.Lanes);
            var lanes = new BigInteger[t.Lanes];
            for (var k = 0; k < lanes.Length; k++) lanes[k] = Literals.Value(t.Element, (UInt128)new BigInteger(bytes.Slice(k * size, size), true));
            return lanes;
        }

        ReadOnlySpan<byte> At(ulong address, int count) {
            if (address < Buffers) return Memory.AsSpan(checked((int)(address - (ulong)MemoryBase)), count);
            var at = Front.Peeked((nint)run, address, (ulong)count);
            GC.KeepAlive(this);
            return at != 0 ? new((void*)at, count) : throw new ArgumentOutOfRangeException(nameof(address), "the program has no memory there");
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Known { public Typed Type; public Tree.View Lanes; }
        [StructLayout(LayoutKind.Sequential)]
        struct Typed(PType t) { public byte Kind = (byte)t.Kind, Lanes = (byte)t.Lanes; public ushort Open = (ushort)t.At; }
        /// <summary><c>Front.Single</c>.</summary>
        [StructLayout(LayoutKind.Sequential)]
        struct Single { public Stage Step; public Typed Type; public Known A, B, C; public Tree.View Proved, To; }

        /// <summary>What an instruction without memory, calls and regions gives, or null where what it claims does not hold.</summary>
        public static BigInteger[][]? Evaluate(Instr i, Func<Value, BigInteger[]> operand) {
            if (i is Construct made) return [[.. made.Parts.Select(p => operand(p)[0])]];
            // A seed from before `Front.evaluate` works out nothing, which is enough to make the next one.
            if (!Front.Has("evaluate")) return null;
            const int Most = 32;
            var rows = new Rows();
            var results = i.Defines.ToArray();
            var given = stackalloc UInt128[4 * Most];
            var known = stackalloc Known[3];
            var count = 0;
            foreach (var u in i.Uses) {
                var lanes = operand(u);
                for (var k = 0; k < lanes.Length; k++) given[(count * Most) + k] = Literals.Bits(u.Type.Element, lanes[k]);
                known[count] = new() { Type = new(u.Type), Lanes = new(given + (count * Most), lanes.Length) };
                count++;
            }
            for (; count < 3; count++) known[count] = known[count - 1];
            Single one = new() { Step = rows.StepOf(i), Type = new(results[0].Type), A = known[0], B = known[1], C = known[2], To = new(given + (3 * Most), Most) };
            fixed (UInt128* numbers = CollectionsMarshal.AsSpan(rows.Numbers)) {
                one.Proved = new(numbers, rows.Numbers.Count);
                if (Front.Entered("evaluate", (nint)(&one), 0) == 0) return null;
            }
            var at = given + (3 * Most);
            return [.. results.Select(r => { var lanes = new BigInteger[r.Type.Lanes]; for (var k = 0; k < lanes.Length; k++) lanes[k] = Literals.Value(r.Type.Element, *at++); return lanes; })];
        }

        public void Dispose() {
            if (run == null) return;
            Front.Ran((nint)run);
            run = null;
            room.ForEach(static at => NativeMemory.Free((void*)at));
            GC.SuppressFinalize(this);
        }
        ~Interpreter() => Dispose();
    }
}
