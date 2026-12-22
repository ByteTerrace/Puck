using System.Runtime.InteropServices;
using Puck.Formats;

namespace Puck.Compiler.X64;

/// <summary>
/// Final assignment of a virtual register: a physical register, or an 8-byte stack slot.
/// </summary>
/// <remarks>
/// For spilled packed vectors (2 or 4 contiguous 8-byte slots), <see cref="Number"/> is the highest slot index,
/// corresponding to the lowest memory address below <c>rbp</c>.
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct Home(bool InRegister, int Number);

/// <summary>
/// Has <c>src/compiler/registers.puck</c> choose where each value of a function lives. This tells it what each operation reads, writes and
/// asks of the registers (<see cref="Emitter.Demands"/>), and what it would like to share.
/// </summary>
public static class Allocator {
    /// <summary>8-byte slots a function keeps for <see cref="ParallelMove"/> to borrow a register into when a copy finds none free (<see cref="Spare.SlotBytes"/>).</summary>
    public const int ParkSlots = Spare.SlotBytes / 8;
    /// <summary>For tests: the registers allocation may use, as a <see cref="Demand"/> mask, to force pressure.</summary>
    public static readonly AsyncLocal<ulong?> Narrow = new();

    /// <summary>The places of a function's values: slots, registers to save, and by operation its temps (general registers, then vector registers, as numbers) and its reloads.</summary>
    /// <remarks>
    /// <see cref="Reloads"/> lists, for each operation that takes a spilled value only in a register (copies, calls, returns, parameters and loop back-edges
    /// aside, which take slots as they are), the register it has there: loaded from the slot before the operation, stored to it after.
    /// </remarks>
    public sealed record Result(Home[] Homes, int Slots, Gpr[] Saved, int[]?[] Temps, Reload[]?[] Reloads) {
        /// <summary>How many times allocation ran before every reload had a register.</summary>
        public int Rounds { get; init; } = 1;
        /// <summary>For each copy, call, return and parameter list: the registers no value holds at its read or its definition, which it
        /// may stage through (general in bits 0 to 15, vector from <see cref="Demand.Vectors"/>); 0 for any other operation.</summary>
        public ulong[] Free { get; init; } = [];
        /// <summary>The first of <see cref="ParkSlots"/> slots kept for a copy with too few registers free of a class, or -1.</summary>
        public int Parked { get; init; } = -1;
    }

    /// <summary>A spilled value one operation reads (<see cref="Before"/>) or writes (<see cref="After"/>) in a register of its class.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public readonly record struct Reload(int Value, int Register, bool Before, bool After);

    // ---- what src/compiler/machine.puck calls these, as they lie in memory

    [StructLayout(LayoutKind.Sequential)]
    internal struct Step { public int First, Defines, Uses, Label; public uint Reading, Writing, Named; public What What; public Trait Traits; public byte Temps, VectorTemps; }
    [StructLayout(LayoutKind.Sequential)]
    internal record struct Operand(int Value, byte Wish = 255, Ask Asks = Ask.None);
    [StructLayout(LayoutKind.Sequential)]
    internal record struct Shape(byte Slots, byte Vector);
    [StructLayout(LayoutKind.Sequential)]
    struct Given { public int Temps, Reloads, Count; public uint Free; }
    internal enum What : byte { Plain, Label, Jump, Branch, Turn, Leave, Stop, Copy, Enter, Call }
    [Flags] internal enum Trait : byte { None, Moves = 1, Beside = 2, Reads = 4 }
    [Flags] internal enum Ask : byte { None, Register = 1, AfterFirst = 2, AfterSecond = 4, LikeFirst = 8, LikeSecond = 16 }

