using System.Runtime.InteropServices;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler.X64;

/// <summary>Byte offsets that <see cref="Cost"/> needs to estimate a function's time.</summary>
/// <param name="Guessed">Branches that the program's own data decides, so that the processor may mispredict them.</param>
/// <param name="Seldom">Starts of code that seldom runs.</param>
/// <param name="Widths">Instructions whose time their operands set, each with the usual bits that do: a division's quotient, the set bits of a
/// deposit's or extract's mask (<see cref="Core.Sized"/>).</param>
/// <param name="Taken">Jumps with the share of runs that take them, from the cases of a `workload` block.</param>
/// <param name="Turns">Loop headers with the average iteration count from a `workload` block.</param>
public sealed record Hints(IReadOnlyList<int> Guessed, IReadOnlyList<int> Seldom, IReadOnlyList<(int At, int Bits)> Widths,
    IReadOnlyList<(int At, double Share)>? Taken = null, IReadOnlyList<(int At, double Turns)>? Turns = null) {
    public static readonly Hints None = new([], [], []);
}

/// <summary>What the back end knew of a function when it had written it, for <c>puckc facts</c>. It is kept where <see cref="Emitter.Keeps"/> asks for it.</summary>
/// <param name="Of">The function after the passes.</param>
/// <param name="Registers">How many registers, general and of vectors, hold values.</param>
/// <param name="Slots">The bytes below <c>rbp</c> where the slots of values without a register begin and end.</param>
/// <param name="Ways">The bytes of code that each operation of <paramref name="Of"/> became. One that became none, or part of another, is not in it.</param>
public sealed record Work(Function Of, int Registers, (int From, int To) Slots, IReadOnlyList<(Instr By, int From, int To)> Ways);

/// <summary>Emitted function code, unresolved relocations, Windows unwind data (<see langword="null"/> for frameless leaves), and frame size.</summary>
public sealed record FunctionCode(string Name, byte[] Code, List<Fixup> Fixups, byte[]? Unwind, int FrameBytes, IReadOnlyList<string> Callees) {
    /// <summary>Offsets of <c>ret</c> instructions after frame teardown, used by unwinders past the prologue.</summary>
    public IReadOnlyList<int> Epilogues { get; init; } = [];
    /// <summary>Loop-entry byte offsets and iteration limits, with <c>ulong.MaxValue</c> for unbounded loops.</summary>
    public IReadOnlyList<(int At, ulong Turns)> Loops { get; init; } = [];
    public Hints Hints { get; init; } = Hints.None;
    /// <summary>Required function alignment in bytes (64 when a short loop must fit one cache line, otherwise 16).</summary>
    public int Line { get; init; } = 16;
    /// <summary>Maps byte offsets in the function to statement starts in UTF-16 code units.</summary>
    public IReadOnlyList<(int At, int Statement)> Lines { get; init; } = [];
    /// <summary>Vector constants the code reads from read-only data, by table name; the linker places each name once, aligned to its size.</summary>
    public IReadOnlyDictionary<string, byte[]> Constants { get; init; } = new Dictionary<string, byte[]>();
    public Work? Work { get; init; }
}

/// <summary>
/// Emits a function prologue together with matching <c>UNWIND_INFO</c> (Microsoft x64 exception handling v1).
/// </summary>
/// <remarks>
/// Framed functions start with <c>push rbp; mov rbp, rsp</c> so frame-pointer walkers work, while unwind codes track
/// <c>rsp</c>, which remains constant throughout the body.
/// </remarks>
public sealed class Frame(Assembler a) {
    /// <summary>Rounds <paramref name="bytes"/> below <c>rbp</c> up to a 16-byte boundary; total <c>FrameBytes</c> adds saved <c>rbp</c> and return address.</summary>
    internal static int Aligned(long bytes) {
        var rounded = (bytes + 15) / 16 * 16;
        if (rounded > int.MaxValue - 16) {
            throw new Refusal("R008", $"Stack frame of {rounded + 16} bytes exceeds the x86-64 {int.MaxValue}-byte limit");
        }
        return (int)rounded;
    }

