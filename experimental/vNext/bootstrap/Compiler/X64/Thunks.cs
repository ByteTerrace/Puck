using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler.X64;

/// <summary>
/// Generates ABI adapter thunks between the Puck calling convention and platform conventions (spec/abi.md §2).
/// </summary>
/// <remarks>
/// Argument locations come from <see cref="Abi.Locate"/>. Outbound thunks are keyed by signature, inbound by function.
/// Thunk code avoids AVX so it can run before the CPU check.
/// </remarks>
public static class Thunks {
    // Spaces prevent collision with any valid source identifier (same convention as "in " and "out ").
    public const string ProcessStart = "process start";
    const uint Control = 0x1F80;

    public static Symbol Outbound(Signature s) => new(SymbolKind.Function, $"out {s.Text}");
    /// <param name="convention">The convention of the caller, or null for the function's own.</param>
    public static Symbol Inbound(string function, Convention? convention = null) => new(SymbolKind.Function, $"in {convention}{(convention is null ? "" : " ")}{function}");

    /// <summary>Sign- or zero-extends a narrower foreign value in <paramref name="r"/> to 64 bits according to <paramref name="t"/>.</summary>
    static void Extend(Assembler a, Gpr r, Kind t) {
        if (t.Size < 8) {
            a.Extend(r, r, t.Size, t.IsSigned);
        }
    }

    /// <summary>Generates a Puck-to-foreign thunk; callers pass the target function pointer in <c>r11</c>.</summary>
    public static FunctionCode MakeOutbound(Signature s) {
        var a = new Assembler();
        var frame = new Frame(a);
        var from = Places.Arguments(Convention.Puck, s.Args);
        var to = Places.Arguments(s.Convention, s.Args);
        var win = s.Convention == Convention.Win64;
        // Win64 argument 5 follows 32 bytes of shadow space. On System V the first argument beyond 6 integer or 8 float registers goes at [rsp].
        var stacked = Places.Stacked(to);
        var bytes = Frame.Aligned(8L * (win ? Math.Max(4, stacked) : stacked));
        frame.Link();
        frame.Take(bytes);
        frame.End();
        ParallelMove.Emit(a, s.Args.Select((_, i) => (Spot.Of(to[i], false), Spot.Of(from[i], true))));
        if (s.Variadic && !win) {
            a.Move(Gpr.Rax, (ulong)Abi.VectorRegisters(s.Args));
        }
        a.Call(Gpr.R11);
        if (s.Result is { } r && r != Kind.Float32) {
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
    /// Generates a foreign-to-Puck thunk for OS or driver callbacks.
    /// </summary>
    /// <remarks>
    /// Saves and restores registers preserved by the foreign ABI but clobbered by Puck (<c>rdi</c>, <c>rsi</c>, and
    /// <c>xmm6</c>–<c>xmm15</c> on Win64). Restores the caller's MXCSR after running Puck with <c>0x1F80</c>.
    /// </remarks>
    public static FunctionCode MakeInbound(string function, Convention convention, Seq<Kind> args, Kind? result, string name) {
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
        a.Op("stmxcsr", 4, control);
        a.Store(control with { Disp = control.Disp + 4 }, (int)Control, 4);
        a.Op("ldmxcsr", 4, control with { Disp = control.Disp + 4 });
        ParallelMove.Emit(a, args.Select((_, i) => (Spot.Of(to[i], false), Spot.Of(from[i], true))));
        for (var i = 0; i < args.Count; i++) {
            if (args[i] == Kind.Float32) {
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
        a.Op("ldmxcsr", 4, control);
        if (win) {
            for (var i = 0; i < 10; i++) {
                a.Op("movaps", 16, (Xmm)(6 + i), new Mem(Gpr.Rsp, outgoing + 16 * i));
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
        return Finish(name, a, frame, 16 + saved + bytes, [function], end);
    }

    /// <summary>
    /// Generates the executable entry point, passing the PEB (<c>rcx</c>) on Windows or 16-byte-aligned <c>argc</c> pointer
    /// (<c>rsp</c>) on Linux to <c>entry</c>. Passes the result to <c>ExitProcess</c> or <c>exit</c> and traps if it returns.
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
            a.Zero(Gpr.Rbp);               // Terminate the frame-pointer chain.
            a.Move(Gpr.Rdi, Gpr.Rsp);
        }
        a.Call(new Symbol(SymbolKind.Function, "entry"));
        a.Op("mov", 4, windows ? Gpr.Rcx : Gpr.Rdi, Gpr.Rax);
        a.Call(Mem.Of(new Symbol(SymbolKind.Import, exit)));
        a.Op("int3", 4);
        return Finish(ProcessStart, a, windows ? frame : null, 48, ["entry"]);
    }

    static FunctionCode Finish(string name, Assembler a, Frame? frame, int bytes, IReadOnlyList<string> callees, int? epilogue = null) {
        var (code, fixups, place) = a.Finish();
        return new FunctionCode(name, code, fixups, frame?.Unwind(place), bytes, callees) { Epilogues = epilogue is { } at ? [place(at)] : [] };
    }
}
