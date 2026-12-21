using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

// Checks callee-saved registers across the platform entry and direct PIR calls (excluding `callptr`).
// Restores clobbered registers on return and reports the last mismatch after the entry returns (spec/abi.md §1).
public sealed unsafe partial class Native {
    static readonly Gpr[] Kept = [Gpr.Rbx, Gpr.Rbp, Gpr.R12, Gpr.R13, Gpr.R14, Gpr.R15, Gpr.Rsp];
    // Each 64-byte record saves the return address, six callee-saved registers and rsp.
    const int Note = 64;
    const int StubBytes = 512, StubRoom = 4096 * 4;

    string[] watched = [];
    nint stubs, notes;

    // Redirect direct calls to checking stubs and wrap the entry thunk for CallWatched.
    public static Native Watched(Module module, string entry) {
        var names = module.Functions.Select(f => f.Name).ToArray();
        static string Through(string name) => $"watched {name}";
        static Region Calls(Region r) => r with {
            Body = r.Body.Select(i => i switch {
                Call c => c with { Callee = Through(c.Callee) },
                If x => x with { Then = Calls(x.Then), Else = x.Else is null ? null : Calls(x.Else) },
                Loop l => l with { Body = Calls(l.Body) },
                _ => i,
            }).ToArray(),
        };
        Assert.True((names.Length + 1) * StubBytes <= StubRoom, $"checking stubs exceed {StubRoom}-byte allocation ({(names.Length + 1) * StubBytes} bytes needed)");
        var stubs = CodePages.Allocate(StubRoom);
        var slots = names.Select((n, i) => (Name: Through(n), At: stubs + (i * StubBytes))).ToDictionary(x => x.Name, x => x.At, StringComparer.Ordinal);
        var apart = module with {
            Functions = module.Functions.Select(f => f with { Body = Calls(f.Body), Inbound = f.Name == entry ? Platform : f.Inbound }).ToArray(),
            Externals = module.Functions.Select(f => new External(Through(f.Name), Convention.Puck, "", f.Name, null, f.Params.Select(p => p.Type).ToArray(), f.Results, false, f.Effect)).ToArray(),
        };
        var native = new Native(Takes(apart), Linker.Compile(apart, [Thunks.Inbound(entry).Name, .. names], false), slots) { watched = [.. names, $"{entry}, entered from here,"], stubs = stubs, notes = CodePages.Allocate(4096) };
        for (var i = 0; i <= names.Length; i++) {
            var code = Stub(native.notes, i < names.Length ? native.Body(names[i]) : native.Entry(entry), i);
            Assert.True(code.Length <= StubBytes, $"checking stub ({code.Length} bytes) exceeds {StubBytes}-byte slot");
            code.CopyTo(new Span<byte>((void*)(stubs + (i * StubBytes)), StubBytes));
        }
        CodePages.Protect(stubs, StubRoom, true);
        return native;
    }

    // Pop the caller's return address so the target sees the original stack layout. rax, r10 and r11 carry
    // no arguments. Leave result registers intact and push the saved address before ret for shadow stacks.
    static byte[] Stub(nint notes, nint target, int number) {
        var a = new Assembler();
        a.Move(Gpr.R11, (ulong)notes);
        a.Load(Gpr.R10, new Mem(Gpr.R11, 0));
        a.Pop(Gpr.Rax);
        a.Store(new Mem(Gpr.R10, 0), Gpr.Rax, 8);
        for (var k = 0; k < Kept.Length; k++) a.Store(new Mem(Gpr.R10, 8 + (8 * k)), Kept[k], 8);
        a.Arith(Alu.Add, Gpr.R10, Note);
        a.Store(new Mem(Gpr.R11, 0), Gpr.R10, 8);
        a.Move(Gpr.Rax, (ulong)target);
        a.Call(Gpr.Rax);
        a.Move(Gpr.R11, (ulong)notes);
        a.Load(Gpr.R10, new Mem(Gpr.R11, 0));
        a.Arith(Alu.Sub, Gpr.R10, Note);
        a.Store(new Mem(Gpr.R11, 0), Gpr.R10, 8);
        for (var k = 0; k < Kept.Length; k++) {
            var same = a.NewLabel();
            a.Arith(Alu.Cmp, Kept[k], new Mem(Gpr.R10, 8 + (8 * k)));
            a.Jump(Cc.Equal, same);
            a.Store(new Mem(Gpr.R11, 8), (number * 8) + k + 1, 8);
            a.Load(Kept[k], new Mem(Gpr.R10, 8 + (8 * k)));  // restore register so the caller can report the failure
            a.Bind(same);
        }
        a.Load(Gpr.R11, new Mem(Gpr.R10, 0));
        a.Push(Gpr.R11);
        a.Return();
        return a.Finish().Code;
    }

    // Reports the last callee and register found to differ, including changes to `rsp`.
    public long CallWatched(params long[] a) {
        var state = (long*)notes;
        (state[0], state[1]) = (notes + Note, 0);
        var result = Call(stubs + ((watched.Length - 1) * StubBytes), a);
        if (state[1] != 0) throw new LawFailure($"a call of @{watched[(state[1] - 1) / 8]} loses its caller's {Kept[(state[1] - 1) % 8]}");
        return result;
    }
}