    /// <summary>Returns the memory operand for stack argument/result slot <paramref name="slot"/> (relative to <c>rbp</c> if incoming, <c>rsp</c> if outgoing).</summary>
    internal static Mem Argument(int slot, bool incoming) {
        var offset = (incoming ? 16 : 0) + 8L * slot;
        if (offset is < 0 or > int.MaxValue) {
            throw new Refusal("R008", $"Byte offset for stack slot {slot} is outside `0..=2147483647`");
        }
        return new(incoming ? Gpr.Rbp : Gpr.Rsp, (int)offset);
    }

    readonly List<(int At, int Slots, byte[] Bytes)> codes = [];
    public int PrologueSize { get; private set; }

    void Record(int operation, int info, params ushort[] more) =>
        codes.Add((a.Position, 1 + more.Length, [(byte)(info << 4 | operation), .. more.SelectMany(BitConverter.GetBytes)]));

    public void Push(Gpr r) {
        a.Push(r);
        Record(0, (int)r);
    }

    public void Link() {
        Push(Gpr.Rbp);
        a.Move(Gpr.Rbp, Gpr.Rsp);
    }

    /// <summary>
    /// Probes the stack at 4096-byte intervals before subtracting <paramref name="bytes"/> from <c>rsp</c> (spec/abi.md §1, like
    /// Windows <c>__chkstk</c>) to avoid skipping a guard page.
    /// </summary>
    public void Take(int bytes) {
        if (bytes == 0) {
            return;
        }
        const int Page = 4096;
        var pages = bytes / Page;
        if (pages is > 0 and <= 8) {
            for (var p = 1; p <= pages; p++) {
                a.Touch(new Mem(Gpr.Rsp, -p * Page));
            }
        } else if (pages > 8) {
            var again = a.NewLabel();
            a.Address(Gpr.R11, new Mem(Gpr.Rsp, -pages * Page));
            a.Move(Gpr.Rax, Gpr.Rsp);
            a.Bind(again, (ulong)pages);
            a.Arith(Alu.Sub, Gpr.Rax, Page);
            a.Touch(new Mem(Gpr.Rax, 0));
            a.Arith(Alu.Cmp, Gpr.Rax, Gpr.R11);
            a.Jump(Cc.NotEqual, again);
        }
        a.Arith(Alu.Sub, Gpr.Rsp, bytes);
        if (bytes <= 128) {
            Record(2, bytes / 8 - 1);
        } else if (bytes < 512 * 1024) {
            Record(1, 0, (ushort)(bytes / 8));
        } else {
            Record(1, 1, (ushort)(bytes & 0xFFFF), (ushort)(bytes >> 16));
        }
    }

    public void Save(Xmm r, int offset) {
        a.Op("movaps", 16, new Mem(Gpr.Rsp, offset), r);
        // UNWIND_CODE: SAVE_XMM128 scales by 16-byte slots; SAVE_XMM128_FAR stores raw bytes in two LE words.
        if (offset / 16 <= ushort.MaxValue) {
            Record(8, (int)r, (ushort)(offset / 16));
        } else {
            Record(9, (int)r, (ushort)offset, (ushort)(offset >> 16));
        }
    }

    public void End() => PrologueSize = a.Position;

    /// <summary>Builds <c>UNWIND_INFO</c> (version 1, no handler, unwind codes in reverse emission order, padded to 4-byte alignment).</summary>
    public byte[] Unwind(Func<int, int> place) {
        var count = codes.Sum(c => c.Slots);
        var bytes = new List<byte> { 1, checked((byte)place(PrologueSize)), checked((byte)count), 0 };
        foreach (var (at, _, code) in Enumerable.Reverse(codes)) {
            bytes.Add(checked((byte)place(at)));
            bytes.AddRange(code);
        }
        while (bytes.Count % 4 != 0) {
            bytes.Add(0);
        }
        return [.. bytes];
    }
}