    /// <summary>Assigns physical homes to all virtual registers of <paramref name="f"/>, and puts its operations in the order that was chosen for them.</summary>
    public static Result Allocate(MachineFunction f) {
        var ops = f.Operations;
        var (steps, operands) = (new Step[ops.Count], new List<Operand>(4 * ops.Count));
        for (var i = 0; i < steps.Length; i++) {
            steps[i] = Told(f, i, operands);
        }
        var shapes = new Shape[f.Slots.Count];
        for (var v = 0; v < shapes.Length; v++) shapes[v] = new((byte)f.Slots[v], f.IsFloat[v] ? (byte)1 : (byte)0);
        return Front.Settled(steps, CollectionsMarshal.AsSpan(operands), shapes, f.Labels, (uint)(Narrow.Value ?? uint.MaxValue), c => {
            if (c.Fault != 0) {
                throw new InvalidOperationException($"{f.Name}: " + c.Fault switch {
                    1 => "no memory to choose registers in", 2 => $"operation {c.Step} ({ops[c.Step].Code}) has no register free for a temp",
                    3 => $"operation {c.Step} ({ops[c.Step].Code}) holds every register a reload could take", _ => $"after {c.Rounds} rounds some reload still has no register",
                });
            }
            var order = c.Order.Of<int>();
            if (order.Length > 0) {
                var (was, told) = (ops.ToArray(), steps.ToArray());
                for (var i = 0; i < was.Length; i++) (ops[i], steps[i]) = (was[order[i]], told[order[i]]);
            }
            var given = c.Given.Of<Given>();
            var chosen = c.Temps.Of<int>();
            var moved = c.Reloads.Of<Reload>();
            var (temps, reloads, free) = (new int[]?[steps.Length], new Reload[]?[steps.Length], new ulong[steps.Length]);
            for (var i = 0; i < steps.Length; i++) {
                var g = given[i];
                free[i] = g.Free;
                if (steps[i].Temps + steps[i].VectorTemps is var t and > 0) temps[i] = Array.ConvertAll(chosen.Slice(g.Temps, t).ToArray(), Own);
                if (g.Count > 0) reloads[i] = Array.ConvertAll(moved.Slice(g.Reloads, g.Count).ToArray(), r => r with { Register = Own(r.Register) });
            }
            var saved = Enumerable.Range(0, 16).Where(r => (c.Saved >> r & 1) != 0).Select(r => (Gpr)r);
            return new Result(Array.ConvertAll(c.Homes.Of<Home>().ToArray(), h => h.InRegister ? h with { Number = Own(h.Number) } : h), c.Slots, [.. saved], temps, reloads) { Rounds = c.Rounds, Free = free, Parked = c.Parked };
        });
    }

    /// <summary>The number of a register among its kind, as the emitter knows it.</summary>
    static int Own(int register) => register % Demand.Vectors;

    /// <summary>What operation <paramref name="i"/> of <paramref name="f"/> asks of the registers. Its operands go behind <paramref name="operands"/>.</summary>
    static Step Told(MachineFunction f, int i, List<Operand> operands) {
        var o = f.Operations[i];
        var d = Emitter.Demands(o);
        var step = new Step {
            First = operands.Count, Defines = o.Defines.Length, Uses = o.Uses.Length, Label = o.Number, Reading = (uint)(d.Read | d.Clobbered), Writing = (uint)(d.Written | d.Clobbered),
            What = o.Code switch {
                Code.Label => What.Label, Code.Jump => What.Jump, Code.JumpUnless => What.Branch, Code.Turn => What.Turn, Code.Return => What.Leave, Code.Fault => What.Stop,
                Code.Moves => What.Copy, Code.Parameters => What.Enter, Code.Call => What.Call, _ => What.Plain,
            },
            Temps = (byte)d.Temps, VectorTemps = (byte)d.VectorTemps,
        };
        if (Moves(o)) step.Traits |= Trait.Moves;
        if (i > 0 && Together(f.Operations[i - 1], o)) step.Traits |= Trait.Beside;
        if (f.Ordered && (o.Code == Code.Load || o.Uses.Any(u => u.IsMemory))) step.Traits |= Trait.Reads;
        // The registers of the convention that the values are to come from or go to.
        var places = o.Code switch { Code.Parameters or Code.Call => o.Call!.Arguments, Code.Return => o.Call!.Results, _ => [] };
        byte Wish(int k) => k < places.Length && places[k] is { Kind: not PlaceKind.Stack } p ? (byte)Register(p) : byte.MaxValue;
        static int Register(Place p) => p.Number + (p.Kind == PlaceKind.Xmm ? Demand.Vectors : 0);
        if (o.Call is { } call) {
            foreach (var p in call.Arguments.Concat(call.Results)) {
                if (p.Kind != PlaceKind.Stack) step.Named |= 1u << Register(p);
            }
            if (o.Code == Code.Call) step.Named |= (uint)Demand.Bit(Gpr.R11);
        }
        for (var k = 0; k < o.Defines.Length; k++) {
            operands.Add(new(o.Defines[k], o.Code == Code.Parameters ? Wish(k) : byte.MaxValue, k < 64 && (d.Outputs >> k & 1) != 0 ? Ask.Register : Ask.None));
        }
        var uses = operands.Count;
        for (var k = 0; k < o.Uses.Length; k++) {
            var ask = k < 64 && (d.Inputs >> k & 1) != 0 ? Ask.Register : Ask.None;
            operands.Add(o.Uses[k].IsRegister ? new(o.Uses[k].Register, o.Code == Code.Parameters ? byte.MaxValue : Wish(k), ask | Likes(o, k)) : new(-1));
        }
        for (var k = 0; k < (d.Late?.Length ?? 0) && k < o.Defines.Length; k++) {
            for (var left = d.Late![k]; left != 0; left &= left - 1) {
                var u = System.Numerics.BitOperations.TrailingZeroCount(left);
                // A use in memory is its base and its index.
                Late(o.Uses[u] is { IsMemory: true } m ? m.From : u);
                if (o.Uses[u] is { IsMemory: true, Index: { } index }) Late(index);
            }
            void Late(int use) => CollectionsMarshal.AsSpan(operands)[uses + use].Asks |= k == 0 ? Ask.AfterFirst : Ask.AfterSecond;
        }
        return step;
    }

