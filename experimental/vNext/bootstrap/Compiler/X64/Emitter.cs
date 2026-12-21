using System.Diagnostics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler.X64;

/// <summary>Byte offsets that <see cref="Cost"/> needs to estimate a function's time.</summary>
/// <param name="Guessed">Branches that the program's own data decides, so that the processor may mispredict them.</param>
/// <param name="Seldom">Starts of code that seldom runs.</param>
/// <param name="Widths">Instructions whose time their operands set, each with the usual bits that do: a division's quotient, the set bits of a
/// deposit's or extract's mask (<see cref="Core.Sized"/>).</param>
/// <param name="Taken">Jumps with the share of runs that take them, from the cases of a `usual` block.</param>
/// <param name="Turns">Loop headers with the average iteration count from a `usual` block.</param>
public sealed record Hints(IReadOnlyList<int> Guessed, IReadOnlyList<int> Seldom, IReadOnlyList<(int At, int Bits)> Widths,
    IReadOnlyList<(int At, double Share)>? Taken = null, IReadOnlyList<(int At, double Turns)>? Turns = null) {
    public static readonly Hints None = new([], [], []);
}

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
        a.SaveAligned(new Mem(Gpr.Rsp, offset), r);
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
                a.Exchange(x.Gpr, y.Gpr);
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
        if (a.Wide && store) a.StoreWhole(m, x);
        else if (a.Wide) a.LoadWhole(x, m);
        else if (store) a.StoreAll(m, x);
        else a.LoadAll(x, m);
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
            case (1, 4): a.LoadAll(to.Xmm, from.Memory); break;
            case (4, 1): a.StoreAll(to.Memory, from.Xmm); break;
            case (4, 4):
                var pair = vectors();
                a.LoadAll(pair, from.Memory);
                a.StoreAll(to.Memory, pair);
                break;
            case (1, 6): a.LoadWhole(to.Xmm, from.Memory); break;
            case (6, 1): a.StoreWhole(to.Memory, from.Xmm); break;
            case (6, 6):
                var whole = vectors();
                a.LoadWhole(whole, from.Memory);
                a.StoreWhole(to.Memory, whole);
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
                a.LoadAll(half, from.Memory);
                a.StoreAll(to.Memory, half);
                break;
            default:
                throw new InvalidOperationException($"no parallel move from a spot of kind {from.Kind} to one of kind {to.Kind}");
        }
    }
}

/// <summary>
/// Lowers allocated <see cref="MachineFunction"/> operations to x86-64 machine code.
/// </summary>
/// <remarks>
/// Reserves <c>rax</c>, <c>r10</c>, <c>r11</c>, <c>xmm14</c>, and <c>xmm15</c> as scratch registers, plus <c>rdx</c> for
/// operations whose <see cref="Demands"/> name it. Fixed-point products use up to 128 bits before rounding to nearest even
/// and saturating where needed (spec/arithmetic.md).
/// </remarks>
public sealed partial class Emitter {
    const Gpr Rax = Gpr.Rax, R10 = Gpr.R10, R11 = Gpr.R11;
    const ulong MaxFixed = long.MaxValue;

    readonly Assembler a;
    readonly MachineFunction f;
    readonly Allocator.Result homes;
    readonly Label[] labels;
    readonly List<Action> cold = [];
    readonly List<string> callees = [];
    readonly int[] buffers;
    readonly int frame;
    readonly bool framed;
    readonly Frame prologue;
    readonly List<int> epilogues = [];
    readonly List<(int At, int Statement)> lines = [];
    /// <summary>Operation currently being emitted, holding memory-operand base and index registers in <see cref="Operation.Uses"/>.</summary>
    Operation now = null!;
    /// <summary>The index of <see cref="now"/> in the operations, and the byte ranges each operation emitted, for <see cref="Watch"/>.</summary>
    int doing;
    readonly List<(int Op, int From, int To)> spans = [];
    /// <summary>
    /// Returns <c>rdx</c> only when <see cref="Demands"/> guarantees no live value occupies it: what the allocator saw for this operation, not
    /// an operation the emitter made of it.
    /// </summary>
    Gpr Rdx => Demands(f.Operations[doing]).Holds(Gpr.Rdx) ? Gpr.Rdx : throw new InvalidOperationException($"{now.Code} writes rdx, where a value may live; name it in {nameof(Demands)}");
    /// <summary>The operation's <paramref name="k"/>th general temp, as <see cref="Demand.Temps"/> asked for.</summary>
    Gpr Temp(int k) => (Gpr)homes.Temps[doing][k];
    /// <summary>The operation's <paramref name="k"/>th vector temp, as <see cref="Demand.VectorTemps"/> asked for.</summary>
    Xmm VectorTemp(int k) => (Xmm)homes.Temps[doing][Demands(f.Operations[doing]).Temps + k];
    /// <summary>Reachability mask over <see cref="MachineFunction.Operations"/> computed by <see cref="Reached"/>.</summary>
    bool[] reached = [];
    /// <summary>Where a jump really goes, past labels, self-copies and other jumps. The function itself is never changed.</summary>
    readonly Dictionary<Operation, int> goes = new(ReferenceEqualityComparer.Instance);
    /// <summary>The labels some reached branch still goes to, after <see cref="goes"/>.</summary>
    readonly HashSet<int> targets = [];

    int To(Operation o) => goes.TryGetValue(o, out var label) ? label : o.Number;

    Emitter(MachineFunction f, bool needsFrame) {
        this.f = f;
        a = new Assembler { Wide = f.Slots.Contains(4) };
        homes = Allocator.Allocate(f);
        labels = [.. Enumerable.Range(0, f.Labels).Select(_ => a.NewLabel())];
        prologue = new Frame(a);
        long below = 8L * (homes.Saved.Length + (long)homes.Slots);
        buffers = new int[f.Buffers.Count];
        for (var i = 0; i < buffers.Length; i++) {
            // Each buffer size is already 16-byte aligned; accumulate in 64-bit before narrowing.
            buffers[i] = Frame.Aligned(below + f.Buffers[i]);
            below = buffers[i];
        }
        frame = Frame.Aligned(below + 8L * f.OutgoingSlots) - 8 * homes.Saved.Length;
        framed = needsFrame || f.MakesCalls || below > 0;
    }

    public static FunctionCode Emit(MachineFunction f) {
        var stacked = f.Operations.Any(o => o.Code is Code.Parameters or Code.Return && o.Call!.Arguments.Concat(o.Call.Results).Any(p => p.Kind == PlaceKind.Stack));
        // The allocator may reorder the operations, so emission works on lists of its own and the function stays as it was given.
        if (!Twice.Value) {
            return new Emitter(f.Copy(), stacked).Run();
        }
        var before = Described(f);
        var once = new Emitter(f.Copy(), stacked).Run();
        if (Described(f) != before) {
            var after = Described(f);
            var at = 0;
            while (at < before.Length && at < after.Length && before[at] == after[at]) {
                at++;
            }
            throw new InvalidOperationException($"Emitting `{f.Name}` changed the function it was given: ...{before[Math.Max(0, at - 300)..Math.Min(before.Length, at + 120)]} | became ...{after[at..Math.Min(after.Length, at + 120)]}");
        }
        if (!new Emitter(f.Copy(), stacked).Run().Code.AsSpan().SequenceEqual(once.Code)) {
            throw new InvalidOperationException($"Emitting `{f.Name}` twice gave other bytes.");
        }
        Interlocked.Increment(ref twice);
        return once;
    }

    /// <summary>For tests: emits each function twice and compares the output and input state to confirm emission does not mutate its input.</summary>
    public static readonly AsyncLocal<bool> Twice = new();
    /// <summary>For tests: receives each emitted function, its register assignments, and the byte ranges emitted per operation.</summary>
    public static readonly AsyncLocal<Action<Emitted>?> Watch = new();

    /// <summary>A function as emitted: the operations in the order emitted, their homes, the code, and for each operation the byte
    /// ranges it emitted (<see cref="Spans"/> index <see cref="MachineFunction.Operations"/> of <see cref="Function"/>; cold fragments
    /// count for the operation that deferred them, and a jump folded into a compare counts for the compare).</summary>
    public sealed record Emitted(MachineFunction Function, Allocator.Result Homes, FunctionCode Code, IReadOnlyList<(int Op, int From, int To)> Spans, int Body);
    static int twice;
    public static int EmittedTwice => twice;