/// <summary>Source or destination location for a <see cref="ParallelMove"/>.</summary>
public readonly record struct Spot(byte Kind, int Number, Mem Memory, ulong Constant) {
    public static Spot Of(Gpr r) => new(0, (int)r, default, 0);
    public static Spot Of(Xmm r) => new(1, (int)r, default, 0);
    public static Spot At(Mem m) => new(2, 0, m, 0);
    /// <summary>Returns the <see cref="Spot"/> for ABI location <paramref name="p"/> (incoming parameter/result or outgoing call argument/result).</summary>
    public static Spot Of(Place p, bool incoming) => p.Kind switch { PlaceKind.Gpr => Of((Gpr)p.Number), PlaceKind.Xmm => Of((Xmm)p.Number), PlaceKind.Stack => At(Frame.Argument(p.Number, incoming)) };
    public static Spot Const(ulong v) => new(3, 0, default, v);
    /// <summary>16-byte memory slot accessed with XMM moves.</summary>
    public static Spot AllOf(Mem m) => new(4, 0, m, 0);
    /// <summary>32-byte memory slot accessed with YMM moves.</summary>
    public static Spot WholeOf(Mem m) => new(6, 0, m, 0);
    /// <summary>Read-only effective address loaded via <c>lea</c>.</summary>
    public static Spot Where(Mem m) => new(5, 0, m, 0);
    public Gpr Gpr => (Gpr)Number;
    public Xmm Xmm => (Xmm)Number;
}

/// <summary>Registers that parallel moves may use beyond those they name, in the order they are tried, and a frame slot for the
/// moment none is free.</summary>
/// <remarks>
/// <see cref="Slot"/> holds, from its start, a borrowed general register (8 bytes), a general value held to break a cycle (8), a borrowed
/// vector register (32) and a vector value held to break a cycle (32). The emitter keeps <c>rax</c>, <c>r10</c> and <c>r11</c>, vector
/// registers 14 and 15 for itself, which <see cref="Kept"/> names.
/// </remarks>
public sealed record Spare(Gpr[] Staging, Gpr[] Cycles, Xmm[] VectorStaging, Xmm[] VectorCycles, Mem? Slot = null) {
    public static Spare Kept { get; } = new([Gpr.Rax, Gpr.R11, Gpr.R10], [Gpr.R10, Gpr.R11, Gpr.Rax], [Xmm.X14, Xmm.X15], [Xmm.X15, Xmm.X14]);
    public const int SlotBytes = 80;
    internal const int Borrowed = 0, Held = 8, BorrowedVector = 16, HeldVector = 48;
}