    /// <summary>Which definitions of <paramref name="o"/> would save a move in the register of its use <paramref name="k"/>.</summary>
    static Ask Likes(Operation o, int k) {
        switch (o.Code) {
            case Code.Carry:
                // A carry step adds or subtracts in place (Emitter.Carry): its word shares the first input's register, or for an add the
                // second's, so that a chain of words runs without a move between its links where an input dies.
                return k == 0 || k == 1 && o.Arith == Pir.Arith.Add ? Ask.LikeFirst : Ask.None;
            case Code.Arith or Code.Accumulate or Code.Unary or Code.Convert or Code.Packed or Code.Checksum:
                if (k == 0) return Ask.LikeFirst;
                // With four inputs, the second word goes over the second.
                if (k == 1 && o.Defines.Length > 1 && o.Uses.Length == 4) return Ask.LikeSecond;
                // A commutative operation runs in place over either input (Emitter.IntegerArith swaps them): where the first has no register
                // free for the result, as when it is spilled or lives on, the second's is tried next, and a spilled first is read in its
                // slot. Only where the operation folds (Operation.Folds).
                if (k == 1 && o is { Folds: true, Code: Code.Arith, Arith: Pir.Arith.Add or Pir.Arith.Mul or Pir.Arith.And or Pir.Arith.Or or Pir.Arith.Xor, Uses.Length: 2, Defines.Length: 1 }) return Ask.LikeFirst;
                // A table runs over any of its three inputs (Emitter.Table).
                return o is { Code: Code.Packed, PackedOp: PackedOp.Table } ? Ask.LikeFirst : Ask.None;
            default:
                return Ask.None;
        }
    }

    /// <summary>Tests for a result-producing operation with no control transfer, write or carry dependency. Loads still obey ordering constraints.</summary>
    static bool Moves(Operation o) => !o.KeepCarry && o.Defines.Length > 0
        && o.Code is Code.Arith or Code.Unary or Code.Compare or Code.Select or Code.Convert or Code.Load or Code.Address or Code.AddressOf or Code.Divide or Code.MultiplyWide or Code.MultiplyCarryless or Code.Checksum or Code.Deposit or Code.Extract or Code.Packed;

    /// <summary>Tests for selects with the same comparison, which stay together so that the emitter can reuse its flags.</summary>
    static bool Together(Operation a, Operation b) => a.Code == Code.Select && b.Code == Code.Select && a.Cmp == b.Cmp && a.From == b.From && a.Tests == b.Tests
        && (Selector.Wide(a.From) ? 4 : 2) is var at && a.Uses.AsSpan(0, at).SequenceEqual(b.Uses.AsSpan(0, at));
}
