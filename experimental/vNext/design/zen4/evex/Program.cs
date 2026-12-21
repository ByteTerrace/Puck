// The cost of each EVEX form that the assembler writes, beside the VEX forms it stands for, in cycles (../README.md).
// From experimental/vNext: dotnet run --project design/zen4/evex -c Release
//
// Each row is a loop of 64 copies in a chain, or of 60 copies that depend on nothing. The clock is a chain of `add rax,1`, one cycle each, run in turns
// with it. The least time of each is taken, so other work on the machine falls out, and a clock rate that both reach.
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Puck.Compiler.X64;

unsafe {
    if (!Tier.UpperRuns) {
        Console.WriteLine("this processor has no ISA 2");
        return;
    }
    const Xmm X0 = Xmm.X0, X1 = Xmm.X1, X2 = Xmm.X2;
    const Gpr Rax = Gpr.Rax, Rcx = Gpr.Rcx, Rdx = Gpr.Rdx, R10 = Gpr.R10;
    var room = (byte*)NativeMemory.AlignedAlloc(4096, 4096);
    new Span<byte>(room, 4096).Clear();
    int[] lengths = [16, 32, 64];
    var rows = new List<(string Name, int Copies, Action<Assembler, int> Copy)>();
    foreach (var bytes in lengths) {
        foreach (var words in new[] { false, true }) {
            var name = $"vpternlog{(words ? 'q' : 'd')} {bytes * 8}";
            rows.Add(($"{name}, through the first", 64, (a, _) => a.Ternary(X0, X1, X2, 0x96, bytes, words)));
            rows.Add(($"{name}, through the second", 64, (a, k) => a.Ternary((Xmm)(k & 1), (Xmm)(k + 1 & 1), X2, 0x5A, bytes, words)));
            rows.Add(($"{name}, through the third", 64, (a, k) => a.Ternary((Xmm)(k & 1), X2, (Xmm)(k + 1 & 1), 0xAA, bytes, words)));
            rows.Add(($"{name}, apart", 60, (a, k) => a.Ternary((Xmm)(k % 12), Xmm.X12, Xmm.X13, 0x96, bytes, words)));
        }
        rows.Add(($"vpternlogq {bytes * 8}, third in memory, apart", 60, (a, k) => a.Ternary((Xmm)(k % 12), Xmm.X12, new Mem(Rcx, 64 * (k % 8)), 0x96, bytes, true)));
    }
    rows.Add(("vpxor 256, a chain", 64, (a, _) => a.Whole(0xEF, X0, X0, X1)));
    rows.Add(("vpxor 256, apart", 60, (a, k) => a.Whole(0xEF, (Xmm)(k % 12), Xmm.X12, Xmm.X13)));
    rows.Add(("vmovdqa64 512 between registers, a chain", 64, (a, k) => a.MoveFull((Xmm)(k + 1 & 1), (Xmm)(k & 1))));
    rows.Add(("vmovdqa64 512 between registers, apart", 60, (a, k) => a.MoveFull((Xmm)(k % 12), Xmm.X13)));
    rows.Add(("vmovdqu64 512 load, apart", 60, (a, k) => a.LoadFull((Xmm)(k % 12), new Mem(Rcx, 64 * (k % 8)))));
    rows.Add(("vmovupd 256 load, apart", 60, (a, k) => a.LoadWhole((Xmm)(k % 12), new Mem(Rcx, 64 * (k % 8)))));
    rows.Add(("vmovdqu64 512 store, apart", 60, (a, k) => a.StoreFull(new Mem(Rcx, 64 * (k % 8)), X1)));
    rows.Add(("vmovupd 256 store, apart", 60, (a, k) => a.StoreWhole(new Mem(Rcx, 64 * (k % 8)), X1)));
    // The word loaded is zero, and the next address waits for it.
    rows.Add(("vmovdqu64 512 load, movq out, add", 16, (a, _) => { a.LoadFull(X0, new Mem(Rdx, 1024)); a.MoveWord(R10, X0); a.Arith(Alu.Add, Rdx, R10); }));
    rows.Add(("vmovupd 256 load, movq out, add", 16, (a, _) => { a.LoadWhole(X0, new Mem(Rdx, 1024)); a.MoveWord(R10, X0); a.Arith(Alu.Add, Rdx, R10); }));

    const int Turns = 200;
    var clock = Loop(200, (a, _) => a.Arith(Alu.Add, Rax, 1));
    foreach (var (name, copies, copy) in rows) {
        var loop = Loop(copies, copy);
        var (cycle, least) = (double.MaxValue, double.MaxValue);
        for (var end = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 4; Stopwatch.GetTimestamp() < end;) {
            cycle = Math.Min(cycle, Time(clock) / (Turns * 200));
            least = Math.Min(least, Time(loop) / (Turns * copies));
        }
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{least / cycle,6:0.00}  {name}"));
    }

    double Time(nint loop) {
        var start = Stopwatch.GetTimestamp();
        ((delegate* unmanaged<void>)loop)();
        return Stopwatch.GetTimestamp() - start;
    }

    // void loop(): `copies` copies, 200 times over. Only registers that both platforms leave to a callee, and xmm6 to xmm15 are put back.
    nint Loop(int copies, Action<Assembler, int> copy) {
        var a = new Assembler { Wide = true };
        a.Move(Rcx, (ulong)room);
        a.Move(Rdx, (ulong)room);
        for (var k = 6; k < 16; k++) a.StoreAll(new Mem(Rcx, 2048 + 16 * k), (Xmm)k);
        a.Move(Gpr.R8, (ulong)Turns);
        var top = a.NewLabel();
        a.Bind(top);
        for (var k = 0; k < copies; k++) copy(a, k);
        a.Arith(Alu.Sub, Gpr.R8, 1);
        a.Jump(Cc.NotEqual, top);
        a.ClearUppers();
        for (var k = 6; k < 16; k++) a.LoadAll((Xmm)k, new Mem(Rcx, 2048 + 16 * k));
        a.Return();
        var code = a.Finish().Code;
        var at = CodePages.Allocate((nuint)code.Length);
        Marshal.Copy(code, 0, at, code.Length);
        CodePages.Protect(at, (nuint)code.Length, true);
        return at;
    }
}