public static class ParallelMove {
    /// <summary>
    /// Emits simultaneous register/memory transfers without clobbering unread sources.
    /// </summary>
    /// <remarks>
    /// Breaks cycles and stages memory copies and wide constants through a register of <paramref name="spare"/> that no move names. A cycle of
    /// general registers with none free is broken by <c>xchg</c>, any other cycle by holding a value in <see cref="Spare.Slot"/>. Staging with
    /// none free saves one register of the class in the slot, uses it for the rest of the batch, and restores it at its end: one no move names
    /// if there is one, else one that no move still to come reads, writes or addresses (a value copied out already, or one that stays). Where every
    /// register is still to be read, one that the move being made does not name is saved for that move alone and restored after it. Before
    /// borrowing, a register that moves still to come only write stages with nothing saved: its value is dead.
    /// So at most one register of each class is borrowed at a time and one value of each class held. Never <c>push</c> or <c>pop</c> (an unwinder needs a
    /// constant <c>rsp</c>), never <c>xchg</c> with memory (it locks). Zeroing uses <c>xor</c> only when <paramref name="flagsDead"/> is true.
    /// </remarks>
    public static void Emit(Assembler a, IEnumerable<(Spot To, Spot From)> moves, bool flagsDead = false, Spare? spare = null) {
        spare ??= Spare.Kept;
        var all = moves.ToList();
        var pending = all.Where(m => m.To != m.From).ToList();
        // Registers a move names, as a place or in an address, stay off limits for the whole batch: a finished destination is as taken as an
        // unread source, and a value that stays where it is as either.
        var named = new HashSet<Spot>();
        foreach (var (to, from) in all) {
            foreach (var s in new[] { to, from }) {
                if (s.Kind is 0 or 1) {
                    named.Add(s);
                } else if (s.Kind is 2 or 4 or 5 or 6) {
                    // A symbol's address is rip-relative; its base is only a placeholder.
                    if (s.Memory.Symbol is null) named.Add(Spot.Of(s.Memory.Base));
                    if (s.Memory.Index is { } i) named.Add(Spot.Of(i));
                }
            }
        }
        if (spare.Slot is { } slot) {
            named.Add(Spot.Of(slot.Base));
            if (slot.Index is { } i) named.Add(Spot.Of(i));
        }
        Gpr? borrowed = null;
        Xmm? borrowedVector = null;
        // Borrowed for the move being made alone, and restored after it.
        Gpr? lent = null;
        Xmm? lentVector = null;
        bool Busy(Spot s) => named.Contains(s) || pending.Exists(m => m.To == s || m.From == s);
        (Spot To, Spot From)? current = null;
        static bool Mentions(Spot s, Spot r) => s == r || s.Kind is 2 or 4 or 5 or 6 && (s.Memory.Symbol is null && Spot.Of(s.Memory.Base) == r || s.Memory.Index is { } i && Spot.Of(i) == r);
        // Not named by the move being made, nor by the slot.
        bool Aside(Spot r) => !(spare.Slot is { } at && (Spot.Of(at.Base) == r || at.Index is { } i && Spot.Of(i) == r)) && !(current is { } c && (Mentions(c.To, r) || Mentions(c.From, r)));
        // Free to borrow for the rest of the batch: no move still to come, nor the one being made, nor the slot names it.
        bool Done(Spot r) => Aside(r) && !pending.Exists(m => Mentions(m.To, r) || Mentions(m.From, r));
        // A register that moves still to come only write holds nothing the batch needs: it stages with nothing saved, as when every general
        // register takes a parameter and a parameter on the stack goes to a slot.
        bool Dead(Spot r) => Aside(r) && pending.Exists(m => m.To == r) && !pending.Exists(m => Mentions(m.From, r) || m.To != r && Mentions(m.To, r));
        Gpr General(Gpr[] order) {
            foreach (var r in order) {
                if (!Busy(Spot.Of(r))) return r;
            }
            if ((borrowed ?? lent) is { } b) return b;
            foreach (var r in Enum.GetValues<Gpr>()) {
                if (r != Gpr.Rsp && Dead(Spot.Of(r))) return r;
            }
            var slot = spare.Slot ?? throw new InvalidOperationException("parallel moves need a register and no slot was given");
            var others = Enum.GetValues<Gpr>().Where(r => r != Gpr.Rsp).ToList();
            foreach (var r in others.Where(r => !Busy(Spot.Of(r))).Concat(others.Where(r => Done(Spot.Of(r)))).Take(1)) borrowed = r;
            lent = borrowed is null ? others.First(r => Aside(Spot.Of(r))) : null;
            var taken = borrowed ?? lent!.Value;
            a.Store(slot, taken, 8);
            return taken;
        }
        Xmm Vector(Xmm[] order) {
            foreach (var x in order) {
                if (!Busy(Spot.Of(x))) return x;
            }
            if ((borrowedVector ?? lentVector) is { } b) return b;
            for (var x = 0; x < 16; x++) {
                if (Dead(Spot.Of((Xmm)x))) return (Xmm)x;
            }
            var slot = spare.Slot ?? throw new InvalidOperationException("parallel moves need a vector register and no slot was given");
            var vectors = Enumerable.Range(0, 16).Select(x => (Xmm)x).ToList();
            foreach (var x in vectors.Where(x => !Busy(Spot.Of(x))).Concat(vectors.Where(x => Done(Spot.Of(x)))).Take(1)) borrowedVector = x;
            lentVector = borrowedVector is null ? vectors.First(x => Aside(Spot.Of(x))) : null;
            var taken = borrowedVector ?? lentVector!.Value;
            Save(a, slot with { Disp = slot.Disp + Spare.BorrowedVector }, taken, true);
            return taken;
        }
        // Makes one move, and gives back what was lent for it.
        void Make(Spot to, Spot from, bool dead) {
            current = (to, from);
            One(a, to, from, () => General(spare.Staging), () => Vector(spare.VectorStaging), dead);
            if (lent is { } g) a.Load(g, spare.Slot!.Value);
            if (lentVector is { } v) Save(a, spare.Slot!.Value with { Disp = spare.Slot.Value.Disp + Spare.BorrowedVector }, v, false);
            (current, lent, lentVector) = (null, null, null);
        }
        while (pending.Count > 0) {
            var ready = pending.FindIndex(m => pending.All(o => o.From != m.To));
            if (ready >= 0) {
                var (to, from) = pending[ready];
                pending.RemoveAt(ready);
                Make(to, from, flagsDead);
                continue;
            }
            var held = pending[0].To;
            var vector = held.Kind is 1 or 4 or 6;
            Spot? hold = vector ? spare.VectorCycles.Where(x => !Busy(Spot.Of(x))).Select(x => (Spot?)Spot.Of(x)).FirstOrDefault()
                : spare.Cycles.Where(r => !Busy(Spot.Of(r))).Select(r => (Spot?)Spot.Of(r)).FirstOrDefault();
            if (hold is null && held.Kind == 0 && pending[0].From.Kind == 0) {
                // A cycle of general registers with none free: swap the two, and whatever read either now reads the other.
                var (x, y) = (held, pending[0].From);
                a.Op("xchg", 8, y.Gpr, x.Gpr);
                pending.RemoveAt(0);
                for (var i = 0; i < pending.Count; i++) {
                    pending[i] = (pending[i].To, pending[i].From == x ? y : pending[i].From == y ? x : pending[i].From);
                }
                continue;
            }
            if (hold is null) {
                var room = spare.Slot ?? throw new InvalidOperationException("parallel moves need a register to break a cycle and no slot was given");
                hold = !vector ? Spot.At(room with { Disp = room.Disp + Spare.Held })
                    : held.Kind == 4 || held.Kind == 1 && !a.Wide ? Spot.AllOf(room with { Disp = room.Disp + Spare.HeldVector }) : Spot.WholeOf(room with { Disp = room.Disp + Spare.HeldVector });
            }
            Make(hold.Value, held, false);
            for (var i = 0; i < pending.Count; i++) {
                if (pending[i].From == held) {
                    pending[i] = (pending[i].To, hold.Value);
                }
            }
        }
        if (borrowed is { } g) {
            a.Load(g, spare.Slot!.Value);
        }
        if (borrowedVector is { } v) {
            Save(a, spare.Slot!.Value with { Disp = spare.Slot.Value.Disp + Spare.BorrowedVector }, v, false);
        }
    }

