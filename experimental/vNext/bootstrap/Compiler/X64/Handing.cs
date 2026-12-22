using System.Runtime.InteropServices;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler.X64;

/// <summary>A function as <c>src/compiler/operations.puck</c> has it: tables of numbers, with the symbols that these speak of beside them.</summary>
sealed class Handing {
    [StructLayout(LayoutKind.Sequential)]
    public struct Step {
        public ulong Turns; public int First, Defines, Uses, Number, Bits, Call, At; public uint Origin, Share; public Trait Traits;
        public byte Code, Kind, From, Op, Vector, Mode, Fits;
    }
    [Flags] public enum Trait : ushort { None, Tests = 1, ByFlag = 2, KeepsCarry = 4, Loops = 8, Guessed = 16, Seldom = 32, Swapped = 64 }
    [StructLayout(LayoutKind.Sequential)]
    public record struct Operand(int Value, ulong Number);
    [StructLayout(LayoutKind.Sequential)]
    public record struct Shape(byte Slots, byte Vector);
    [StructLayout(LayoutKind.Sequential)]
    public record struct Place(int Number, int InRegister);
    [StructLayout(LayoutKind.Sequential)]
    public record struct Called(int Arguments, int ArgumentCount, int Results, int ResultCount, int Target, int Thunk, int Through);
    /// <summary><c>Operations.always</c> and <c>Operations.unknown</c>: a share of all runs, and one that nobody counted. <c>Machine.nothing</c> is that number too.</summary>
    const uint Always = 1u << 31, Unknown = uint.MaxValue;
    const int Nothing = -1, OfSymbol = -3, Outside = -6;

    public readonly Step[] Steps;
    public readonly List<Operand> Operands = [];
    public readonly Shape[] Shapes;
    public readonly List<Called> Calls = [];
    public readonly List<Place> Places = [];
    public readonly List<Symbol> Symbols;
    /// <summary>Whether a value comes or goes on the stack, or something is called, so that there is a frame.</summary>
    public readonly bool Framed;

    public Handing(MachineFunction f) {
        Symbols = [.. f.Symbols.Select(s => s.Symbol)];
        Shapes = [.. f.Slots.Select((slots, v) => new Shape((byte)slots, f.IsFloat[v] ? (byte)1 : (byte)0))];
        Framed = f.MakesCalls || f.Operations.Any(o => o.Code is Code.Parameters or Code.Return && o.Call!.Arguments.Concat(o.Call.Results).Any(p => p.Kind == PlaceKind.Stack));
        Steps = [.. f.Operations.Select((o, i) => Laid(o, i))];
    }

    int Named(Symbol? s) {
        if (s is not { } symbol) return Nothing;
        if (Symbols.IndexOf(symbol) is >= 0 and var at) return at;
        Symbols.Add(symbol);
        return Symbols.Count - 1;
    }

    /// <summary>What <see cref="Step.Share"/> is as a part of one.</summary>
    public static double? Shared(uint share) => share == Unknown ? null : (double)share / Always;

    /// <summary>An operation as the passes left it, with what a law asks of it.</summary>
    public static Operation Read(MachineFunction f, in Step o, ReadOnlySpan<Operand> operands) {
        var defines = new int[o.Defines];
        for (var k = 0; k < defines.Length; k++) defines[k] = operands[o.First + k].Value;
        return new((Code)o.Code, defines, []) { Kind = (Kind)o.Kind, Number = o.Number, Call = o.Origin == Unknown ? null : f.Operations[(int)o.Origin].Call };
    }

    Step Laid(Operation o, int origin) {
        var first = Operands.Count;
        foreach (var d in o.Defines) Operands.Add(new(d, 0));
        foreach (var u in o.Uses) Operands.Add(new(u.Register, u.IsRegister ? 0 : u.Constant));
        // An image has the address of a cell in a slot of its own.
        if (o.Code == Code.AddressOf) Operands.Add(new(Outside, (ulong)Named(o.Symbol) << 32));
        var call = 0;
        if (o.Call is { } c) {
            (int, int) Laid(Puck.Compiler.X64.Place[] all) {
                var at = Places.Count;
                foreach (var p in all) Places.Add(new(p.Kind == PlaceKind.Xmm ? p.Number + Emitter.Vectors : p.Number, p.Kind == PlaceKind.Stack ? 0 : 1));
                return (at, all.Length);
            }
            var ((arguments, given), (results, taken)) = (Laid(c.Arguments), Laid(c.Results));
            call = Calls.Count;
            Calls.Add(new(arguments, given, results, taken, Named(c.Target), Named(c.Thunk), c.ThroughSlot ? 1 : 0));
        }
        Trait If(bool on, Trait t) => on ? t : Trait.None;
        return new() {
            Turns = o.Turns, First = first, Defines = o.Defines.Length, Uses = Operands.Count - first - o.Defines.Length, Number = o.Number, Bits = o.Bits ?? 0, Call = call,
            At = o.At, Origin = (uint)origin, Share = o.Taken is { } share ? (uint)(share * Always) : Unknown,
            Traits = If(o.Loops, Trait.Loops) | If(o.Guessed, Trait.Guessed) | If(o.Seldom, Trait.Seldom)
                | If(o.Swapped, Trait.Swapped),
            Code = (byte)o.Code, Kind = (byte)o.Kind, From = (byte)o.From, Vector = (byte)o.PackedOp, Mode = (byte)o.Mode, Fits = (byte)o.Fits,
            // Where each kind of operation begins in Pir.Op.
            Op = (byte)(o.Code switch {
                Code.Arith or Code.Update or Code.Carry or Code.Accumulate => 2 + (int)o.Arith, Code.Unary => 30 + (int)o.UnaryOp, Code.Compare or Code.Select or Code.JumpUnless => 45 + (int)o.Cmp,
                Code.Convert => 64 + (int)o.ConvertOp, Code.Atomic => 76 + (int)o.AtomicOp, _ => 0,
            }),
        };
    }
}