    /// <summary>Writes out every public value reachable from <paramref name="value"/>, a few levels deep, to tell a change apart.</summary>
    static string Described(object value) {
        var text = new System.Text.StringBuilder();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        void Go(object? x, int depth) {
            if (x is null || x is string || x.GetType().IsPrimitive || x.GetType().IsEnum || x is decimal or System.Numerics.BigInteger) {
                text.Append(x).Append(';');
                return;
            }
            if (depth == 0 || !x.GetType().IsValueType && !seen.Add(x)) {
                text.Append('^');
                return;
            }
            if (x is System.Collections.IEnumerable all) {
                text.Append('[');
                foreach (var item in all) {
                    Go(item, depth - 1);
                }
                text.Append(']');
                return;
            }
            foreach (var p in x.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)) {
                if (p.GetIndexParameters().Length == 0) {
                    text.Append(p.Name).Append('=');
                    Go(p.GetValue(x), depth - 1);
                }
            }
            foreach (var field in x.GetType().GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)) {
                text.Append(field.Name).Append('=');
                Go(field.GetValue(x), depth - 1);
            }
        }
        Go(value, 6);
        return text.ToString();
    }

    FunctionCode Run() {
        if (framed) {
            prologue.Link();
            foreach (var r in homes.Saved) {
                prologue.Push(r);
            }
            prologue.Take(frame);
            prologue.End();
        }
        reached = Reached();
        for (var i = 0; i < f.Operations.Count; i++) {
            if (!reached[i]) {
                continue;
            }
            var o = f.Operations[i];
            lines.Add((a.Position, o.At));
            var (start, was) = (a.Position, doing = i);
            var reloads = homes.Reloads.GetValueOrDefault(i);
            if (reloads is not null) {
                ParallelMove.Emit(a, reloads.Where(r => r.Before).Select(r => (Given(r), Kept(r.Value))));
                moved = reloads.ToDictionary(r => r.Value, r => r.Register);
            }
            if (o.Code == Code.Jump) {
                if (!Follows(i, To(o))) {
                    a.Jump(labels[To(o)]);
                }
            } else if (o is { Code: Code.JumpUnless } && o.Kind != Kind.Float32 && Next(i) is var j && f.Operations[j] is { Code: Code.Jump } other && To(other) is var there && (Follows(j, To(o)) || a.Bound(labels[there]))
                && !Skipped(i, j)) {
                // Branch directly to `there` when true. Keep a second jump if the false target does not follow.
                a.Jump(Tested(now = o), labels[there], o.Guessed, 1 - o.Taken);
                if (!Follows(j, To(o))) {
                    a.Jump(labels[To(o)]);
                }
                i = j;
            } else {
                now = o;
                Mark(o, false);
                One(o);
                // One may leave now at an operation of its own making, which the allocator never saw.
                Mark(o, true);
            }
            if (reloads is not null) {
                moved = null;
                ParallelMove.Emit(a, reloads.Where(r => r.After).Select(r => (Kept(r.Value), Given(r))));
            }
            spans.Add((was, start, a.Position));
        }
        var body = a.Position;
        a.Seldom = true;
        foreach (var c in cold) {
            c();
        }
        var (code, fixups, place) = a.Finish();
        var made = new FunctionCode(f.Name, code, fixups, framed ? prologue.Unwind(place) : null, framed ? 16 + 8 * homes.Saved.Length + frame : 8, callees) {
            Epilogues = [.. epilogues.Select(place)], Loops = a.Loops, Hints = a.Hints, Line = a.Line, Lines = [.. lines.Where(l => l.Statement > 0).Select(l => (place(l.At), l.Statement))],
            Constants = f.Constants,
        };
        Watch.Value?.Invoke(new Emitted(f, homes, made, [.. spans.Select(x => (x.Op, place(x.From), place(x.To)))], place(body)));
        return made;
    }

    /// <summary>Tests for a label or moves between identical homes. A loop label can still require alignment padding.</summary>
    bool Nothing(Operation o) => o.Code == Code.Label || o.Code == Code.Moves && o.Defines.Zip(o.Uses).All(m => m.Second.IsRegister && homes.Homes[m.First] == HomeOf(m.Second));

    /// <summary>Tests whether a label between <paramref name="i"/> and <paramref name="j"/> is still a branch's target, so it must be bound
    /// where the jump at <paramref name="j"/> stands (a jump to itself is one).</summary>
    bool Skipped(int i, int j) {
        for (var k = i + 1; k < j; k++) {
            if (f.Operations[k] is { Code: Code.Label } label && targets.Contains(label.Number)) {
                return true;
            }
        }
        return false;
    }

    /// <summary>Skips labels and self-copies after a conditional jump. Its fall-through path must contain a real operation.</summary>
    int Next(int i) {
        for (i++; Nothing(f.Operations[i]); i++) { }
        return i;
    }

    /// <summary>Retargets branches through labels, self-copies and unconditional jumps, then marks reachable operations.</summary>
    bool[] Reached() {
        var ops = f.Operations;
        var at = new int[f.Labels];
        for (var i = 0; i < ops.Count; i++) {
            if (ops[i].Code == Code.Label) {
                at[ops[i].Number] = i;
            }
        }
        for (var i = 0; i < ops.Count; i++) {
            if (ops[i].Code is Code.Jump or Code.JumpUnless or Code.Turn) {
                var to = To(ops[i]);
                for (var hops = 0; hops <= f.Labels; hops++) {
                    var j = at[to];
                    while (Nothing(ops[j])) {
                        j++;
                    }
                    if (ops[j].Code != Code.Jump) {
                        break;
                    }
                    to = To(ops[j]);
                }
                if (to != ops[i].Number) {
                    goes[ops[i]] = to;
                }
            }
        }
        var reached = new bool[ops.Count];
        var waiting = new Stack<int>([0]);
        while (waiting.TryPop(out var i)) {
            for (; i < ops.Count && !reached[i]; i++) {
                reached[i] = true;
                if (ops[i].Code is Code.Jump or Code.JumpUnless or Code.Turn) {
                    targets.Add(To(ops[i]));
                    waiting.Push(at[To(ops[i])]);
                }
                if (ops[i].Code is Code.Jump or Code.Return or Code.Fault) {
                    break;
                }
            }
        }
        return reached;
    }

    /// <summary>Tests whether <paramref name="label"/> follows <paramref name="i"/> ignoring unreachable operations, labels and self-copies.</summary>
    bool Follows(int i, int label) {
        for (i++; i < f.Operations.Count; i++) {
            if (f.Operations[i].Code == Code.Label && f.Operations[i].Number == label) {
                return true;
            }
            if (reached[i] && !Nothing(f.Operations[i])) {
                return false;
            }
        }
        return false;
    }

    void Epilogue() {
        if (a.Wide) {
            a.ClearUppers();
        }
        if (framed) {
            if (frame > 0) {
                a.Arith(Alu.Add, Gpr.Rsp, frame);
            }
            foreach (var r in homes.Saved.Reverse()) {
                a.Pop(r);
            }
            a.Pop(Gpr.Rbp);
            epilogues.Add(a.Position);
        }
        a.Return();
    }

    /// <summary>Defers emission of a cold fragment until after the main function body.</summary>
    void Later(Action code) {
        var (o, i, m) = (now, doing, moved);
        cold.Add(() => {
            (now, doing, moved) = (o, i, m);
            var start = a.Position;
            code();
            moved = null;
            spans.Add((i, start, a.Position));
        });
    }

    /// <summary>
    /// What <paramref name="o"/> asks of physical registers beyond its operands' homes and the scratch kept for every operation. Call clobbers
    /// are handled separately.
    /// </summary>
    public static Demand Demands(Operation o) {
        var d = Declared(o);
        return Asked.Value?.Invoke(o) is { } more && more != Demand.None
            ? new(d.Read | more.Read, d.Written | more.Written, d.Clobbered | more.Clobbered, d.Temps + more.Temps, d.VectorTemps + more.VectorTemps,
                d.Late is null ? more.Late : more.Late is null ? d.Late : [.. Enumerable.Range(0, Math.Max(d.Late.Length, more.Late.Length)).Select(k => d.Late.ElementAtOrDefault(k) | more.Late.ElementAtOrDefault(k))],
                d.Inputs | more.Inputs, d.Outputs | more.Outputs)
            : d;
    }

    /// <summary>
    /// For tests: extra register demands beyond what each operation's form declares. The emitter fills every register so requested with a sentinel
    /// at the requested phases, exposing any live value the allocator left there.
    /// </summary>
    public static readonly AsyncLocal<Func<Operation, Demand>?> Asked = new();

    /// <summary>Overwrites what <see cref="Asked"/> holds for <paramref name="o"/>, the operation being emitted: before it what is held at its read, after it what is held at its definition.</summary>
    void Mark(Operation o, bool after) {
        if (Asked.Value?.Invoke(o) is not { } more || more == Demand.None) {
            return;
        }
        var d = Declared(o);
        var held = after ? more.Written | more.Clobbered : more.Read | more.Clobbered;
        const ulong mark = 0x5EED_DEAD_BEEF_F00D;
        for (var left = held; left != 0; left &= left - 1) {
            var bit = System.Numerics.BitOperations.TrailingZeroCount(left);
            if (bit < Demand.Vectors) {
                a.Move((Gpr)bit, mark);
            } else {
                a.Ones((Xmm)(bit - Demand.Vectors));
            }
        }
        if (after || !homes.Temps.TryGetValue(doing, out var temps)) {
            return;
        }
        for (var k = d.Temps; k < d.Temps + more.Temps; k++) {
            a.Move((Gpr)temps[k], mark);
        }
        for (var k = d.Temps + more.Temps + d.VectorTemps; k < temps.Length; k++) {
            a.Ones((Xmm)temps[k]);
        }
    }

    /// <summary>Registers the forms not yet given temps take for themselves (<see cref="Spare.Kept"/>, <c>Into</c>'s staging and the rest).</summary>
    public static readonly ulong Scratch = Demand.Of(Rax, R10, R11) | Demand.Bit(Xmm.X14) | Demand.Bit(Xmm.X15);

    static Demand Declared(Operation o) {
        var d = Formed(o);
        // Copies, calls, returns and parameters stage through what the allocator left free (Allocator.Result.Free), the forms below through
        // their temps (Fresh); the rest still use Scratch.
        return o.Code is Code.Label or Code.Jump or Code.Turn or Code.Moves or Code.Parameters or Code.Return or Code.Call or Code.Carry or Code.MultiplyWide
            or Code.Accumulate or Code.Load or Code.Store or Code.Update or Code.Address or Code.MultiplyCarryless or Code.Deposit or Code.Extract or Code.Checksum or Code.Packed
            || Plain(o) || Compares(o) || Counted(o) || Summed(o) || Narrowed(o) || Chosen(o) ? d : d with { Clobbered = d.Clobbered | Scratch };
    }

    /// <summary>Integer comparisons and branches on them that <see cref="Compared"/> emits with temps (<see cref="Comparison"/>).</summary>
    static bool Compares(Operation o) => o.Code is Code.Compare or Code.JumpUnless && o.Kind != Kind.Float32 && !Selector.Wide(o.Compares);

    /// <summary>
    /// What <see cref="Compared"/> takes: the values an instruction with no memory form for them reads in registers, a temp for each
    /// operand that is no value where only a register will do, and for <see cref="Code.Compare"/> its result in a register apart from every
    /// input, since the form zeroes it before comparing.
    /// </summary>
    static Demand Comparison(Operation o) {
        var (x, y, size) = (o.Uses[0], o.Uses[1], o.Compares.Size);
        var (i, j) = (0, 1);
        var inputs = Addressed(o);
        var temps = AddressTemps(o);
        void Take(Operand u, int k) {
            if (u.IsRegister) inputs |= 1UL << k; else temps++;
        }
        // A vector tested against zero (ptest) is a register input as any other.
        if (o.Tests) {
            if (y.IsMemory) {
                (x, y, i, j) = (y, x, j, i);
            }
            if (x.IsMemory) {
                if (!(y.IsConstant && (size < 8 || Small(y.Constant)))) Take(y, j);
            } else if (x.IsRegister && o.Folds && Immediate(y, size)) {
                // A spilled x is tested in its slot (test [slot],imm).
            } else if (y.IsConstant && y.Constant <= uint.MaxValue) {
                Take(x, i);
            } else {
                Take(x, i);
                Take(y, j);
            }
        } else if (x.IsMemory) {
            if (!(y.IsConstant && (size < 8 || Small(y.Constant)))) Take(y, j);
        } else if (x.IsRegister && o.Folds && Immediate(y, size)) {
            // A spilled x is compared in its slot (cmp [slot],imm) where the operation folds (Operation.Folds).
        } else {
            Take(x, i);
            // With: a constant wider than 32 bits or an address goes through a register of its own.
            if (y.IsConstant ? size == 8 && !Small(y.Constant) : !y.IsRegister && !y.IsMemory) temps++;
        }
        var late = o.Code == Code.Compare ? (1UL << o.Uses.Length) - 1 | Addressed(o) : 0;
        return new(Temps: temps, Late: late != 0 ? [late] : null, Inputs: inputs, Outputs: o.Code == Code.Compare ? 1UL : 0);
    }

    /// <summary>Whether <paramref name="y"/> is a constant that an instruction comparing or testing <paramref name="size"/> bytes takes as its immediate.</summary>
    static bool Immediate(Operand y, int size) => y.IsConstant && (size < 8 || Small(y.Constant));

    /// <summary>Integer arithmetic that <see cref="IntegerArith"/> emits with temps and registers the allocator assigns (<see cref="Arithmetic"/>).</summary>
    static bool Plain(Operation o) => o.Code == Code.Arith && !Selector.Wide(o.Kind) && o.Kind != Kind.Float32
        && (!o.Kind.IsFixed || o.Arith is Arith.Min or Arith.Max || o.Arith is Arith.Add or Arith.Sub && (o.Mode == Mode.Wrap || o.Fits == Operation.FixedFit.Result))
        && !(o.Mode == Mode.Sat && o.Arith is Arith.Add or Arith.Sub or Arith.Mul) && o.Arith != Arith.Div && !(o.Arith is Arith.Rotl or Arith.Rotr && !o.Uses[1].IsConstant);

    /// <summary>The registers each memory operand's address takes: its base and index, where they are values.</summary>
    static ulong Addressed(Operation o) {
        var bits = 0UL;
        foreach (var u in o.Uses.Where(u => u.IsMemory)) {
            if (o.Uses[u.From].IsRegister) bits |= 1UL << u.From;
            if (u.Index is { } i && o.Uses[i].IsRegister) bits |= 1UL << i;
        }
        return bits;
    }

    /// <summary>Temps the addresses of <paramref name="o"/>'s memory operands take (<see cref="At"/>): a base or index that is no value.</summary>
    static int AddressTemps(Operation o) => o.Uses.Where(u => u.IsMemory).Sum(u => (o.Uses[u.From] is var b && !b.IsRegister && !(b.IsBuffer || b.IsSymbol && u.Index is null) ? 1 : 0)
        + (u.Index is { } i && !o.Uses[i].IsRegister ? 1 : 0));

    /// <summary>
    /// What <see cref="IntegerArith"/> takes for a <see cref="Plain"/> operation: its result in a register, the values an address or an
    /// instruction with no memory form reads in registers, a temp for each operand that is no value where only a register will do, and
    /// the second operand apart from the result where the form writes the result before reading it.
    /// </summary>
    static Demand Arithmetic(Operation o) {
        var (x, y) = (o.Uses[0], o.Uses[1]);
        var inputs = Addressed(o);
        var temps = AddressTemps(o);
        // An operand that is no value and that an instruction cannot take as it is: a constant wider than 32 bits, or an address.
        static bool Wide(Operand u) => u.IsConstant ? !Small(u.Constant) : !u.IsRegister && !u.IsMemory;
        // An operand that is no value, where only a register will do.
        static bool Loaded(Operand u) => !u.IsRegister;
        ulong Late() => 2UL | (y.IsMemory ? 1UL << y.From | (y.Index is { } i ? 1UL << i : 0) : 0);
        ulong late = 0;
        switch (o.Arith) {
            case Arith.Shl or Arith.Shr when !y.IsConstant:
                inputs |= (x.IsRegister ? 1UL : 0) | (y.IsRegister ? 2UL : 0);
                temps += (Loaded(x) ? 1 : 0) + (Loaded(y) ? 1 : 0);
                break;
            case Arith.Shl or Arith.Shr or Arith.Rotl or Arith.Rotr:
                break;
            case Arith.And when o.Number == 1:
                inputs |= (x.IsRegister ? 1UL : 0) | (y.IsRegister ? 2UL : 0);
                temps += (Loaded(x) ? 1 : 0) + (y.IsConstant ? 1 : 0);
                break;
            case Arith.Min or Arith.Max:
                inputs |= y.IsRegister ? 2UL : 0;
                temps += Loaded(y) ? 1 : 0;
                late = Late();
                break;
            case Arith.Add when o.Number > 0:
                temps += Wide(y) ? 1 : 0;
                late = Late();
                break;
            default:
                // A multiply with both operands constant reaches imul with the second in a register.
                temps += Wide(x) || Wide(y) || o.Arith == Arith.Mul && x.IsConstant && y.IsConstant ? 1 : 0;
                if (!Commutes(o.Arith) && !(o.Arith == Arith.Sub && x is { IsConstant: true, Constant: 0 } && y.IsRegister) || Commutes(o.Arith) && x.IsMemory) {
                    late = Late();
                }
                break;
        }
        return new(Temps: temps, Late: late != 0 ? [late] : null, Inputs: inputs, Outputs: 1);
    }

    /// <summary>A two-word add or subtract that wraps, which <see cref="WideArith"/> writes in place with temps (<see cref="Summing"/>).</summary>
    static bool Summed(Operation o) => o is { Code: Code.Arith, Arith: Arith.Add or Arith.Sub } && Selector.Wide(o.Kind) && o.Mode != Mode.Sat;

    /// <summary>
    /// What a two-word add or subtract takes: both words in registers, written in place, the low word first; a temp for a word of the second
    /// operand that is no value where only a register will do. The low word is written before the high words and the second operand's low
    /// word are read, and the high word before the second operand's high word, so none of those shares the word written before it.
    /// </summary>
    static Demand Summing(Operation o) {
        var yl = o.Number < 0 ? Operand.Const(~o.Uses[2].Constant) : o.Uses[2];
        ulong Reads(int k) => o.Uses[k] is { IsMemory: true } m ? 1UL << k | 1UL << m.From | (m.Index is { } i ? 1UL << i : 0) : 1UL << k;
        return new(Temps: AddressTemps(o) + (Staged(yl) || Staged(o.Uses[3]) ? 1 : 0), Late: [Reads(1) | Reads(2) | Reads(3), Reads(3)],
            Inputs: Addressed(o), Outputs: 3UL);
    }

    /// <summary>A two-word value narrowed to one word, which <see cref="Convert"/> writes with temps (<see cref="Narrowing"/>).</summary>
    static bool Narrowed(Operation o) => o.Code == Code.Convert && Selector.Wide(o.From) && o.Kind != Kind.Float32 && !Selector.Wide(o.Kind)
        && o.ConvertOp is ConvertOp.Floor or ConvertOp.Wrap or ConvertOp.Narrow;

    /// <summary>
    /// What a two-word value narrowed to one takes: the result in a register; a temp for the test of the words cut off, which also holds the
    /// bound past them; shifted, the high word in a register (or a temp for one that is no value) kept apart from the result, which is written
    /// before it is read; unshifted, a temp for a high word that is no value where only a register will do. No word is a memory operand (Joins).
    /// </summary>
    static Demand Narrowing(Operation o) {
        var high = o.Uses[1];
        return o.Uses is [_, _, { IsConstant: true }, ..]
            ? new(Temps: high.IsRegister ? 1 : 2, Late: [2UL], Inputs: high.IsRegister ? 2UL : 0, Outputs: 1UL)
            : new(Temps: Staged(high) ? 2 : 1, Outputs: 1UL);
    }

    /// <summary>A select of integers by a comparison of integers of one word, which <see cref="Select"/> writes with temps (<see cref="Choosing"/>).</summary>
    static bool Chosen(Operation o) => o.Code == Code.Select && o.Kind != Kind.Float32 && o.Compares != Kind.Float32 && !Selector.Wide(o.Compares);

    /// <summary>
    /// What a select takes: what its comparison does, its result in a register, and a temp for a choice that is no value, which the cmov reads
    /// in a register where the other choice shares the result's. That is one of the comparison's temps, done by then (<see cref="Again"/>).
    /// A spilled first choice is read in its slot where the operation folds (<see cref="Operation.Folds"/>), else loaded first.
    /// </summary>
    static Demand Choosing(Operation o) {
        var d = Comparison(o);
        var (then, otherwise) = (o.Uses[2], o.Uses[3]);
        return d with { Temps = Math.Max(d.Temps, then.IsRegister && otherwise.IsRegister ? 0 : 1), Inputs = d.Inputs | (then.IsRegister && !o.Folds ? 4UL : 0), Outputs = 1UL };
    }

    static bool Staged(Operand u) => u.IsConstant ? !Small(u.Constant) : !u.IsRegister && !u.IsMemory;

    /// <summary>The integer unary operations <see cref="Unary"/> emits with temps (<see cref="Unaried"/>).</summary>
    static bool Counted(Operation o) => o.Code == Code.Unary && o.Kind != Kind.Float32
        && o.UnaryOp is UnaryOp.Neg or UnaryOp.Abs or UnaryOp.Not or UnaryOp.Bswap or UnaryOp.Popcount or UnaryOp.Lzcnt or UnaryOp.Tzcnt;

    /// <summary>
    /// What <see cref="Unary"/> takes for an integer: its result in a register; for popcnt, lzcnt and tzcnt, which read only a register,
    /// the operand in one, or a temp for one that is no value; and a temp for abs's negation or unit64's bound.
    /// </summary>
    static Demand Unaried(Operation o) {
        var counts = o.UnaryOp is UnaryOp.Popcount or UnaryOp.Lzcnt or UnaryOp.Tzcnt;
        var x = o.Uses[0];
        var temps = (o.UnaryOp == UnaryOp.Abs || o.Kind == Kind.Unit64 ? 1 : 0) + (counts && !x.IsRegister ? 1 : 0);
        return new(Temps: temps, Inputs: counts && x.IsRegister ? 1UL : 0, Outputs: 1UL);
    }

    /// <summary>
    /// What a store or an update of memory takes: its address's registers, and the value it writes in a register unless the instruction
    /// takes it as an immediate; a temp for one that is no value. A spilled value is loaded first, as no instruction moves memory to memory.
    /// </summary>
    static Demand Stored(Operation o) {
        var (v, size) = (o.Uses[1], o.Kind.Size);
        var immediate = v.IsConstant && (o.Code == Code.Update ? size < 8 || Small(v.Constant) : !o.Swapped && size >= 4 && (size == 4 || Small(v.Constant)));
        return new(Temps: AddressTemps(o) + (!immediate && !v.IsRegister ? 1 : 0), Inputs: Addressed(o) | (!immediate && v.IsRegister ? 2UL : 0));
    }

    /// <summary>
    /// What <see cref="Carry"/> takes: its word, and its carry out where it has one, in registers; a carry in that is a value in a register;
    /// a temp for a second operand it cannot take as it is; and for a subtract, the second operand apart from the word, which is written first.
    /// An add needs no such rule: it swaps its operands when the second shares the word's register.
    /// </summary>
    static Demand Carrying(Operation o) {
        var (y, c) = (o.Uses[1], o.Uses[2]);
        var tests = !o.ByFlag && !c.IsConstant;
        var inputs = Addressed(o) | (tests && c.IsRegister ? 4UL : 0);
        // An add may swap its operands, so either may be the one With stages.
        var temps = AddressTemps(o) + (Staged(y) || o.Arith == Arith.Add && Staged(o.Uses[0]) ? 1 : 0) + (tests && !c.IsRegister ? 1 : 0);
        var late = o.Arith == Arith.Sub ? 2UL | (y.IsMemory ? 1UL << y.From | (y.Index is { } i ? 1UL << i : 0) : 0) : 0;
        return new(Temps: temps, Late: late != 0 ? [late] : null, Inputs: inputs, Outputs: o.Defines.Length == 1 ? 1UL : 3UL);
    }

    /// <summary>
    /// What <see cref="MultiplyWide(Operation)"/> takes: unsigned, rdx for the first factor and both words in registers, as mulx writes them;
    /// signed, rdx:rax, which imul writes before the words are copied out. A temp for a factor that is a constant or an address.
    /// </summary>
    static Demand Multiplying(Operation o) {
        var (x, y) = (o.Uses[0], o.Uses[1]);
        if (Selector.Signed(o.Kind)) {
            return new(Clobbered: Demand.Of(Gpr.Rax, Gpr.Rdx), Temps: AddressTemps(o) + (x != y && !y.IsRegister && !y.IsMemory ? 1 : 0), Inputs: Addressed(o));
        }
        if (y.IsConstant) {
            (x, y) = (y, x);
        }
        return new(Clobbered: Demand.Bit(Gpr.Rdx), Temps: AddressTemps(o) + (!y.IsRegister && !y.IsMemory ? 1 : 0), Inputs: Addressed(o), Outputs: 3UL);
    }

    /// <summary>
    /// What <see cref="Accumulate(Operation)"/> takes: rdx:rax for the product, both words in registers, a temp for a factor or addend it
    /// cannot take as it is, and the addend's high word apart from the low word, which a subtract writes before it reads the high word.
    /// </summary>
    static Demand Accumulating(Operation o) {
        var (x, y, f) = (o.Uses[0], o.Uses[1], o.Uses[3]);
        var temps = AddressTemps(o) + (!f.IsRegister && !f.IsMemory || Staged(x) || Staged(y) ? 1 : 0);
        var late = 2UL | (y.IsMemory ? 1UL << y.From | (y.Index is { } i ? 1UL << i : 0) : 0);
        return new(Clobbered: Demand.Of(Gpr.Rax, Gpr.Rdx), Temps: temps, Late: [late, 0], Inputs: Addressed(o), Outputs: 3UL);
    }

    /// <summary>Which operands of <paramref name="o"/> are values.</summary>
    static ulong Values(Operation o) => Enumerable.Range(0, o.Uses.Length).Where(k => o.Uses[k].IsRegister).Aggregate(0UL, (bits, k) => bits | 1UL << k);

    /// <summary>
    /// What a <see cref="Packed(Operation)"/> or <see cref="PackedWords"/> takes: its values and its result in registers, a temp for a scalar
    /// that is no value, and a vector temp where the form builds a second vector. The two-operand forms write the first operand into the
    /// result before they read the second, so the second stays apart from it, unless the operation commutes (<see cref="InPlace"/>). A first
    /// operand that only goes into the result comes from its slot if spilled.
    /// </summary>
    static Demand Vectoring(Operation o) {
        var values = Values(o);
        var scalar = o.Uses.Any(u => !u.IsRegister && !u.IsMemory) ? 1 : 0;
        var d = new Demand(Inputs: values, Outputs: 1);
        return o.PackedOp switch {
            PackedOp.Load or PackedOp.Constant => new(Temps: AddressTemps(o), Inputs: Addressed(o), Outputs: 1),
            PackedOp.Store => new(Temps: AddressTemps(o), Inputs: values),
            // cpuid writes eax, ebx, ecx and edx; rbx is callee-saved, so the function saves it.
            PackedOp.CpuId => new(Clobbered: Demand.Of(Gpr.Rax, Gpr.Rbx, Gpr.Rcx, Gpr.Rdx), VectorTemps: 1, Outputs: 1),
            // sha256rnds2 reads its third operand from xmm0.
            PackedOp.Rnds2 => new(Clobbered: Demand.Bit(Xmm.X0), Late: [2], Inputs: 2, Outputs: 1),
            PackedOp.CpuLane => d with { VectorTemps = 1 },
            PackedOp.Lane => d with { VectorTemps = o.Kind == Kind.U64 && o.Number > 1 ? 1 : 0 },
            PackedOp.Build => d with { Temps = scalar, VectorTemps = o.Kind == Kind.U64 ? 1 : 0 },
            PackedOp.Broadcast => d with { Temps = scalar },
            PackedOp.Select => d with { Temps = o.Uses[0].IsRegister ? 0 : 1, Inputs = values & 1 },
            PackedOp.Shuffle => d,
            PackedOp.Not when o.Kind is Kind.U64 or Kind.U8 => d with { VectorTemps = 1 },
            PackedOp.Table => d,
            PackedOp.Sums => d with { VectorTemps = 1 },
            PackedOp.Least => d with { VectorTemps = 2 },
            _ when o.Kind is Kind.U64 or Kind.U8 => d,
            PackedOp.Add or PackedOp.Mul or PackedOp.And or PackedOp.Or or PackedOp.Xor or PackedOp.Min or PackedOp.Max => d,
            PackedOp.ShiftLeft or PackedOp.ShiftRight => d with { Inputs = 0 },
            PackedOp.Not => d with { VectorTemps = 1, Inputs = 0 },
            PackedOp.Insert => d with { Temps = o.Uses[1].IsRegister ? 0 : 1, Inputs = values & 2 },
            PackedOp.Align => d with { Late = [1], Inputs = 1 },
            PackedOp.Sub or PackedOp.SwapBytes or PackedOp.Msg1 or PackedOp.Msg2 or PackedOp.Halves => d with { Late = [2], Inputs = 2 },
            _ => throw new UnreachableException($"`{o.PackedOp}` names no packed operation"),
        };
    }

    static Demand Formed(Operation o) {
        if (Plain(o)) {
            return Arithmetic(o);
        }
        if (Compares(o)) {
            return Comparison(o);
        }
        if (Counted(o)) {
            return Unaried(o);
        }
        if (Summed(o)) {
            return Summing(o);
        }
        if (Narrowed(o)) {
            return Narrowing(o);
        }
        if (Chosen(o)) {
            return Choosing(o);
        }
        switch (o.Code) {
            case Code.Load or Code.Address: return new(Temps: AddressTemps(o), Inputs: Addressed(o), Outputs: 1UL);
            case Code.Store or Code.Update: return Stored(o);
            case Code.Carry: return Carrying(o);
            case Code.MultiplyWide: return Multiplying(o);
            case Code.Accumulate: return Accumulating(o);
            case Code.Packed: return Vectoring(o);
            // Both factors go into vector temps, one if they are the same; the words come out after both are read.
            case Code.MultiplyCarryless: return new(Temps: o.Uses.Any(u => !u.IsRegister) ? 1 : 0, VectorTemps: o.Uses[0] == o.Uses[1] ? 1 : 2, Inputs: Values(o), Outputs: (1UL << o.Defines.Length) - 1);
            case Code.Deposit or Code.Extract: return new(Temps: o.Uses.Count(u => !u.IsRegister), Inputs: Values(o), Outputs: 1UL);
            // The state goes into the result before the word is read.
            case Code.Checksum: return new(Temps: AddressTemps(o) + (o.Uses[1] is { IsRegister: false, IsMemory: false } ? 1 : 0),
                Late: [2UL | Addressed(o)], Inputs: Addressed(o) | Values(o) & 2UL, Outputs: 1UL);
        }
        var rdx = TakesRdx(o) ? Demand.Bit(Gpr.Rdx) : 0;
        return o.Code switch {
            // xgetbv reads ecx and writes edx:eax.
            Code.Xcr0 => new(Clobbered: Demand.Of(Gpr.Rax, Gpr.Rcx, Gpr.Rdx)),
            // A rotate by a variable count takes it in cl.
            Code.Arith when o.Arith is Arith.Rotl or Arith.Rotr && !Selector.Wide(o.Kind) && !o.Uses[1].IsConstant => new(Clobbered: rdx | Demand.Bit(Gpr.Rcx)),
            Code.Label or Code.Jump or Code.JumpUnless or Code.Turn or Code.Moves or Code.Parameters or Code.Return or Code.Call or Code.Arith or Code.Unary or Code.Compare
                or Code.Select or Code.Convert or Code.Load or Code.Store or Code.Update or Code.Atomic or Code.Address or Code.AddressOf or Code.Buffer or Code.Divide
                or Code.MultiplyWide or Code.MultiplyCarryless or Code.Checksum or Code.Deposit or Code.Extract or Code.Carry or Code.Packed or Code.Fault or Code.Accumulate
                => new(Clobbered: rdx),
        };
    }

    static bool TakesRdx(Operation o) => o.Code switch {
        Code.Label or Code.Jump or Code.JumpUnless or Code.Turn or Code.Moves or Code.Parameters or Code.Return or Code.Call => false,
        Code.Unary when o.UnaryOp == UnaryOp.Sqrt && (o.Kind == Kind.Unit64 || o.From == Kind.U128 && o.Uses.Length == 2) => true,
        Code.Unary or Code.Select or Code.Load or Code.Store or Code.Update or Code.Address or Code.AddressOf or Code.Buffer or Code.Carry or Code.MultiplyCarryless or Code.Checksum or Code.Deposit or Code.Extract or Code.Packed or Code.Fault => false,
        Code.Arith when !Selector.Wide(o.Kind) => o.Arith is Arith.Div or Arith.Rem || o.Arith == Arith.Mul && (o.Mode == Mode.Sat || o.Kind.IsFixed),
        Code.Compare => o.Kind == Kind.Float32,
        Code.Convert => o.ConvertOp is ConvertOp.Convert or ConvertOp.Round,
        Code.Arith or Code.Atomic or Code.Divide or Code.MultiplyWide or Code.Xcr0 or Code.Accumulate => true,
    };

    // ---- operands

    // Frame bounds check already guarantees saved registers and spill slots fit signed 32-bit displacements.
    Mem Slot(int n) => new(Gpr.Rbp, checked(-8 * (homes.Saved.Length + 1 + n)));
    Home HomeOf(Operand o) => Home(o.Register);
    /// <summary>A value's home during the operation being emitted: the register the allocator loaded it into, if it is spilled there.</summary>
    Home Home(int register) => moved is not null && moved.TryGetValue(register, out var r) ? new(true, r) : homes.Homes[register];
    /// <summary>Spilled values the operation being emitted has in registers (<see cref="Allocator.Result.Reloads"/>), by value.</summary>
    Dictionary<int, int>? moved;
    Spot Given(Allocator.Reload r) => f.IsFloat[r.Value] ? Spot.Of((Xmm)r.Register) : Spot.Of((Gpr)r.Register);
    /// <summary>Where a value lives between operations: its register or its slot.</summary>
    Spot Kept(int register) {
        var h = homes.Homes[register];
        return !h.InRegister ? f.Slots[register] switch { 1 => Spot.At(Slot(h.Number)), 2 => Spot.AllOf(Slot(h.Number)), _ => Spot.WholeOf(Slot(h.Number)) } : f.IsFloat[register] ? Spot.Of((Xmm)h.Number) : Spot.Of((Gpr)h.Number);
    }
    /// <summary>Returns the <see cref="Spot"/> for a non-memory operand (memory operands must be loaded via <see cref="Into"/>).</summary>
    Spot SpotOf(Operand o) => o.IsRegister ? SpotOf(o.Register) : o.IsConstant ? Spot.Const(o.Constant)
        : o.IsMemory ? throw new InvalidOperationException($"{now.Code} takes no operand from memory; load it first") : Spot.Where(AddressOf(o));
    Spot SpotOf(int register) => moved is not null && moved.TryGetValue(register, out var r) ? f.IsFloat[register] ? Spot.Of((Xmm)r) : Spot.Of((Gpr)r) : Kept(register);

    bool Held(Operand o) => o.IsRegister && HomeOf(o).InRegister;
    bool Is(Operand o, Gpr r) => Held(o) && (Gpr)HomeOf(o).Number == r;
    /// <summary>Returns whether reading <paramref name="o"/> reads physical register <paramref name="r"/> (directly or via memory base/index).</summary>
    bool In(Operand o, Gpr r) => o.IsMemory ? In(now.Uses[o.From], r) || o.Index is { } i && In(now.Uses[i], r) : Is(o, r);

    /// <summary>Resolves a buffer or symbol operand plus <paramref name="past"/> bytes, falling back to <c>rsp</c> when a deep buffer exceeds signed 32-bit <c>rbp</c> reach.</summary>
    Mem AddressOf(Operand o, int past = 0) {
        var by = (long)o.Past + past;
        if (o.IsSymbol) {
            return Mem.Of(f.Symbols[o.Number].Symbol) with { Disp = checked((int)by) };
        }
        var disp = by - buffers[o.Number];
        return disp < int.MinValue ? new(Gpr.Rsp, checked((int)(disp + frame + 8 * homes.Saved.Length))) : new(Gpr.Rbp, checked((int)disp));
    }

    /// <summary>Materializes memory operand <paramref name="m"/> using <paramref name="first"/> and <paramref name="second"/> as scratch registers without touching flags.</summary>
    Mem At(Operand m, Gpr first = R11, Gpr second = R10) {
        var (from, index) = (now.Uses[m.From], m.Index is { } i ? Read(now.Uses[i], second) : (Gpr?)null);
        if (from.IsBuffer || from.IsSymbol && index is null) {
            return AddressOf(from, m.Past) with { Index = index, Scale = (byte)m.Scale };
        }
        return new(Read(from, first), m.Past, index, (byte)m.Scale);
    }

    static bool Small(ulong v) => (long)v is >= int.MinValue and <= int.MaxValue;

    void Into(Gpr d, Operand o) {
        if (o.IsMemory) {
            a.Load(d, At(o), now.Takes.Size, now.Takes.Signed);
        } else {
            ParallelMove.Emit(a, [(Spot.Of(d), SpotOf(o))]);
        }
    }

    /// <summary>Returns <paramref name="o"/>'s physical register, or loads it into <paramref name="scratch"/> if spilled/constant/memory.</summary>
    Gpr Read(Operand o, Gpr scratch) {
        if (Held(o)) {
            return (Gpr)HomeOf(o).Number;
        }
        scratch = Fresh(scratch);
        Into(scratch, o);
        return scratch;
    }

    /// <summary><paramref name="o"/>'s register, or <paramref name="o"/> loaded into <paramref name="d"/>: a register the operation holds already,
    /// never a scratch register asked for (<see cref="Read(Operand, Gpr)"/>).</summary>
    Gpr Through(Operand o, Gpr d) {
        if (Held(o)) {
            return (Gpr)HomeOf(o).Number;
        }
        Into(d, o);
        return d;
    }

    /// <summary>
    /// The register a form gets when it asks for scratch register <paramref name="r"/>: <paramref name="r"/> itself while its operation still
    /// declares <see cref="Scratch"/>, else the next of the temps it declared, the same one each time it asks for the same register.
    /// Asking for more than it declared throws, so a form that declares too few fails its tests instead of writing a register that holds a value.
    /// Only a register a form names as scratch goes through here: one a value lives in goes through <see cref="Through"/>.
    /// </summary>
    Gpr Fresh(Gpr r) => r is Rax or R10 or R11 ? (Gpr)Fresh((int)r, false) : r;
    Xmm Fresh(Xmm x) => x is Xmm.X14 or Xmm.X15 ? (Xmm)Fresh((int)x, true) : x;
    int Fresh(int r, bool vector) {
        var o = f.Operations[doing];
        var d = Demands(o);
        if ((d.Clobbered >> (vector ? Demand.Vectors : 0) + r & 1) != 0) {
            return r;
        }
        var asked = freshened.TryGetValue(doing, out var list) ? list : freshened[doing] = [];
        // Its place among the temps of its class: general and vector temps are counted apart.
        var known = asked.IndexOf((r, vector));
        var k = asked.Take(known < 0 ? asked.Count : known).Count(x => x.Vector == vector);
        if (known < 0) {
            if (k >= (vector ? d.VectorTemps : d.Temps)) {
                throw new InvalidOperationException($"{f.Name} op {doing} ({o.Code} {o.Kind} {o.Arith}): its form takes {(vector ? "xmm" : "")}{(vector ? r.ToString() : ((Gpr)r).ToString())} and declares {(vector ? d.VectorTemps : d.Temps)} temps, taken already by {string.Join(", ", asked.Select(x => x.Vector ? $"xmm{x.Register}" : ((Gpr)x.Register).ToString()))}; uses {string.Join(", ", o.Uses)}");
            }
            asked.Add((r, vector));
        }
        return vector ? (int)VectorTemp(k) : (int)Temp(k);
    }
    /// <summary>The first scratch register the operation asked for already, whose work is done, to ask for again; or <paramref name="r"/> if none.</summary>
    Gpr Again(Gpr r) => freshened.TryGetValue(doing, out var asked) && asked.Exists(x => !x.Vector) ? (Gpr)asked.First(x => !x.Vector).Register : r;
    /// <summary>Which scratch registers each operation asked <see cref="Fresh(int, bool)"/> for, in order.</summary>
    readonly Dictionary<int, List<(int Register, bool Vector)>> freshened = [];

    /// <summary>The register a definition the form takes only in a register (<see cref="Demand.Outputs"/>) has: its own, or the one it is stored from.</summary>
    Gpr Word(int define) => Home(define) is { InRegister: true } h ? (Gpr)h.Number
        : throw new InvalidOperationException($"{f.Name} op {doing} ({now.Code}): v{define} has no register, though its form takes it only in one");
    /// <summary>Returns the physical destination register for <paramref name="define"/>, or <paramref name="scratch"/> if spilled.</summary>
    Gpr Target(int define, Gpr scratch) => Home(define).InRegister ? (Gpr)Home(define).Number : Fresh(scratch);
    Xmm Target(int define, Xmm scratch) => Home(define).InRegister ? (Xmm)Home(define).Number : Fresh(scratch);
    void Write(int define, Gpr from) => ParallelMove.Emit(a, [(SpotOf(define), Spot.Of(from))]);
    void Write(int define, Xmm from) => ParallelMove.Emit(a, [(SpotOf(define), Spot.Of(from))]);

    /// <summary>Emits <c>d op= o</c>, staging through <paramref name="scratch"/> only for non-encodable 64-bit immediates or addresses.</summary>
    void With(Alu op, Gpr d, Operand o, Gpr scratch = R11, bool wide = true) {
        if (o.IsConstant && (!wide || Small(o.Constant))) {
            a.Arith(op, d, (int)(long)o.Constant, wide);
        } else if (o.IsConstant) {
            scratch = Fresh(scratch);
            a.Move(scratch, o.Constant);
            a.Arith(op, d, scratch);
        } else if (o.IsMemory) {
            a.Arith(op, d, At(o), wide);
        } else if (!o.IsRegister || Held(o)) {
            a.Arith(op, d, Read(o, scratch), wide);
        } else {
            a.Arith(op, d, Slot(HomeOf(o).Number), wide);
        }
    }

    Xmm Read(Operand o, Xmm scratch) {
        if (Held(o)) {
            return (Xmm)HomeOf(o).Number;
        }
        scratch = Fresh(scratch);
        Into(scratch, o);
        return scratch;
    }

    /// <summary>Sign- or zero-extends a narrower result in <paramref name="d"/> to 64 bits matching <paramref name="k"/>.</summary>
    void Normalize(Gpr d, Kind k) {
        if (k.Size < 8) {
            a.Extend(d, d, k.Size, Selector.Signed(k));
        }
    }

    // ---- operations

    /// <summary>The factor that rdx still holds from the last <c>mulx</c>, so that the next product with it needs no copy.</summary>
    Operand? factor;

    /// <summary>Whether <paramref name="o"/>, which is no product, leaves rdx and the value of <see cref="factor"/> as they are.</summary>
    bool KeepsFactor(Operation o) => o.Code is Code.Carry or Code.Arith && Demands(o) is var d && !d.Holds(Gpr.Rdx)
        && !(homes.Temps.TryGetValue(doing, out var temps) && temps[..d.Temps].Contains((int)Gpr.Rdx))
        && !Enumerable.Range(0, o.Defines.Length).Any(k => Home(o.Defines[k]) is { InRegister: true } h && h.Number == (int)Gpr.Rdx || factor == Operand.Reg(o.Defines[k]));

    void One(Operation o) {
        now = o;
        if (factor is not null && o.Code != Code.MultiplyWide && !KeepsFactor(o)) factor = null;
        // A label no jump goes to is passed only from above, with the flags as they were.
        stands = o.Code is Code.Select or Code.JumpUnless || o.Code == Code.Label && !targets.Contains(o.Number) ? stands : null;
        switch (o.Code) {
            case Code.Label:
                if (o.Loops) {
                    a.Align();
                }
                a.Bind(labels[o.Number], o.Turns, o.Seldom, o.Usual);
                break;
            case Code.JumpUnless:
                JumpUnless(o);
                break;
            case Code.Turn: {
                // The unsigned 32-bit index test sees a zero limit for both 2^32 and an unbounded loop (bound 0).
                var counted = o.Uses.Length > 1;
                var step = counted ? Alu.Add : Alu.Sub;
                if (Held(o.Uses[0])) {
                    var r = Read(o.Uses[0], Rax);
                    a.Arith(step, r, 1, wide: false);
                    if (counted) {
                        a.Arith(Alu.Cmp, r, (int)(uint)o.Uses[1].Constant, wide: false);
                    }
                } else {
                    a.Arith(step, Slot(HomeOf(o.Uses[0]).Number), 1, 4);
                    if (counted) {
                        a.Arith(Alu.Cmp, Slot(HomeOf(o.Uses[0]).Number), (int)(uint)o.Uses[1].Constant, 4);
                    }
                }
                a.Jump(counted ? Cc.Below : Cc.NotEqual, labels[To(o)]);
                break;
            }
            case Code.Moves:
                ParallelMove.Emit(a, o.Defines.Zip(o.Uses, (d, u) => (SpotOf(d), SpotOf(u))), flagsDead: !o.KeepCarry, Loose());
                break;
            case Code.Parameters:
                ParallelMove.Emit(a, o.Defines.Zip(o.Call!.Arguments, (d, p) => (SpotOf(d), Spot.Of(p, true))), spare: Loose());
                break;
            case Code.Return:
                ParallelMove.Emit(a, o.Uses.Zip(o.Call!.Results, (u, p) => (Spot.Of(p, true), SpotOf(u))), flagsDead: true, Loose());
                Epilogue();
                break;
            case Code.Call:
                Call(o);
                break;
            case Code.Arith when Selector.Wide(o.Kind):
                WideArith(o);
                break;
            case Code.Xcr0:
                // XGETBV reads ECX and returns EDX:EAX, both held by Demands.
                a.Zero(Gpr.Rcx);
                a.Xgetbv();
                a.Shifted(Shift.Left, Rdx, 32);
                a.Arith(Alu.Or, Rax, Rdx);
                Write(o.Defines[0], Rax);
                break;
            case Code.Packed:
                Packed(o);
                break;
            case Code.Divide:
                Quotient(o);
                break;
            case Code.MultiplyWide:
                MultiplyWide(o);
                break;
            case Code.Accumulate:
                Accumulate(o);
                break;
            case Code.Checksum:
                Checksum(o);
                break;
            case Code.Deposit or Code.Extract:
                Deposit(o);
                break;
            case Code.MultiplyCarryless:
                MultiplyCarryless(o);
                break;
            case Code.Carry:
                Carry(o);
                break;
            case Code.Arith when o.Kind == Kind.Float32:
                FloatArith(o);
                break;
            case Code.Arith when o.Kind.IsFixed && o.Arith is not (Arith.Min or Arith.Max):
                FixedArith(o);
                break;
            case Code.Arith:
                IntegerArith(o);
                break;
            case Code.Unary:
                Unary(o);
                break;
            case Code.Compare: {
                if (o.Kind == Kind.Float32) {
                    FloatCompare(o);
                    break;
                }
                var d = Target(o.Defines[0], Rax);
                // Zeroing `d` first avoids a post-set byte extension; fall back through `rax` when `d` aliases an input. Comparison keeps
                // `d` apart from every input.
                if (Compares(o)) {
                    a.Zero(d);
                    a.SetByte(Compared(o), d);
                } else if (d != Rax && !o.Uses.Any(u => In(u, d))) {
                    a.Zero(d);
                    a.SetByte(Compared(o), d);
                } else if (d != Rax && o.Uses is [var x, var y] && !o.Tests && Held(x) && !f.IsFloat[x.Register] && (Held(y) || y.IsConstant && Small(y.Constant))) {
                    a.Zero(Rax);
                    a.SetByte(Compared(o), Rax);
                    a.Move(d, Rax);
                } else {
                    a.SetByte(Compared(o), Rax);
                    a.Extend(d, Rax, 1, false);
                }
                Write(o.Defines[0], d);
                break;
            }
            case Code.Select:
                Select(o);
                break;
            case Code.Convert:
                Convert(o);
                break;
            case Code.Load: {
                var at = At(o.Uses[0]);
                if (o.Kind == Kind.Float32) {
                    var x = Target(o.Defines[0], Xmm.X15);
                    a.Load(x, at);
                    Write(o.Defines[0], x);
                } else {
                    var d = Target(o.Defines[0], Rax);
                    if (o.Swapped) {
                        a.LoadSwapped(d, at, o.Kind.Size);
                    } else {
                        a.Load(d, at, o.Kind.Size, Selector.Signed(o.Kind));
                    }
                    Write(o.Defines[0], d);
                }
                break;
            }
            case Code.Store: {
                var at = At(o.Uses[0]);
                var size = o.Kind.Size;
                if (o.Swapped) {
                    a.StoreSwapped(at, Read(o.Uses[1], Rax), size);
                } else if (o.Uses[1].IsConstant && size >= 4 && (size == 4 || Small(o.Uses[1].Constant))) {
                    a.Store(at, (int)(uint)o.Uses[1].Constant, size);
                } else if (o.Kind == Kind.Float32 && !o.Uses[1].IsConstant) {
                    a.Store(at, Read(o.Uses[1], Xmm.X15));
                } else {
                    a.Store(at, Read(o.Uses[1], Rax), size);
                }
                break;
            }
            case Code.Update: {
                var (at, by, size) = (At(o.Uses[0]), o.Uses[1], o.Kind.Size);
                var op = AluOf(o.Arith);
                if (by.IsConstant && (size < 8 || Small(by.Constant))) {
                    a.Arith(op, at, (int)(long)by.Constant, size);
                } else {
                    a.Arith(op, at, Read(by, Rax), size);
                }
                break;
            }
            case Code.Atomic: {
                // Atomics return the previous memory value in rax; 32-bit forms zero-extend to 64 bits matching u32.
                var at = At(o.Uses[0], R11, Rdx);
                var size = o.Kind.Size;
                if (o.AtomicOp == AtomicOp.SwapIf) {
                    var x = Read(o.Uses[2], R10);
                    Into(Rax, o.Uses[1]);
                    a.LockedSwapIfRax(at, x, size);
                } else {
                    Into(Rax, o.Uses[1]);
                    if (o.AtomicOp == AtomicOp.Add) {
                        a.LockedAdd(at, Rax, size);
                    } else {
                        a.Exchange(at, Rax, size);
                    }
                }
                Write(o.Defines[0], Rax);
                break;
            }
            case Code.Address: {
                var (d, at) = (Target(o.Defines[0], Rax), At(o.Uses[0]));
                if (at is { Index: null, Disp: 0, Symbol: null }) {
                    a.Move(d, at.Base);
                } else {
                    a.Address(d, at);
                }
                Write(o.Defines[0], d);
                break;
            }
            case Code.AddressOf: {
                var d = Target(o.Defines[0], Rax);
                a.Load(d, Mem.Of(o.Symbol));  // Image cell slots store the cell address.
                Write(o.Defines[0], d);
                break;
            }
            case Code.Fault:
                a.Fault(At(o.Uses[0]));
                break;
            case Code.Buffer:
                Buffer(o);
                break;
            case Code.Jump:
                throw new UnreachableException("the block walk emits a jump");
            default:
                throw new UnreachableException($"`{o.Code}` has no arm");
        }
    }

    void Call(Operation o) {
        var call = o.Call!;
        var moves = call.Arguments.Select((p, i) => (Spot.Of(p, false), SpotOf(o.Uses[i]))).ToList();
        if (o.Uses.Length > call.Arguments.Length) {
            moves.Add((Spot.Of(R11), SpotOf(o.Uses[^1])));
        }
        ParallelMove.Emit(a, moves, flagsDead: true, Loose());
        if (a.Wide) {
            a.ClearUppers();
        }
        if (call.Thunk is { } thunk) {
            if (call.Target is { } through) {
                a.Load(R11, Mem.Of(through));
            }
            a.Call(thunk);
            callees.Add(thunk.Name);
        } else if (call.Target is not { } target) {
            a.Call(R11);
        } else if (call.ThroughSlot) {
            a.Call(Mem.Of(target));
        } else {
            a.Call(target);
            callees.Add(target.Name);
        }
        ParallelMove.Emit(a, o.Defines.Zip(call.Results, (d, p) => (SpotOf(d), Spot.Of(p, false))), spare: Loose());
    }

    /// <summary>What the copy being emitted may stage through: the registers no value holds there, and the parking slots if the allocator kept them.</summary>
    Spare Loose() {
        var free = doing < homes.Free.Length ? homes.Free[doing] : 0;
        Gpr[] general = [.. Enumerable.Range(0, Demand.Vectors).Where(r => (free >> r & 1) != 0).Select(r => (Gpr)r)];
        Xmm[] vector = [.. Enumerable.Range(0, 16).Where(x => (free >> Demand.Vectors + x & 1) != 0).Select(x => (Xmm)x)];
        return new(general, general, vector, vector, homes.Parked >= 0 ? Slot(homes.Parked + Allocator.ParkSlots - 1) : null);
    }

    /// <summary>Zero-initializes a stack buffer on entry to its declaration point.</summary>
    void Buffer(Operation o) {
        var at = new Mem(Gpr.Rbp, -buffers[o.Number]);
        var bytes = f.Buffers[o.Number];
        a.Zero(Xmm.X15);
        if (o.Uses is [var used]) {
            // Whole steps of 16 bytes, which the frame has room for: the buffer's own size is a multiple of 16.
            var (turn, done) = (a.NewLabel(), a.NewLabel());
            Into(R11, used);
            a.Address(R10, at);
            a.Arith(Alu.Add, R11, R10);
            a.Arith(Alu.Cmp, R10, R11);
            a.Jump(Cc.AboveEqual, done);
            a.Bind(turn, (ulong)bytes / 16, usual: o.Usual);
            a.StoreAll(new Mem(R10, 0), Xmm.X15);
            a.Arith(Alu.Add, R10, 16);
            a.Arith(Alu.Cmp, R10, R11);
            a.Jump(Cc.Below, turn);
            a.Bind(done);
        } else if (bytes <= 256) {
            for (var i = 0; i < bytes; i += 16) {
                a.StoreAll(at with { Disp = at.Disp + i }, Xmm.X15);
            }
        } else {
            var again = a.NewLabel();
            a.Address(R10, at);
            a.Address(R11, at with { Disp = at.Disp + bytes });
            a.Bind(again, (ulong)bytes / 16);
            a.StoreAll(new Mem(R10, 0), Xmm.X15);
            a.Arith(Alu.Add, R10, 16);
            a.Arith(Alu.Cmp, R10, R11);
            a.Jump(Cc.NotEqual, again);
        }
    }

    // ---- integers

    static bool Commutes(Arith op) => op is Arith.Add or Arith.Mul or Arith.And or Arith.Or or Arith.Xor;

    /// <summary>Returns the two-operand ALU instruction of an integer operation that has one.</summary>
    static Alu AluOf(Arith op) => op switch {
        Arith.Add => Alu.Add, Arith.Sub => Alu.Sub, Arith.And => Alu.And, Arith.Or => Alu.Or, Arith.Xor => Alu.Xor,
        Arith.Mul or Arith.Div or Arith.Rem or Arith.Min or Arith.Max or Arith.Shl or Arith.Shr or Arith.Rotl or Arith.Rotr
            => throw new UnreachableException($"`{op}` has no two-operand ALU instruction"),
    };

    /// <summary>
    /// Whether a word result keeps only its low bits under <paramref name="mode"/>: a wrapped one does, a proved one fits its type and a
    /// saturated one is clamped where it is made (<c>Saturate</c>).
    /// </summary>
    static bool Wraps(Mode mode) => mode switch { Mode.Wrap => true, Mode.Proved or Mode.Sat => false };

    void IntegerArith(Operation o) {
        var (x, y, k) = (o.Uses[0], o.Uses[1], o.Kind);
        var wraps = Wraps(o.Mode);
        if (o.Mode == Mode.Sat && o.Arith is Arith.Add or Arith.Sub or Arith.Mul) {
            Saturate(o);
            return;
        }
        if (o.Arith == Arith.Div) {
            DivideConstant(o, y.Constant, Selector.Signed(k));
            return;
        }
        if (o.Arith is Arith.Rotl or Arith.Rotr) {
            Rotate(o);
            return;
        }
        var d = Target(o.Defines[0], Rax);
        if (o is { Arith: Arith.Add, Number: > 0 }) {
            // Joins.RoundWord: x + y and the bit of x.
            Into(d, x);
            a.BitTest(d, o.Number);
            With(Alu.Adc, d, y);
            Write(o.Defines[0], d);
            return;
        }
        // 32-bit instructions zero the upper half of 64-bit registers, matching u32's representation even on wrap.
        var wide = k != Kind.U32;
        if (o is { Arith: Arith.And, Number: 1 }) {
            // Joins.Without: what y has and x has not.
            var not = Read(x, R11);
            if (y.IsMemory) {
                a.AndNot(d, not, At(y), wide);
            } else {
                a.AndNot(d, not, Read(y, R10), wide);
            }
            Write(o.Defines[0], d);
            return;
        }
        if (o.Arith is Arith.Shl or Arith.Shr) {
            var op = o.Arith == Arith.Shl ? Shift.Left : Selector.Signed(k) ? Shift.ArithmeticRight : Shift.Right;
            if (op == Shift.Left && y is { IsConstant: true, Constant: 1 } && Held(x) && !Is(x, d)) {
                a.Address(d, new Mem(Read(x, Rax), 0, Read(x, Rax)), wide);
            } else if (y.IsConstant) {
                Into(d, x);
                a.Shifted(op, d, (int)y.Constant, wide);
            } else {
                a.Shifted(op, d, Read(x, Rax), Read(y, R10), wide);
            }
            if (o.Arith == Arith.Shl && wide) {
                Normalize(d, k);
            }
            Write(o.Defines[0], d);
            return;
        }
        if (x.IsConstant && !y.IsConstant && Commutes(o.Arith)) {
            (x, y) = (y, x);
        }
        if (o.Arith is Arith.And or Arith.Mul && y.IsConstant && !x.IsConstant && ByConstant(o, d, x, y.Constant, wide)) {
            Write(o.Defines[0], d);
            return;
        }
        if (In(y, d) && !Is(x, d)) {
            // Swap only when x neither reads d (a folded address through it) nor is narrower in memory than the operation is wide
            // (a fixed32 or i32 load is sign-extended, never read as eight bytes).
            if (Commutes(o.Arith) && !In(x, d) && !(x.IsMemory && wide && k.Size < 8)) {
                (x, y) = (y, x);
            } else if (o.Arith == Arith.Sub && Is(y, d) && x is { IsConstant: true, Constant: 0 }) {
                a.Negate(d);
                (o, x, y) = (o.With([y, x], arith: Arith.Add), y, x);
            } else {
                d = Fresh(Rax);  // the move out of it costs no time
            }
        }
        if (o.Arith is Arith.Min or Arith.Max) {
            var lower = Selector.Signed(k) ? y is { IsConstant: true, Constant: 0 } ? Cc.Sign : Cc.Less : Cc.Below;
            if (lower == Cc.Sign) {
                var of = Through(x, d);
                a.SignOf(of);
                a.Move(d, of);  // it and the next leave the flags alone
            } else {
                Into(d, x);
            }
            var other = Read(y, R10);
            if (lower != Cc.Sign) {
                a.Arith(Alu.Cmp, d, other);
            }
            a.Select(o.Arith == Arith.Min ? Not(lower) : lower, d, other);  // of two that are the same either is right
            Write(o.Defines[0], d);
            return;
        }
            // Use LEA to compute the result without first copying x into the destination.
        if (o.Arith is Arith.Add or Arith.Sub && Held(x) && !Is(x, d) && (y.IsConstant ? Small(y.Constant) && (int)y.Constant != int.MinValue : o.Arith == Arith.Add && Held(y))) {
            var from = Read(x, Rax);
            a.Address(d, y.IsConstant ? new Mem(from, o.Arith == Arith.Add ? (int)(long)y.Constant : -(int)(long)y.Constant) : new Mem(from, 0, Read(y, R10)), wide);
        } else {
            Into(d, x);
            switch (o.Arith) {
                case Arith.Mul when y.IsMemory: a.Multiply(d, At(y), wide); break;
                case Arith.Mul when y.IsRegister && !Held(y): a.Multiply(d, Slot(HomeOf(y).Number), wide); break;
                case Arith.Mul: a.Multiply(d, Read(y, R10), wide); break;
                case Arith.Add or Arith.Sub or Arith.And or Arith.Or or Arith.Xor: With(AluOf(o.Arith), d, y, wide: wide); break;
                case Arith.Div or Arith.Rem or Arith.Min or Arith.Max or Arith.Shl or Arith.Shr or Arith.Rotl or Arith.Rotr:
                default:
                    throw new UnreachableException($"`{o.Arith}` reached the end of integer arithmetic");
            }
        }
        if (wide && wraps) {
            Normalize(d, k);
        }
        Write(o.Defines[0], d);
    }

    /// <summary>
    /// Lowers constant masks (zero-extension moves or 32-bit <c>and</c>) and constant multiplies by <c>(3|5|9) * 2^k</c> (<c>lea</c> + shift)
    /// or signed 32-bit immediates (<c>imul</c>).
    /// </summary>
    bool ByConstant(Operation o, Gpr d, Operand x, ulong c, bool wide) {
        if (o.Arith == Arith.And) {
            switch (c) {
                case byte.MaxValue or ushort.MaxValue or uint.MaxValue:
                    a.Extend(d, Source(), c == byte.MaxValue ? 1 : c == ushort.MaxValue ? 2 : 4, false);
                    return true;
                case < uint.MaxValue:
                    Into(d, x);
                    a.And32(d, (int)(uint)c);
                    return true;
                default:
                    return false;
            }
        }
        var twos = System.Numerics.BitOperations.TrailingZeroCount(c);
        var sum = c >> (twos & 63) is 3 or 5 or 9;
        if (!sum && !Small(c)) {
            return false;
        }
        var from = Source();
        if (sum) {
            a.Address(d, new Mem(from, 0, from, (byte)((c >> twos) - 1)), wide);
            if (twos > 0) {
                a.Shifted(Shift.Left, d, twos, wide);
            }
        } else {
            a.Multiply(d, from, (int)(long)c, wide);
        }
        if (wide && Wraps(o.Mode)) {
            Normalize(d, o.Kind);
        }
        return true;

        // x in its register, or loaded into d, which the instruction reads before it writes.
        Gpr Source() {
            if (Held(x)) {
                return (Gpr)HomeOf(x).Number;
            }
            Into(d, x);
            return d;
        }
    }

    /// <summary>Emits a rotate by immediate (<c>rorx</c>) or by variable count via <c>cl</c>, which <see cref="Demands"/> holds.</summary>
    void Rotate(Operation o) {
        var (x, n, size, right) = (o.Uses[0], o.Uses[1], o.Kind.Size, o.Arith == Arith.Rotr);
        if (n.IsConstant) {
            var (d, width) = (Target(o.Defines[0], Rax), 8 * size);
            var by = (int)(n.Constant % (ulong)width);
            var from = Held(x) ? (Gpr)HomeOf(x).Number : d;
            if (from == d) Into(d, x);
            a.RotateRight(d, from, right ? by : (width - by) % width, size);
            Write(o.Defines[0], d);
            return;
        }
        Into(Rax, x);
        Into(Gpr.Rcx, n);
        a.RotateByCl(right, Rax, size);
        Write(o.Defines[0], Rax);
    }

    /// <summary>Divides extended integers by nonzero constants with shifts or reciprocal multiplication (Granlund and Montgomery, 1994).</summary>
    void DivideConstant(Operation o, ulong by, bool signed) {
        var negative = signed && (long)by < 0;
        var d = negative ? 0UL - by : by;
        var x = Read(o.Uses[0], R10);
        // For operands up to 32 bits, try a 32-bit multiplier so the full product fits one word.
        var half = o.Kind.Size <= 4 ? Multiplier(32, d, signed) : null;
        if (System.Numerics.BitOperations.IsPow2(d)) {
            var log = System.Numerics.BitOperations.Log2(d);
            if (!signed || d == 1) {
                a.Move(Rdx, x);
            } else if (d <= 1 << 30) {
                a.Address(Rdx, new Mem(x, (int)d - 1));  // Bias negative values so arithmetic right shift truncates toward zero.
                a.Test(x, x);
                a.Select(Cc.NoSign, Rdx, x);
            } else {
                a.Move(Rdx, x);
                a.Shifted(Shift.ArithmeticRight, Rdx, 63);
                a.Shifted(Shift.Right, Rdx, 64 - log);
                a.Arith(Alu.Add, Rdx, x);
            }
            if (log > 0) {
                a.Shifted(signed ? Shift.ArithmeticRight : Shift.Right, Rdx, log);
            }
        } else if (half is var (part, places)) {
            if (Small(part)) {
                a.Multiply(Rdx, x, (int)part);
            } else {
                a.Move(Rdx, part);
                a.Multiply(Rdx, x);
            }
            a.Shifted(signed ? Shift.ArithmeticRight : Shift.Right, Rdx, 32 + places);
            TowardZero(x);
        } else if (!signed && o.Kind.Size <= 4) {
            // Granlund and Montgomery with 32 spare bits: m = ceil(2^64/d).
            // (m*d - 2^64)*x < d*x < 2^64, so the high word is exact.
            a.Move(Rax, ulong.MaxValue / d + 1);
            a.MultiplyWide(x, false);
        } else if (Multiplier(64, d, signed) is var (m, shift)) {
            a.Move(Rax, m);
            a.MultiplyWide(x, signed);
            if (signed && (long)m < 0) {
                a.Arith(Alu.Add, Rdx, x);  // Compensate because signed multiply interpreted m as m - 2^64.
            }
            if (shift > 0) {
                a.Shifted(signed ? Shift.ArithmeticRight : Shift.Right, Rdx, shift);
            }
            TowardZero(x);
        } else {
            // 65-bit multiplier: implicit top bit contributes x; overflow-free mean `(x - rdx)/2 + rdx` avoids carry.
            var log = System.Numerics.BitOperations.Log2(d);
            a.Move(Rax, (ulong)(2 * ((UInt128.One << (64 + log)) / d) + 1));
            a.MultiplyWide(x, false);
            a.Move(Rax, x);
            a.Arith(Alu.Sub, Rax, Rdx);
            a.Shifted(Shift.Right, Rax, 1);
            a.Arith(Alu.Add, Rdx, Rax);
            a.Shifted(Shift.Right, Rdx, log);
        }
        if (negative) {
            a.Negate(Rdx);
        }
        Write(o.Defines[0], Rdx);

        void TowardZero(Gpr x) {
            if (signed) {
                a.Move(Rax, x);
                a.Shifted(Shift.Right, Rax, 63);
                a.Arith(Alu.Add, Rdx, Rax);
            }
        }
    }

    /// <summary>Returns the first fitting m = ⌊2^(bits+shift)/d⌋ + 1 and shift passing the error test, or null (Warren, <i>Hacker’s Delight</i>, §§10-1, 10-9).</summary>
    static (ulong M, int Shift)? Multiplier(int bits, ulong d, bool signed) {
        for (var shift = 0; shift < bits; shift++) {
            var scale = UInt128.One << (bits + shift);
            var m = scale / d + 1;
            if (m >> bits != 0) {
                return null;
            }
            if (m * d - scale <= UInt128.One << (signed ? shift + 1 : shift)) {
                return ((ulong)m, shift);
            }
        }
        return null;
    }

    static (long Low, ulong High) Limits(Kind k) => ((long)Int.MinOf(k), (ulong)Int.MaxOf(k));

    void Saturate(Operation o) {
        var (x, y, k) = (o.Uses[0], o.Uses[1], o.Kind);
        var (low, high) = Limits(k);
        if (x.IsConstant && (o.Arith == Arith.Add && k != Kind.U64 || o.Arith == Arith.Mul && k.Size <= 4)) {
            (x, y) = (y, x);
        }
        var d = Target(o.Defines[0], Rax);
        if (k == Kind.U64 && o.Arith == Arith.Mul || In(y, d) && !Is(x, d)) {
            d = Rax;  // Unsigned 128-bit mul writes rdx:rax; preserve any live register read by y.
        }
        Into(d, x);
        if (k == Kind.I64 && o.Arith is Arith.Add or Arith.Sub && y.IsConstant) {
            // The constant fixes the direction even when subtracting MIN.
            var up = ((long)y.Constant >= 0) == (o.Arith == Arith.Add);
            a.Move(R10, up ? high : (ulong)low);
            With(o.Arith == Arith.Add ? Alu.Add : Alu.Sub, d, y);
            a.Select(Cc.Overflow, d, R10);
        } else if (k.Size == 8 && Selector.Signed(k)) {
            // On signed overflow, exact sign matches x (for +/-) or x^y (for *).
            a.Move(R10, d);
            if (o.Arith == Arith.Mul) {
                With(Alu.Xor, R10, y);
            }
            a.Shifted(Shift.ArithmeticRight, R10, 63);
            a.Move(R11, (ulong)long.MaxValue);
            a.Arith(Alu.Xor, R10, R11);
            if (o.Arith == Arith.Mul) {
                a.Multiply(d, Read(y, R11));
            } else {
                With(o.Arith == Arith.Add ? Alu.Add : Alu.Sub, d, y);
            }
            a.Select(Cc.Overflow, d, R10);
        } else if (Selector.Signed(k) && o.Arith is Arith.Add or Arith.Sub && y.IsConstant &&
            (o.Arith == Arith.Add || (long)y.Constant != int.MinValue)) {
            // Only one end can overflow. Compare x with that bound minus the displacement
            // in parallel with LEA. The difference fits in 64 bits, so SF alone suffices.
            var delta = o.Arith == Arith.Add ? (int)y.Constant : -(int)y.Constant;
            var bound = delta >= 0 ? (long)high : low;
            a.Arith(Alu.Cmp, d, (int)(bound - delta));
            a.Address(d, new Mem(d, delta));
            a.Move(R10, (ulong)bound);
            a.Select(delta >= 0 ? Cc.NoSign : Cc.Sign, d, R10);
        } else if (o.Arith == Arith.Add && k.Size <= 4 && !Selector.Signed(k) && y is { IsConstant: true, Constant: 1 }) {
            // Narrow unsigned operands are zero-extended. CF is one exactly below the maximum.
            a.Arith(Alu.Cmp, d, (int)high, wide: false);
            a.Arith(Alu.Adc, d, 0, wide: false);
        } else if (o.Arith == Arith.Sub && !Selector.Signed(k) && y is { IsConstant: true, Constant: 1 }) {
            a.Arith(Alu.Sub, d, 1);
            a.Arith(Alu.Adc, d, 0);
        } else if (o.Arith == Arith.Sub && !Selector.Signed(k)) {
            a.Zero(R10);
            With(Alu.Sub, d, y);
            a.Select(Cc.Below, d, R10);
        } else if (k == Kind.U64) {
            a.Move(R10, ulong.MaxValue);
            if (o.Arith == Arith.Mul) {
                a.MultiplyWide(Read(y, R11), false);
                a.Select(Cc.Overflow, d, R10);
            } else {
                With(Alu.Add, d, y);
                a.Select(Cc.Below, d, R10);
            }
        } else {
            // <=32-bit operations are exact in 64 bits; clamp the result to type bounds.
            if (o.Arith == Arith.Mul && y.IsConstant && System.Numerics.BitOperations.IsPow2(y.Constant)) {
                a.Shifted(Shift.Left, d, System.Numerics.BitOperations.Log2(y.Constant));
            } else if (o.Arith == Arith.Mul) {
                a.Multiply(d, Read(y, R10));
            } else {
                With(o.Arith == Arith.Add ? Alu.Add : Alu.Sub, d, y);
            }
            if (Selector.Signed(k)) {
                LimitSigned(d, low, high);
            } else {
                Limit(d, low, high, false);
            }
        }
        Write(o.Defines[0], d);
    }

    // For signed inputs through 32 bits even a product minus either reachable
    // bound fits i64. Test SF alone and let both comparisons read the original.
    void LimitSigned(Gpr d, long low, ulong high, long least = long.MinValue, ulong most = long.MaxValue) {
        if (most > high) {
            if (least < low) a.Move(R11, d);
            a.Move(R10, high);
            a.Arith(Alu.Cmp, d, R10);
            a.Select(Cc.NoSign, d, R10);
        }
        if (least < low) {
            a.Move(R10, (ulong)low);
            a.Arith(Alu.Cmp, most > high ? R11 : d, R10);
            a.Select(Cc.Sign, d, R10);
        }
    }

    /// <summary>Clamps <paramref name="d"/> to <c>[low, high]</c>, using <c>r10</c> as scratch.</summary>
    void Limit(Gpr d, long low, ulong high, bool signed) {
        a.Move(R10, high);
        a.Arith(Alu.Cmp, d, R10);
        a.Select(signed ? Cc.Greater : Cc.AboveEqual, d, R10);
        if (signed) {
            a.Move(R10, (ulong)low);
            a.Arith(Alu.Cmp, d, R10);
            a.Select(Cc.Less, d, R10);
        }
    }

    void Root(Operation o) {
        Into(Rax, o.Uses[0]);
        if (o.UnaryOp == UnaryOp.Isqrt && o.From is Kind.U16 or Kind.U32) {
            // Exact conversion. A nonsquare below 2^(2k) has root > 2^(-k-1) from either
            // integer. For k=8 or 16 the rounding error is at most 2^-16 or 2^-37.
            a.EstimateRoot(R11, Rax, single: o.From == Kind.U16);
        } else if (o.UnaryOp == UnaryOp.Isqrt) {
            // Round-to-nearest (Puck MXCSR) yields floor or floor+1, even dropping 1 bit above 2^63 (root error < 1/2).
            var (top, check) = (a.NewLabel(), a.NewLabel());
            a.Test(Rax, Rax);
            a.Jump(Cc.Sign, top);
            a.EstimateRoot(R11, Rax, nearest: true);
            a.Bind(check);
            Later(() => {
                a.Bind(top);
                a.Move(R10, Rax);
                a.Shifted(Shift.Right, R10, 1);
                a.Move(R11, BitConverter.DoubleToUInt64Bits(2));
                a.MoveWord(Xmm.X14, R11);
                a.EstimateRoot(R11, R10, Xmm.X14, nearest: true);
                a.Jump(check);
            });
            // The signed difference fits in 64 bits even when the estimated root squares to 2^64.
            a.Move(R10, R11);
            a.Multiply(R10, R11);
            a.Arith(Alu.Sub, Rax, R10);
            a.Shifted(Shift.ArithmeticRight, Rax, 63);
            a.Arith(Alu.Add, R11, Rax);
        } else if (o.From == Kind.U128 || o.Kind == Kind.Fixed32) {
            var done = a.NewLabel();
            if (o.Kind == Kind.Fixed32) {
                a.Shifted(Shift.Left, Rax, Fixed.FractionBits);
            } else if (o.Uses.Length == 2) {
                var large = a.NewLabel();
                Into(Rdx, o.Uses[1]);
                a.Test(Rdx, Rdx);
                a.Jump(Cc.NotEqual, large);
                a.Test(Rax, Rax);
                a.Jump(Cc.Sign, large);
                Later(() => {
                    a.Bind(large);
                    WideRoot(o);
                    a.Jump(done);
                });
            }
            a.EstimateRoot(R11, Rax);
            // For sqrt(n) < 2^40, binary64 error is below half a step. The truncated estimate q needs an increment iff n > q(q+1).
            a.Address(R10, new Mem(R11, 1));
            a.Multiply(R10, R11);
            a.Arith(Alu.Cmp, R10, Rax);
            a.Arith(Alu.Adc, R11, 0);
            a.Bind(done);
        } else {
            a.Move(R10, BitConverter.DoubleToUInt64Bits(Fixed.Scale(o.Kind)));
            a.MoveWord(Xmm.X14, R10);
            a.EstimateRoot(R11, Rax, Xmm.X14);
            if (o.Kind == Kind.Unit64) {
                UnitRoot();
            } else {
                // Same q(q+1) boundary for scaled input; only the difference needs to fit signed 64 bits even when n needs 79 bits.
                a.Shifted(Shift.Left, Rax, Fixed.FractionBits);
                a.Address(R10, new Mem(R11, 1));
                a.Multiply(R10, R11);
                a.Arith(Alu.Sub, R10, Rax);
                a.Shifted(Shift.Right, R10, 63);
                a.Arith(Alu.Add, R11, R10);
            }
        }
        Write(o.Defines[0], R11);
    }

    // For 2^31 <= sqrt(n) < MAX, estimate error < 2 + sqrt(n)*2^-49, so Newton excess (g - sqrt(n))^2/(2g) < 1/2;
    // rounding the mean half-up yields nearest or nearest + 1.
    void Newton() {
        a.Divide(R11, false, Assembler.WholeQuotient + Fixed.FractionBits);
        a.Address(R11, new Mem(Rax, 1, R11));
        a.Shifted(Shift.Right, R11, 1);
    }

    // 2^63 <= n = rdx:rax. MAX^2 = (2^62 - 1)*2^64 + 1, so any high word >= 2^62 - 1 already rounds to MAX.
    void WideRoot(Operation o) {
        var (held, done) = (a.NewLabel(), a.NewLabel());
        a.Move(R10, (1UL << 62) - 1);
        a.Arith(Alu.Cmp, Rdx, R10);
        a.Jump(Cc.AboveEqual, held);

        // Estimate sqrt(n/4) so both input words and result convert as signed i64.
        a.Move(R11, Rax);
        a.Shifted(Shift.Right, R11, 2);
        a.Move(R10, BitConverter.DoubleToUInt64Bits(1UL << 62));
        a.MoveWord(Xmm.X14, R10);
        a.EstimateRoot(R11, Rdx, Xmm.X14, low: R11);
        a.Arith(Alu.Add, R11, R11);
        Newton();

        // Decrement iff q(q-1) >= n.
        a.Address(Rax, new Mem(R11, -1));
        a.MultiplyWide(R11, false);
        With(Alu.Sub, Rax, o.Uses[0], R10);
        With(Alu.Sbb, Rdx, o.Uses[1], R10);
        a.Arith(Alu.Adc, R11, -1);
        a.Jump(done);
        a.Bind(held);
        a.Move(R11, long.MaxValue);
        a.Bind(done);
    }

    void UnitRoot() {
        var done = a.NewLabel();
        a.Test(Rax, Rax);
        a.Jump(Cc.Equal, done);
        a.Move(R10, Rax);
        a.Move(Rdx, Rax);
        a.Shifted(Shift.Right, Rdx, 2);
        a.Shifted(Shift.Left, Rax, 62);
        Newton();
        // Decrement iff q(q-1) >= n, comparing after shifting the product down by 62.
        a.Address(Rax, new Mem(R11, -1));
        a.MultiplyWide(R11, false);
        a.ShiftLeftDouble(Rdx, Rax, 2);
        a.Arith(Alu.Cmp, Rdx, R10);
        a.Arith(Alu.Adc, R11, -1);
        a.Bind(done);
    }

    void Unary(Operation o) {
        switch (o.UnaryOp) {
            case UnaryOp.Sqrt when o.Kind == Kind.Float32:
                a.Sqrt(Xmm.X15, Read(o.Uses[0], Xmm.X15));
                Write(o.Defines[0], Xmm.X15);
                return;
            case UnaryOp.Sqrt or UnaryOp.Isqrt:
                Root(o);
                return;
            case UnaryOp.Neg or UnaryOp.Abs when o.Kind == Kind.Float32:
                Into(Rax, o.Uses[0]);
                if (o.UnaryOp == UnaryOp.Neg) {
                    a.Move(R10, 0x80000000);
                    a.Arith(Alu.Xor, Rax, R10);
                } else {
                    a.And32(Rax, int.MaxValue);
                }
                Write(o.Defines[0], Rax);
                return;
            case UnaryOp.Direction:
                throw new UnreachableException("selection calls a routine for `direction`");
            case UnaryOp.Neg or UnaryOp.Abs or UnaryOp.Not or UnaryOp.Bswap or UnaryOp.Popcount or UnaryOp.Lzcnt or UnaryOp.Tzcnt:
                break;
            default:
                throw new UnreachableException($"`{o.UnaryOp}` has no arm");
        }
        var d = Target(o.Defines[0], Rax);
        switch (o.UnaryOp) {
            case UnaryOp.Abs: {
                var negated = Fresh(R10);
                Into(d, o.Uses[0]);
                a.Move(negated, d);
                a.Negate(negated);
                a.Select(Cc.NoSign, d, negated);
                break;
            }
            case UnaryOp.Bswap:
                Into(d, o.Uses[0]);
                a.SwapBytes(d, Math.Max(4, o.Kind.Size));
                if (o.Kind == Kind.U16) {
                    a.Shifted(Shift.Right, d, 16);
                }
                break;
            case UnaryOp.Popcount:
                a.CountOnes(d, Read(o.Uses[0], Rax), o.Kind.Size);
                break;
            case UnaryOp.Lzcnt:
                a.LeadingZeros(d, Read(o.Uses[0], Rax), o.Kind.Size);
                break;
            case UnaryOp.Tzcnt:
                a.TrailingZeros(d, Read(o.Uses[0], Rax), o.Kind.Size);
                break;
            case UnaryOp.Neg:
                Into(d, o.Uses[0]);
                a.Negate(d);
                break;
            case UnaryOp.Not when o.Kind == Kind.Bool:
                Into(d, o.Uses[0]);
                a.Arith(Alu.Xor, d, 1);
                break;
            case UnaryOp.Not when o.Kind is Kind.U8 or Kind.U16:
                Into(d, o.Uses[0]);
                a.Arith(Alu.Xor, d, o.Kind == Kind.U8 ? byte.MaxValue : ushort.MaxValue, wide: false);
                break;
            case UnaryOp.Not:
                Into(d, o.Uses[0]);
                // Complementing the extended sign bits preserves sign extension.
                a.Not(d, wide: o.Kind != Kind.U32);
                break;
            case UnaryOp.Sqrt or UnaryOp.Isqrt or UnaryOp.Direction:
            default:
                throw new UnreachableException($"`{o.UnaryOp}` has no arm");
        }
        if (o.Kind == Kind.Unit64) {
            var most = Fresh(R10);
            a.Move(most, MaxFixed);
            a.Select(Cc.Overflow, d, most);
        }
        Write(o.Defines[0], d);
    }

    // ---- fixed point (spec/arithmetic.md §2)

    /// <summary>Emits a cold block setting <c>rax</c> to the endpoint selected by the sign mask. The negative endpoint is MIN for unit64 and −MAX for fixed64.</summary>
    void Saturated(Gpr sign, Label from, Label back, bool unit) => Later(() => {
        a.Bind(from);
        a.Move(Rax, MaxFixed);
        a.Arith(Alu.Xor, Rax, sign);
        if (!unit) a.Arith(Alu.Sub, Rax, sign);
        a.Jump(back);
    });

    void FixedArith(Operation o) {
        var (x, y) = (o.Uses[0], o.Uses[1]);
        var narrow = o.Kind == Kind.Fixed32;
        var unit = o.Kind == Kind.Unit64;
        var bits = Fixed.Bits(o.From);
        switch (o.Arith) {
            case Arith.Add or Arith.Sub when o.Mode == Mode.Wrap || o.Fits == Operation.FixedFit.Result:
                IntegerArith(o);
                return;
            case Arith.Add or Arith.Sub:
                Into(Rax, x);
                With(o.Arith == Arith.Add ? Alu.Add : Alu.Sub, Rax, y);
                if (narrow) {
                    Limit(Rax, -int.MaxValue, int.MaxValue, true);
                } else {
                    // Overflow flips the sign bit, so the exact sign is its complement; fixed64 excludes long.MinValue.
                    var (over, least, done) = (a.NewLabel(), a.NewLabel(), a.NewLabel());
                    a.Jump(Cc.Overflow, over);
                    if (!unit) {
                        a.Arith(Alu.Cmp, Rax, 1);
                        a.Jump(Cc.Overflow, least);
                    }
                    a.Bind(done);
                    Later(() => {
                        a.Bind(over);
                        a.Shifted(Shift.ArithmeticRight, Rax, 63);
                        a.Not(Rax);
                        a.Move(R10, MaxFixed);
                        a.Arith(Alu.Xor, R10, Rax);
                        if (!unit) a.Arith(Alu.Sub, R10, Rax);
                        a.Move(Rax, R10);
                        a.Jump(done);
                        if (!unit) {
                            a.Bind(least);
                            a.Arith(Alu.Add, Rax, 1);
                            a.Jump(done);
                        }
                    });
                }
                break;
            case Arith.Mul when o.Kind == Kind.Fixed64 && o.From == Kind.Fixed64 &&
                (x.IsConstant || y.IsConstant) && (long)(x.IsConstant ? x : y).Constant % Fixed.One == 0: {
                // An integral factor cancels the scale exactly. IMUL detects overflow
                // but accepts MIN, reachable only with a power-of-two magnitude.
                var factor = (long)(x.IsConstant ? x : y).Constant / Fixed.One;
                Into(Rax, x.IsConstant ? y : x);
                var check = o.Fits == Operation.FixedFit.Check;
                if (check) {
                    a.Move(R10, Rax);
                    a.Shifted(Shift.ArithmeticRight, R10, 63);
                    if (factor < 0) a.Not(R10);
                }
                if (Small((ulong)factor)) {
                    a.Multiply(Rax, Rax, (int)factor);
                } else {
                    a.Move(R11, (ulong)factor);
                    a.Multiply(Rax, R11);
                }
                if (check) {
                    var (over, done) = (a.NewLabel(), a.NewLabel());
                    a.Jump(Cc.Overflow, over);
                    if (System.Numerics.BitOperations.IsPow2((ulong)Math.Abs(factor))) {
                        a.Arith(Alu.Cmp, Rax, 1);
                        a.Jump(Cc.Overflow, over);
                    }
                    a.Bind(done);
                    Saturated(R10, over, done, false);
                }
                break;
            }
            case Arith.Mul when x == Operand.Const(1UL << (bits - 1)) || y == Operand.Const(1UL << (bits - 1)):
                // Multiplying by 1/2: increment floor only on odd ties; shift first so even MAX cannot overflow.
                Into(Rax, x == Operand.Const(1UL << (bits - 1)) ? y : x);
                a.Move(R10, Rax);
                a.And32(R10, 1);
                a.Shifted(Shift.ArithmeticRight, Rax, 1);
                a.Arith(Alu.And, R10, Rax);
                a.Arith(Alu.Add, Rax, R10);
                break;
            case Arith.Mul when narrow || o.Fits == Operation.FixedFit.Product: {
                var d = Target(o.Defines[0], Rax);
                if (!y.IsConstant || !ByConstant(o, d, x, y.Constant, true)) {
                    d = Rax;
                    Into(d, x);
                    a.Multiply(d, Read(y, R10));
                }
                RoundHalfToEven(d);
                a.Shifted(Shift.ArithmeticRight, d, 16);
                if (o.Fits == Operation.FixedFit.Check) {
                    Limit(d, -int.MaxValue, int.MaxValue, true);
                }
                Write(o.Defines[0], d);
                return;
            }
            case Arith.Mul: {
                Into(Rax, x);                                          // rdx:rax = the exact product
                MultiplyRax(y);
                RoundHalfToEven(Rax, bits);
                a.Arith(Alu.Adc, Rdx, 0);
                var high = o.Fits == Operation.FixedFit.Check ? R11 : Rdx;
                a.Move(high, Rdx);
                a.Shifted(Shift.Left, high, 64 - bits);
                a.Shifted(Shift.Right, Rax, bits);
                a.Arith(Alu.Or, Rax, high);
                if (o.Fits == Operation.FixedFit.Result) {
                    break;
                }
                a.Move(R10, Rdx);
                a.Shifted(Shift.ArithmeticRight, R10, 63);
                a.Shifted(Shift.ArithmeticRight, Rdx, bits - 1);       // the remaining bits are all its sign,
                var (over, done) = (a.NewLabel(), a.NewLabel());
                a.Arith(Alu.Cmp, Rdx, R10);
                a.Jump(Cc.NotEqual, over);                             // or it is past 63 bits
                if (!unit) {
                    a.Arith(Alu.Cmp, Rax, 1);
                    a.Jump(Cc.Overflow, over);                         // or it is MIN
                }
                a.Bind(done);
                Saturated(R10, over, done, unit);
                break;
            }
            case Arith.Div:
                FixedDivide(x, y, narrow, unit, bits, o.Fits == Operation.FixedFit.PositiveDivisor);
                break;
            case Arith.Rem or Arith.Min or Arith.Max or Arith.And or Arith.Or or Arith.Xor or Arith.Shl or Arith.Shr or Arith.Rotl or Arith.Rotr:
            default:
                throw new UnreachableException($"`{o.Arith}` is not fixed-point arithmetic");
        }
        Write(o.Defines[0], Rax);
    }

    /// <summary>Adds half-step minus 1 plus the tie bit (via <c>bt</c> + <c>adc</c>), leaving carry in CF for the high word.</summary>
    void RoundHalfToEven(Gpr low, int bits = 16) {
        a.BitTest(low, bits);
        if (bits == 16) a.Arith(Alu.Adc, low, 0x7FFF);
        else {
            a.Move(R10, (1UL << (bits - 1)) - 1);
            a.Arith(Alu.Adc, low, R10);
        }
    }

    /// <summary>
    /// Computes <c>RNE(x × scale / y)</c> via unsigned 128-by-64 division on magnitudes, rounding by comparing <c>2*rem</c> against
    /// <c>|y|</c> and restoring sign.
    /// </summary>
    void FixedDivide(Operand x, Operand y, bool narrow, bool unit, int bits, bool positive) {
        Into(R11, y);
        Into(Rax, x);
        a.Move(R10, Rax);
        if (!positive) a.Arith(Alu.Xor, R10, R11);
        a.Shifted(Shift.ArithmeticRight, R10, 63);     // r10 = the quotient's sign, spread
        Magnitude(Rax);
        if (!positive) Magnitude(R11);
        var (over, done) = (a.NewLabel(), a.NewLabel());
        if (narrow) {
            a.Shifted(Shift.Left, Rax, 16);
            a.Zero(Rdx);
        } else {
            a.Move(Rdx, Rax);
            a.Shifted(Shift.Right, Rdx, 64 - bits);
            a.Shifted(Shift.Left, Rax, bits);
            a.Arith(Alu.Cmp, Rdx, R11);
            a.Jump(Cc.AboveEqual, over);               // Quotient >= 2^64 would trap div; saturate instead.
        }
        a.Divide(R11, false, bits);
        if (!narrow) {
            a.Test(Rax, Rax);
            a.Jump(Cc.Sign, over);
        }
        // Round up if 2*rem + odd > |y|. Safe in u64 because |y| <= 2^63.
        a.BitTest(Rax, 0);
        a.Arith(Alu.Adc, Rdx, Rdx);
        a.Arith(Alu.Cmp, R11, Rdx);
        a.Arith(Alu.Adc, Rax, 0);
        if (narrow) {
            a.Move(Rdx, int.MaxValue);
            a.Arith(Alu.Cmp, Rax, Rdx);
            a.Select(Cc.AboveEqual, Rax, Rdx);
        }
        // Rounding up to 2^63 would require |x| S = |y| 2^63 - r, with S = 2^bits and 0 < r <= |y|/2.
        // Since S divides r, |y| >= 2S and |x| >= 2^64 - 1, beyond either input type.
        a.Arith(Alu.Xor, Rax, R10);
        a.Arith(Alu.Sub, Rax, R10);
        a.Bind(done);
        if (!narrow) {
            Saturated(R10, over, done, unit);
        }
    }

    /// <summary>Computes <c>|d|</c> in place, leaving the sign mask in <c>rdx</c>.</summary>
    void Magnitude(Gpr d) {
        a.Move(Rdx, d);
        a.Shifted(Shift.ArithmeticRight, Rdx, 63);
        a.Arith(Alu.Xor, d, Rdx);
        a.Arith(Alu.Sub, d, Rdx);
    }

    // ---- conversions

    void Convert(Operation o) {
        var (x, from, to) = (o.Uses[0], o.From, o.Kind);
        if (to == Kind.Float32) {
            ToFloat(o);
            return;
        }
        var d = o.ConvertOp is ConvertOp.Floor or ConvertOp.Wrap or ConvertOp.Narrow ? Target(o.Defines[0], Rax) : Rax;
        if (Selector.Wide(from)) {
            // An unshifted pair fits i64 if the high word sign-extends the low word. Handle overflow in a cold block.
            // The test's temp holds the bound in the cold block too (Emitter.Narrowing); shifted, the high word is apart from d.
            var (high, over, back, t) = (o.Uses[1], a.NewLabel(), a.NewLabel(), Fresh(R11));
            if (o.Uses is [_, _, { IsConstant: true, Constant: var cut }, ..]) {
                // After shifting, the discarded high bits must all equal the retained sign bit (high >> (cut - 1) is 0 or -1).
                var (up, stay) = (Read(high, R10), 64 - (int)cut);
                Into(d, x);
                a.Shifted(Shift.Right, d, (int)cut);
                a.Move(t, up);
                a.Shifted(Shift.ArithmeticRight, t, 63 - stay);
                a.Arith(Alu.Add, t, 1);
                a.Arith(Alu.Cmp, t, 1);
                a.Jump(Cc.Above, over);
                if (stay <= 3) {
                    a.Address(d, new Mem(d, 0, up, (byte)(1 << stay)));
                } else {
                    a.Move(t, up);
                    a.Shifted(Shift.Left, t, stay);
                    a.Arith(Alu.Or, d, t);
                }
            } else {
                Into(t, x);
                a.Shifted(Shift.ArithmeticRight, t, 63);
                With(Alu.Cmp, t, high, R10);
                a.Jump(Cc.NotEqual, over);
                Into(d, x);
            }
            a.Bind(back);
            Later(() => {
                a.Bind(over);
                Into(d, high);
                a.Shifted(Shift.ArithmeticRight, d, 63);
                a.Move(t, long.MaxValue);
                a.Arith(Alu.Xor, d, t);
                a.Jump(back);
            });
            Write(o.Defines[0], d);
            return;
        }
        switch (o.ConvertOp) {
            case ConvertOp.Raw:
                Into(Rax, x);
                a.Move(R10, unchecked((ulong)-long.MaxValue));
                a.Arith(Alu.Cmp, Rax, R10);
                a.Select(Cc.Less, Rax, R10);
                break;
            case ConvertOp.Convert when from == Kind.Snorm16:
                // v * 65536 / 32767 = 2v + 2v / 32767; second term rounds to (|v| + 8192) >> 14 with v's sign.
                Into(Rax, x);
                Magnitude(Rax);                                        // rdx = the sign, spread
                a.Move(R10, (ulong)short.MaxValue);
                a.Arith(Alu.Cmp, Rax, R10);
                a.Select(Cc.AboveEqual, Rax, R10);                     // -32768 reads as -32767
                a.Address(R10, new Mem(Rax, 8192));
                a.Shifted(Shift.Right, R10, 14);
                a.Address(Rax, new Mem(R10, 0, Rax, 2));
                a.Arith(Alu.Xor, Rax, Rdx);
                a.Arith(Alu.Sub, Rax, Rdx);
                break;
            case ConvertOp.Convert when to == Kind.Unit64: {
                Into(Rax, x);
                var shift = from == Kind.Fixed64 ? 46 : 62;
                if (o.Fits == Operation.FixedFit.Result) {
                    a.Shifted(Shift.Left, Rax, shift);
                    break;
                }
                a.Move(Rdx, Rax);
                a.Shifted(Shift.Left, Rax, shift);
                a.Move(R10, MaxFixed);
                a.Arith(Alu.Cmp, Rdx, (int)(long.MaxValue >> shift));
                a.Select(from == Kind.U64 ? Cc.Above : Cc.Greater, Rax, R10);
                if (from != Kind.U64) {
                    a.Move(R10, 1UL << 63);
                    a.Arith(Alu.Cmp, Rdx, (int)(long.MinValue >> shift));
                    a.Select(Cc.Less, Rax, R10);
                }
                break;
            }
            case ConvertOp.Convert when from == Kind.U64:
                Into(Rax, x);
                a.Move(R10, to == Kind.Fixed64 ? MaxFixed >> 16 : int.MaxValue >> 16);
                a.Move(Rdx, Rax);
                a.Shifted(Shift.Left, Rax, 16);
                a.Move(R11, to == Kind.Fixed64 ? MaxFixed : int.MaxValue);
                a.Arith(Alu.Cmp, R10, Rdx);
                a.Select(Cc.Below, Rax, R11);
                break;
            case ConvertOp.Convert when from != Kind.Unit64: {
                // Clamp integers exceeding the fixed-point whole range; smaller integers convert exactly.
                Into(Rax, x);
                if (from.Size < 8 && to == Kind.Fixed64) {
                    a.Shifted(Shift.Left, Rax, 16);
                    break;
                }
                a.Move(Rdx, Rax);
                a.Shifted(Shift.ArithmeticRight, Rdx, 63);
                a.Move(R11, to == Kind.Fixed64 ? MaxFixed : int.MaxValue);
                a.Arith(Alu.Xor, R11, Rdx);
                a.Arith(Alu.Sub, R11, Rdx);                            // ±MAX by x's sign
                a.Move(R10, Rax);
                a.Arith(Alu.Xor, R10, Rdx);
                a.Arith(Alu.Sub, R10, Rdx);                            // |x|; MIN's stays MIN, which is above as unsigned
                a.Shifted(Shift.Left, Rax, 16);
                a.Move(Rdx, (to == Kind.Fixed64 ? MaxFixed : int.MaxValue) >> 16);
                a.Arith(Alu.Cmp, Rdx, R10);
                a.Select(Cc.Below, Rax, R11);
                break;
            }
            case ConvertOp.Round:
            case ConvertOp.Convert: {  // from unit64: every other source is taken above
                var bits = o.ConvertOp == ConvertOp.Round ? Fixed.Bits(from) : 46;
                Into(Rax, x);
                if (o.Fits == Operation.FixedFit.Result) {
                    RoundHalfToEven(Rax, bits);
                    a.Shifted(Shift.ArithmeticRight, Rax, bits);
                    break;
                }
                a.Move(Rdx, Rax);
                a.Shifted(Shift.ArithmeticRight, Rax, bits);
                a.Shifted(Shift.Left, Rdx, 64 - bits);
                a.Shifted(Shift.Right, Rdx, 64 - bits);
                a.Move(R10, (1UL << (bits - 1)) - 1);
                a.BitTest(Rax, 0);
                a.Arith(Alu.Adc, Rdx, R10);
                a.Shifted(Shift.Right, Rdx, bits);
                a.Arith(Alu.Add, Rax, Rdx);
                break;
            }
            case ConvertOp.Floor:
                Into(d, x);
                a.Shifted(Shift.ArithmeticRight, d, Fixed.Bits(from));
                break;
            case ConvertOp.Wrap:
                if (to.Size < 8) {
                    a.Extend(d, Through(x, d), to.Size, Selector.Signed(to));
                } else {
                    Into(d, x);
                }
                break;
            case ConvertOp.Narrow when to == Kind.Fixed32:
                Into(d, x);
                Limit(d, -int.MaxValue, int.MaxValue, true);
                break;
            case ConvertOp.Narrow: {
                var (low, high) = Limits(to);
                Into(d, x);
                if (!Selector.Signed(from)) {
                    Limit(d, 0, high, false);
                } else if (from.Size <= 4) {
                    var (least, most) = Limits(from);
                    LimitSigned(d, low, high, least, most);
                } else {
                    Limit(d, low, Math.Min(high, long.MaxValue), true);
                }
                break;
            }
            default:
                throw new UnreachableException($"`{o.ConvertOp}` from `{from}` to `{to}` has no arm");
        }
        Write(o.Defines[0], d);
    }

    void ToFloat(Operation o) {
        var x = Xmm.X15;
        if (o.From == Kind.U64) {
            // Above 2^63, halve with a sticky low bit for single rounding, convert signed, and double.
            var (high, done) = (a.NewLabel(), a.NewLabel());
            Into(Rax, o.Uses[0]);
            a.Test(Rax, Rax);
            a.Jump(Cc.Sign, high);
            a.Convert(x, Rax);
            a.Bind(done);
            Later(() => {
                a.Bind(high);
                a.Move(R10, Rax);
                a.And32(R10, 1);
                a.Shifted(Shift.Right, Rax, 1);
                a.Arith(Alu.Or, Rax, R10);
                a.Convert(x, Rax);
                a.Arith(Sse.Add, x, x);
                a.Jump(done);
            });
        } else {
            a.Zero(x);
            a.Convert(x, Read(o.Uses[0], Rax));
            var scale = o.From.IsFixed ? 1f / Fixed.Scale(o.From) : 1f;
            if (o.From == Kind.Snorm16) {
                By(Sse.Div, 32767f);
                By(Sse.Max, -1f);
            } else if (scale != 1f) {
                By(Sse.Mul, scale);
            }
        }
        Write(o.Defines[0], x);

        void By(Sse op, float constant) {
            a.Move(Rax, (uint)BitConverter.SingleToInt32Bits(constant));
            a.Move(Xmm.X14, Rax);
            a.Arith(op, x, Xmm.X14);
        }
    }

    // ---- comparisons and choices

    static Cc Condition(Cmp c, bool signed) => c switch {
        Cmp.Eq => Cc.Equal, Cmp.Ne => Cc.NotEqual,
        Cmp.Lt => signed ? Cc.Less : Cc.Below, Cmp.Le => signed ? Cc.LessEqual : Cc.BelowEqual,
        Cmp.Gt => signed ? Cc.Greater : Cc.Above, Cmp.Ge => signed ? Cc.GreaterEqual : Cc.AboveEqual,
    };

    static Cc Not(Cc c) => (Cc)((int)c ^ 1);

    /// <summary>
    /// Compares the first two operands (four words for a pair) and returns the matching condition code.
    /// Equal extension on both sides lets registers holding integers up to 32 bits compare at 32 bits.
    /// </summary>
    Cc Compared(Operation o) {
        stands = null;
        var k = o.Compares;
        if (Selector.Wide(k)) {
            return PairCompared(o);
        }
        var (x, y, size) = (o.Uses[0], o.Uses[1], k.Size);
        if (x.IsRegister && f.IsFloat[x.Register]) {
            // Test all lanes of a packed vector against zero (vptest/ptest).
            var whole = Read(x, Xmm.X14);
            if (size == 8) {
                a.Whole(0x3817, whole, Xmm.X0, whole);
            } else {
                a.Packed(0x3817, whole, whole);
            }
        } else if (o.Tests) {
            Shared(x, y, size);
        } else if (x.IsMemory) {
            var at = At(x);
            if (Immediate(y, size)) {
                a.Arith(Alu.Cmp, at, (int)(long)y.Constant, size);
            } else {
                a.Arith(Alu.Cmp, at, Read(y, Rax), size);
            }
        } else if (x.IsRegister && !Held(x) && Immediate(y, size)) {
            // Against 0 this sets the flags SignOf's test would, and the usual condition reads them alike.
            a.Arith(Alu.Cmp, Slot(HomeOf(x).Number), (int)(long)y.Constant, size);
        } else if (y is { IsConstant: true, Constant: 0 } && (o.Cmp is Cmp.Eq or Cmp.Ne || Selector.Signed(k) && o.Cmp is Cmp.Lt or Cmp.Ge)) {
            a.SignOf(Read(x, Rax), size == 8);
            return o.Cmp switch { Cmp.Lt => Cc.Sign, Cmp.Ge => Cc.NoSign, Cmp.Eq or Cmp.Ne => Condition(o.Cmp, true), Cmp.Le or Cmp.Gt => throw new UnreachableException($"`{o.Cmp}` does not test the sign") };
        } else {
            With(Alu.Cmp, Read(x, Rax), y, wide: size == 8);
        }
        return Condition(o.Cmp, Selector.Signed(k));
    }

    /// <summary>Emits <c>test</c> on the bitwise intersection of <paramref name="x"/> and <paramref name="y"/>.</summary>
    void Shared(Operand x, Operand y, int size) {
        if (y.IsMemory) {
            (x, y) = (y, x);
        }
        if (x.IsMemory) {
            var at = At(x);
            if (Immediate(y, size)) {
                a.Test(at, (int)(long)y.Constant, size);
            } else {
                a.Test(at, Read(y, Rax), size);
            }
        } else if (x.IsRegister && !Held(x) && Immediate(y, size)) {
            a.Test(Slot(HomeOf(x).Number), (int)(long)y.Constant, size);
        } else if (y.IsConstant && (y.Constant <= uint.MaxValue || Small(y.Constant))) {
            a.Test(Read(x, Rax), (int)(long)y.Constant, y.Constant <= byte.MaxValue ? 1 : y.Constant <= uint.MaxValue ? 4 : 8);
        } else {
            a.Test(Read(x, Rax), Read(y, R10));
        }
    }

    /// <summary>
    /// Orders <c>ucomiss</c> operands so ordered inequalities use above or above-or-equal, both false for NaN.
    /// Callers check parity for equality and inequality so only <c>!=</c> holds for unordered operands.
    /// </summary>
    Cc FloatCompared(Operation o) {
        var (x, y) = (Read(o.Uses[0], Xmm.X14), Read(o.Uses[1], Xmm.X15));
        if (o.Cmp is Cmp.Lt or Cmp.Le) {
            a.Compare(y, x);
        } else {
            a.Compare(x, y);
        }
        return o.Cmp switch { Cmp.Eq => Cc.Equal, Cmp.Ne => Cc.NotEqual, Cmp.Lt or Cmp.Gt => Cc.Above, Cmp.Le or Cmp.Ge => Cc.AboveEqual };
    }

    void FloatCompare(Operation o) {
        var c = FloatCompared(o);
        a.SetByte(c, Rax);
        if (o.Cmp is Cmp.Eq or Cmp.Ne) {
            a.SetByte(o.Cmp == Cmp.Eq ? Cc.NoParity : Cc.Parity, Rdx);
            if (o.Cmp == Cmp.Eq) {
                a.AndByte(Rax, Rdx);
            } else {
                a.OrByte(Rax, Rdx);
            }
        }
        a.Extend(Rax, Rax, 1, false);
        Write(o.Defines[0], Rax);
    }

    void JumpUnless(Operation o) {
        var label = labels[To(o)];
        if (o.Kind != Kind.Float32) {
            a.Jump(Not(Tested(o)), label, o.Guessed, o.Taken);
            return;
        }
        var c = FloatCompared(o);
        if (o.Cmp == Cmp.Eq) {
            a.Jump(Cc.Parity, label);
            a.Jump(Cc.NotEqual, label, o.Guessed);
        } else if (o.Cmp == Cmp.Ne) {
            var differs = a.NewLabel();
            a.Jump(Cc.Parity, differs);
            a.Jump(Cc.Equal, label, o.Guessed);
            a.Bind(differs);
        } else {
            a.Jump(Not(c), label, o.Guessed);
        }
    }

    /// <summary>The last select or jump emitted and its condition code, if the flags of its comparison still stand.</summary>
    (Operation By, Cc Flags)? stands;

    /// <summary>
    /// The condition code of a select's or jump's comparison, read from the flags where those of the same operands still stand: <c>a != b</c>
    /// and then <c>a &lt; b</c> compare once. A pair's flags answer only the relation they were made for.
    /// </summary>
    Cc Tested(Operation o) {
        var at = Selector.Wide(o.Compares) ? 4 : 2;  // Skip compared operands; memory-base operands follow the pair.
        var c = stands is var (by, flags) && by.Compares == o.Compares && by.Tests == o.Tests && by.Uses.AsSpan(0, at).SequenceEqual(o.Uses.AsSpan(0, at)) && (by.Cmp == o.Cmp || at == 2)
            ? by.Cmp == o.Cmp ? flags : Condition(o.Cmp, Selector.Signed(o.Compares)) : Compared(o);
        stands = o.Uses.Take(at).Any(u => u.IsMemory || u.IsRegister && o.Defines.Contains(u.Register)) ? null : (o, c);
        return c;
    }

    /// <summary>Emits a flag-driven conditional move (<c>cmov</c>); staging moves preserve flags for reuse across adjacent selects.</summary>
    void Select(Operation o) {
        var at = Selector.Wide(o.Compares) ? 4 : 2;  // Skip compared operands; memory-base operands follow the pair.
        var (then, otherwise) = (o.Uses[at], o.Uses[at + 1]);
        var c = Tested(o);
        if (o.Kind == Kind.Float32) {
            ParallelMove.Emit(a, [(Spot.Of(Rax), SpotOf(otherwise)), (Spot.Of(R10), SpotOf(then))]);
            a.Select(c, Rax, R10);
            Write(o.Defines[0], Rax);
            return;
        }
        var d = Target(o.Defines[0], Rax);
        // The cmov takes a value and not a constant: the constant goes into the result first, unless the value lives there.
        if (In(then, d) || !then.IsRegister && otherwise.IsRegister && !In(otherwise, d)) {
            (then, otherwise, c) = (otherwise, then, Not(c));
        }
        Into(d, otherwise);
        if (then.IsRegister && !Held(then)) {
            a.Select(c, d, Slot(HomeOf(then).Number));
        } else {
            a.Select(c, d, Read(then, Again(R10)));
        }
        Write(o.Defines[0], d);
    }

    // ---- floats

    void FloatArith(Operation o) {
        var d = Target(o.Defines[0], Xmm.X15);
        var y = Read(o.Uses[1], Xmm.X14);
        if (y == d) {
            a.Move(Xmm.X14, y);
            y = Xmm.X14;
        }
        Into(d, o.Uses[0]);
        a.Arith(o.Arith switch {
            Arith.Add => Sse.Add, Arith.Sub => Sse.Sub, Arith.Mul => Sse.Mul, Arith.Div => Sse.Div, Arith.Min => Sse.Min, Arith.Max => Sse.Max,
            Arith.Rem or Arith.And or Arith.Or or Arith.Xor or Arith.Shl or Arith.Shr or Arith.Rotl or Arith.Rotr => throw new UnreachableException($"`{o.Arith}` on float32"),
        }, d, y);
        Write(o.Defines[0], d);
    }
}