    /// <summary>Stores or loads a whole vector register: 32 bytes in wide mode, 16 otherwise.</summary>
    static void Save(Assembler a, Mem m, Xmm x, bool store) {
        if (a.Wide && store) a.Op("movupd", 32, m, x);
        else if (a.Wide) a.Op("movupd", 32, x, m);
        else if (store) a.Op("movups", 16, m, x);
        else a.Op("movups", 16, x, m);
    }

    static void One(Assembler a, Spot to, Spot from, Func<Gpr> staging, Func<Xmm> vectors, bool flagsDead = false) {
        switch (to.Kind, from.Kind) {
            case (0, 0): a.Move(to.Gpr, from.Gpr); break;
            case (0, 2): a.Load(to.Gpr, from.Memory); break;
            case (0, 3) when flagsDead && from.Constant == 0: a.Zero(to.Gpr); break;
            case (0, 3): a.Move(to.Gpr, from.Constant); break;
            case (0, 1): a.Move(to.Gpr, from.Xmm); break;
            case (0, 5): a.Address(to.Gpr, from.Memory); break;
            case (1, 1): a.Move(to.Xmm, from.Xmm); break;
            case (1, 2): a.Load(to.Xmm, from.Memory); break;
            case (1, 0): a.Move(to.Xmm, from.Gpr); break;
            case (1, 3):
                var through = staging();
                a.Move(through, from.Constant);
                a.Move(to.Xmm, through);
                break;
            case (1, 4): a.Op("movups", 16, to.Xmm, from.Memory); break;
            case (4, 1): a.Op("movups", 16, to.Memory, from.Xmm); break;
            case (4, 4):
                var pair = vectors();
                a.Op("movups", 16, pair, from.Memory);
                a.Op("movups", 16, to.Memory, pair);
                break;
            case (1, 6): a.Op("movupd", 32, to.Xmm, from.Memory); break;
            case (6, 1): a.Op("movupd", 32, to.Memory, from.Xmm); break;
            case (6, 6):
                var whole = vectors();
                a.Op("movupd", 32, whole, from.Memory);
                a.Op("movupd", 32, to.Memory, whole);
                break;
            case (2, 0): a.Store(to.Memory, from.Gpr, 8); break;
            case (2, 1): a.Store(to.Memory, from.Xmm); break;
            case (2, 2):
                var word = staging();
                a.Load(word, from.Memory);
                a.Store(to.Memory, word, 8);
                break;
            case (2, 5):
                var address = staging();
                a.Address(address, from.Memory);
                a.Store(to.Memory, address, 8);
                break;
            case (2, 3) when (long)from.Constant is >= int.MinValue and <= int.MaxValue:
                a.Store(to.Memory, (int)(long)from.Constant, 8);
                break;
            case (2, 3):
                var constant = staging();
                a.Move(constant, from.Constant);
                a.Store(to.Memory, constant, 8);
                break;
            // A vector value held in a slot to break a cycle, read as the register would be: movd's 4 bytes, or 16 of a whole.
            case (0, 4) or (0, 6): a.Load(to.Gpr, from.Memory, 4, false); break;
            case (2, 4) or (2, 6):
                var low = staging();
                a.Load(low, from.Memory, 4, false);
                a.Store(to.Memory, low, 4);
                break;
            case (4, 6):
                var half = vectors();
                a.Op("movups", 16, half, from.Memory);
                a.Op("movups", 16, to.Memory, half);
                break;
            default:
                throw new InvalidOperationException($"no parallel move from a spot of kind {from.Kind} to one of kind {to.Kind}");
        }
    }
}

