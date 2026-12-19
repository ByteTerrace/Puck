using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler.X64;

/// <summary>
/// The thunks between the Puck ABI and the platforms' (spec/abi.md §2), one per signature and direction, generated from
/// the convention table (<see cref="Abi.Locate"/>), so an argument's place is written once.
/// The emitter never writes upper YMM lanes. Keep the thunks usable on the refusal path, even without AVX.
/// </summary>
public static class Thunks {
    // Like "in " and "out ", a name no source identifier can take.
    public const string ProcessStart = "process start";
    const uint Control = 0x1F80;

    public static Symbol Outbound(Signature s) => new(SymbolKind.Function, $"out {s.Text}");
    public static Symbol Inbound(string function) => new(SymbolKind.Function, $"in {function}");

    static Spot At(Place p, bool incoming) => p.Kind switch {
        PlaceKind.Gpr => Spot.Of((Gpr)p.Number),
        PlaceKind.Xmm => Spot.Of((Xmm)p.Number),
        _ => Spot.At(Frame.Argument(p.Number, incoming)),
    };

    /// <summary>Brings a value a foreign ABI left with unknown upper bits to its 64-bit form.</summary>
    static void Extend(Assembler a, Gpr r, AbiType t) {
        var (size, signed) = t switch {
            AbiType.Bool or AbiType.U8 => (1, false), AbiType.I8 => (1, true), AbiType.U16 => (2, false), AbiType.I16 => (2, true),
            AbiType.U32 => (4, false), AbiType.I32 => (4, true), _ => (8, false),
        };
        if (size < 8) {
            a.Extend(r, r, size, signed);
        }
    }

    /// <summary>Puck to foreign: entered by a Puck call with the foreign function's address in r11.</summary>
    public static FunctionCode MakeOutbound(Signature s) {
        var a = new Assembler();
        var frame = new Frame(a);
        var from = Places.Arguments(Convention.Puck, s.Args);
        var to = Places.Arguments(s.Convention, s.Args);
        var win = s.Convention == Convention.Win64;
        // At the call, Win64's fifth argument is at [rsp + 32], above the shadow space it always has; System V's seventh at [rsp].
        var stacked = Places.Stacked(to);
        var bytes = Frame.Aligned(8L * (win ? Math.Max(4, stacked) : stacked));
        frame.Link();
        frame.Take(bytes);
        frame.End();
        ParallelMove.Emit(a, s.Args.Select((_, i) => (At(to[i], false), At(from[i], true))));
        if (s.Variadic && !win) {
            a.Move(Gpr.Rax, (ulong)Abi.VectorRegisters(s.Args));
        }
        a.Call(Gpr.R11);
        if (s.Result is { } r && r != AbiType.F32) {
            Extend(a, Gpr.Rax, r);
        }
        if (bytes > 0) {
            a.Arith(Alu.Add, Gpr.Rsp, bytes);
        }
        a.Pop(Gpr.Rbp);
        var end = a.Position;
        a.Return();
        return Finish(Outbound(s).Name, a, frame, 16 + bytes, [], end);
    }

    /// <summary>
    /// Foreign to Puck: what the OS or a driver calls. It keeps what the foreign ABI preserves and Puck does not (rdi,
    /// rsi and xmm6 to xmm15 on Win64, and MXCSR's control bits), gives the function its arguments and Puck's MXCSR, and
    /// puts all of it back.
    /// </summary>
    public static FunctionCode MakeInbound(string function, Convention convention, Seq<AbiType> args, AbiType? result) {
        var a = new Assembler();
        var frame = new Frame(a);
        var win = convention == Convention.Win64;
        var from = Places.Arguments(convention, args);
        var to = Places.Arguments(Convention.Puck, args);
        var outgoing = Frame.Aligned(8L * Places.Stacked(to));
        frame.Link();
        if (win) {
            frame.Push(Gpr.Rdi);
            frame.Push(Gpr.Rsi);
        }
        var saved = win ? 16 : 0;  // rdi and rsi
        var bytes = Frame.Aligned((long)outgoing + saved + (win ? 160 : 0) + 16) - saved;
        frame.Take(bytes);
        if (win) {
            for (var i = 0; i < 10; i++) {
                frame.Save((Xmm)(6 + i), outgoing + 16 * i);
            }
        }
        frame.End();
        var control = new Mem(Gpr.Rsp, bytes - 16);
        a.SaveControl(control);
        a.Store(control with { Disp = control.Disp + 4 }, (int)Control, 4);
        a.LoadControl(control with { Disp = control.Disp + 4 });
        ParallelMove.Emit(a, args.Select((_, i) => (At(to[i], false), At(from[i], true))));
        for (var i = 0; i < args.Count; i++) {
            if (args[i] == AbiType.F32) {
                continue;
            }
            if (to[i].Kind == PlaceKind.Gpr) {
                Extend(a, (Gpr)to[i].Number, args[i]);
            } else {
                var slot = Frame.Argument(to[i].Number, false);
                a.Load(Gpr.Rax, slot);
                Extend(a, Gpr.Rax, args[i]);
                a.Store(slot, Gpr.Rax, 8);
            }
        }
        a.Call(new Symbol(SymbolKind.Function, function));
        a.LoadControl(control);
        if (win) {
            for (var i = 0; i < 10; i++) {
                a.RestoreAligned((Xmm)(6 + i), new Mem(Gpr.Rsp, outgoing + 16 * i));
            }
        }
        a.Arith(Alu.Add, Gpr.Rsp, bytes);
        if (win) {
            a.Pop(Gpr.Rsi);
            a.Pop(Gpr.Rdi);
        }
        a.Pop(Gpr.Rbp);
        var end = a.Position;
        a.Return();
        return Finish(Inbound(function).Name, a, frame, 16 + saved + bytes, [function], end);
    }

    /// <summary>
    /// A program's first code. Windows calls it with the PEB in rcx; Linux jumps to it with rsp, 16-aligned, at argc. It
    /// gives <c>entry</c> that value and the exit code to <c>ExitProcess</c> or <c>exit</c>, and never returns.
    /// </summary>
    public static FunctionCode MakeStart(bool windows, string exit) {
        var a = new Assembler();
        var frame = new Frame(a);
        if (windows) {
            frame.Link();
            frame.Take(32);
            frame.End();
            a.Move(Gpr.Rdi, Gpr.Rcx);
        } else {
            a.Zero(Gpr.Rbp);               // the chain of frames ends here
            a.Move(Gpr.Rdi, Gpr.Rsp);
        }
        a.Call(new Symbol(SymbolKind.Function, "entry"));
        a.Move32(windows ? Gpr.Rcx : Gpr.Rdi, Gpr.Rax);
        a.Call(Mem.Of(new Symbol(SymbolKind.Import, exit)));
        a.Trap();
        return Finish(ProcessStart, a, windows ? frame : null, 48, ["entry"]);
    }

    static FunctionCode Finish(string name, Assembler a, Frame? frame, int bytes, IReadOnlyList<string> callees, int? epilogue = null) {
        var (code, fixups, place) = a.Finish();
        return new FunctionCode(name, code, fixups, frame?.Unwind(place), bytes, callees) { Epilogues = epilogue is { } at ? [place(at)] : [] };
    }
}