/// <summary>Where a value lives: in a register, those of vectors from <see cref="Emitter.Vectors"/> on, or in a slot of 8 bytes, or the highest of several.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct Home(bool InRegister, int Number);

/// <summary>Machine code of functions, by <c>src/compiler/emitter.puck</c>.</summary>
public static class Emitter {
    /// <summary>In a mask of registers, and among their numbers, the first of those for vectors.</summary>
    public const int Vectors = 16;

    /// <summary>What a law asks of an operation besides what its instructions do: registers held while it reads and while it writes, and, by a bit each, the operands and the results that are to be in a register.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public readonly record struct More(uint Reading = 0, uint Writing = 0, uint Uses = 0, uint Defines = 0);
    /// <summary>For the laws: what each operation is asked besides.</summary>
    public static readonly AsyncLocal<Func<Operation, More>?> Asked = new();
    /// <summary>For the laws: the registers that values may have.</summary>
    public static readonly AsyncLocal<uint?> Allowed = new();
    /// <summary>For the laws: receives each function that code was made of.</summary>
    public static readonly AsyncLocal<Action<Emitted>?> Watch = new();
    /// <summary>Whether each function keeps its <see cref="FunctionCode.Work"/>.</summary>
    internal static readonly AsyncLocal<bool> Keeps = new();

    /// <summary>A function as its code was made: its operations in the order of the code, and for each the registers that it may write besides those of its results.</summary>
    /// <param name="Spans">The bytes that an operation became, also those behind <paramref name="Body"/>. A jump that a comparison took over counts for that.</param>
    /// <param name="Rounds">How often places were chosen before each reload had a register.</param>
    public sealed record Emitted(MachineFunction Function, IReadOnlyList<Operation> Operations, FunctionCode Code, Home[] Homes, uint Saved, uint[] Takes, IReadOnlyList<(int Op, int From, int To)> Spans, int Body, int Rounds, int Loaded, int Stored);

    [StructLayout(LayoutKind.Sequential)]
    struct Given { public int Temps, Reloads, Count; public uint Free; }
    [StructLayout(LayoutKind.Sequential)]
    struct Reload { public int Value, Register; public bool Before, After; }
    /// <summary><c>Machine.Step</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Asks { public int First, Defines, Uses, Label; public uint Reading, Writing, Named; public byte What, Traits, Temps, VectorTemps; }
    [StructLayout(LayoutKind.Sequential)]
    struct Fix { public int At, Next, Symbol, Past, Called; }
    [StructLayout(LayoutKind.Sequential)]
    struct Told { public int At; public Mark Mark; public ulong Number; }
    enum Mark : byte { Begin, End, Loop, Seldom, Guessed, Taken, Untaken, Usual, Width, Leave, Aside }

    public static FunctionCode Emit(MachineFunction f) {
        var own = new Handing(f);
        More[] more = Asked.Value is { } asked ? [.. f.Operations.Select(asked)] : [];
        return Front.Emitted(own, [.. f.Buffers.Select(b => (uint)b)], more, f.Labels, f.OutgoingSlots, f.Ordered, Allowed.Value ?? uint.MaxValue, (in Front.Emission m) => Read(f, own, m));
    }

    static FunctionCode Read(MachineFunction f, Handing own, in Front.Emission m) {
        var order = m.Choice.Order.Of<int>();
        var ops = m.Operations.Of<Handing.Step>().ToArray();
        if (order.Length > 0) ops = Array.ConvertAll(order.ToArray(), i => ops[i]);
        Operation? Was(int at) => ops[at].Origin < f.Operations.Count ? f.Operations[(int)ops[at].Origin] : null;
        if (m.Code.Fault == 3) throw new Refusal("R008", $"Stack frame of {m.Code.Frame} bytes exceeds the x86-64 {int.MaxValue}-byte limit");
        if (m.Code.Fault != 0) {
            string At(int step) => $"operation {step} ({(step < ops.Length ? (Code)ops[step].Code : "")})";
            throw new InvalidOperationException($"{f.Name}: " + (m.Code.Fault, m.Choice.Fault) switch {
                (1, _) or (2, 1) => "no memory to make its code in", (2, 2) => $"{At(m.Choice.Step)} has no register free for a temp", (2, 3) => $"{At(m.Choice.Step)} holds every register a reload could take",
                (2, _) => $"after {m.Choice.Rounds} rounds some reload still has no register", (5, _) => $"{At(m.Code.Step)} takes more registers for itself than it asked for", _ => $"no instruction is what {m.Code.Wrong} asks for",
            });
        }
        var (loops, guessed, seldom, widths) = (new List<(int, ulong)>(), new List<int>(), new List<int>(), new List<(int, int)>());
        var (taken, usual, leaves, lines) = (new List<(int, double)>(), new List<(int, double)>(), new List<int>(), new List<(int, int)>());
        var (spans, begun, aside) = (new List<(int Op, int From, int To)>(), 0, -1);
        foreach (var t in m.Code.Told.Of<Told>()[..(int)m.Code.ToldCount]) {
            switch (t.Mark) {
                case Mark.Begin:
                    begun = t.At;
                    if (ops[(int)t.Number].At is > 0 and var said) lines.Add((t.At, said));
                    break;
                case Mark.Aside: aside = t.At; break;
                // What stands behind the function has an end of its own, before that of the operation.
                case Mark.End:
                    spans.Add(((int)t.Number, aside >= 0 ? aside : begun, t.At));
                    aside = -1;
                    break;
                case Mark.Loop: loops.Add((t.At, t.Number)); break;
                case Mark.Seldom: seldom.Add(t.At); break;
                case Mark.Guessed: guessed.Add(t.At); break;
                case Mark.Taken when Handing.Shared(ops[(int)t.Number].Share) is { } holds: taken.Add((t.At, 1 - holds)); break;
                case Mark.Untaken when Handing.Shared(ops[(int)t.Number].Share) is { } share: taken.Add((t.At, share)); break;
                case Mark.Usual when Was((int)t.Number)?.Usual is { } turns: usual.Add((t.At, turns)); break;
                case Mark.Width: widths.Add((t.At, (int)t.Number)); break;
                case Mark.Leave: leaves.Add(t.At); break;
            }
        }
        var fixes = m.Code.Fixups.Of<Fix>()[..(int)m.Code.FixupCount];
        var (fixups, callees) = (new List<Fixup>(), new List<string>());
        foreach (var x in fixes) {
            fixups.Add(new(x.At, x.Next, own.Symbols[x.Symbol], x.Past));
            if (x.Called != 0) callees.Add(own.Symbols[x.Symbol].Name);
        }
        var homes = m.Choice.Homes.Of<Home>();
        var saved = m.Choice.Saved;
        var made = new FunctionCode(f.Name, m.Code.Bytes.Of<byte>().ToArray(), fixups, m.Code.Unwind.Length == 0 ? null : m.Code.Unwind.Of<byte>().ToArray(), (int)m.Code.Frame, callees) {
            Epilogues = leaves, Loops = loops, Hints = new(guessed, seldom, widths, taken, usual), Line = m.Code.Line, Lines = lines, Constants = f.Constants,
        };
        if (Keeps.Value) {
            var below = 8 * System.Numerics.BitOperations.PopCount(saved);
            made = made with {
                Work = new(f.Of!, homes.ToArray().Where(h => h.InRegister).Distinct().Count(), (below, below + 8 * m.Choice.Slots), [.. spans.Where(x => x.To > x.From && Was(x.Op)?.By is not null).Select(x => (Was(x.Op)!.By!, x.From, x.To))]),
            };
        }
        if (Watch.Value is { } watch) {
            var given = m.Choice.Given.Of<Given>();
            var steps = m.Steps.Of<Asks>();
            var reloads = m.Choice.Reloads.Of<Reload>();
            var temps = m.Choice.Temps.Of<int>();
            var (takes, loaded, stored) = (new uint[ops.Length], 0, 0);
            for (var i = 0; i < ops.Length; i++) {
                var (g, s) = (given[i], steps[i]);
                takes[i] = s.Reading | s.Writing | g.Free;
                foreach (var t in temps.Slice(g.Temps, s.Temps + s.VectorTemps)) takes[i] |= 1u << t;
                foreach (var r in reloads.Slice(g.Reloads, g.Count)) {
                    takes[i] |= 1u << r.Register;
                    if (r.Before) loaded++;
                    if (r.After) stored++;
                }
            }
            var operands = m.Operands.Of<Handing.Operand>();
            var read = new Operation[ops.Length];
            for (var i = 0; i < read.Length; i++) read[i] = Handing.Read(f, ops[i], operands);
            watch(new(f, read, made, homes.ToArray(), saved, takes, spans, m.Code.Body, m.Choice.Rounds, loaded, stored));
        }
        return made;
    }
}
