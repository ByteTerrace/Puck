using System.Runtime.InteropServices;
using Puck.Compiler.X64;

namespace Puck.Compiler;

/// <summary>
/// Whether each instruction on vectors of 64 bytes does what it stands for. Each runs on this processor beside a second way to the same result: the form with 32 bytes, once
/// for each half, or bytes moved in C# where the two halves meet. All registers and the memory around are compared, so that a wrong register or offset shows too.
/// </summary>
/// <remarks>Without a mask, <c>vpandd</c> and <c>vpandq</c> do the same, and so do the other pairs that differ in the size of their lanes alone. This cannot tell them apart.</remarks>
static unsafe class Halves {
    /// <summary>How the halves of a result come from the ones of the operands.</summary>
    enum Way { Apart, Same, Put, Take }

    /// <param name="Shape">The operands in their order, as the table in <c>src/compiler/instructions.puck</c> names them: <c>r</c>, <c>v</c>, <c>m</c> and <c>u</c> for a number.</param>
    /// <param name="Half">The instruction that does the same on 32 bytes.</param>
    /// <param name="Most">The least number that is not tried.</param>
    /// <param name="Aligned">Whether memory has to lie on a multiple of its size.</param>
    /// <param name="Memory">How much memory it takes, if it can.</param>
    readonly record struct Form(string Name, string Shape, string Half, int Most = 256, bool Aligned = false, Way Way = Way.Apart, int Memory = 64);

    static readonly Form[] Forms = [
        new("movups", "rm", "movupd"), new("movups", "mr", "movupd"), new("movupd", "rm", "movupd"), new("movupd", "mr", "movupd"),
        new("movaps", "rm", "movupd", Aligned: true), new("movaps", "mr", "movupd", Aligned: true), new("movdqa64", "rm", "movupd", Aligned: true),
        new("movdqu64", "rm", "movupd"), new("movdqu64", "mr", "movupd"),
        new("pandd", "rvm", "pand"), new("pandq", "rvm", "pand"), new("pord", "rvm", "por"), new("porq", "rvm", "por"), new("pxord", "rvm", "pxor"), new("pxorq", "rvm", "pxor"),
        .. "xorps punpcklqdq paddb paddw paddd paddq psubb psubw psubd psubq paddusb paddusw psubusb psubusw pmullw pmulld pmuludq psadbw pminub pminuw pminud pmaxub pmaxuw pmaxud pshufb"
            .Split(' ').Select(n => new Form(n, "rvm", n)),
        new("shufps", "rvmu", "shufps"), new("palignr", "rvmu", "palignr", 33), new("pternlogd", "rvmu", "pternlogd"), new("pternlogq", "rvmu", "pternlogq"),
        new("pshufd", "rmu", "pshufd"), new("permq", "rmu", "permq"),
        new("psrlw", "vmu", "psrlw", 17), new("psrld", "vmu", "psrld", 33), new("psrlq", "vmu", "psrlq", 65),
        new("psllw", "vmu", "psllw", 17), new("pslld", "vmu", "pslld", 33), new("psllq", "vmu", "psllq", 65),
        new("pbroadcastb", "rm", "pbroadcastb", Way: Way.Same, Memory: 1), new("pbroadcastw", "rm", "pbroadcastw", Way: Way.Same, Memory: 2),
        new("pbroadcastd", "rm", "pbroadcastd", Way: Way.Same, Memory: 4), new("pbroadcastq", "rm", "pbroadcastq", Way: Way.Same, Memory: 8),
        new("inserti32x4", "rvmu", "", 4, Way: Way.Put, Memory: 16), new("inserti64x4", "rvmu", "", 2, Way: Way.Put, Memory: 32),
        new("extracti32x4", "mru", "", 4, Way: Way.Take, Memory: 16), new("extracti64x4", "mru", "", 2, Way: Way.Take, Memory: 32),
    ];

    const int Registers = 16, Full = 64, Half = 32;
    // The room of a trial: what the registers get and what they held, what is put back, and around the middle the memory that operands name.
    const int Given = 0, Found = 1024, Kept = 2048, Middle = 20480, Around = 10240, Room = 40960;
    /// <summary>What code takes that reaches the room by its distance, and so lies behind it: at most three runs for each form.</summary>
    const int Page = 4096;
    static readonly int Whole = Room + Page * 3 * Forms.Length;

    /// <summary>One instruction with its operands: the numbers of the registers in the order of the shape, a number, and the memory in place of <c>m</c>.</summary>
    readonly record struct Trial(Form Form, int[] At, int Number, Mem? Memory) {
        public override string ToString() {
            var (memory, number) = (Memory, Number);
            var place = memory is not { } m ? "" : m.Symbol is not null ? "[beside the code]" : $"[{m.Base}{(m.Index is { } i ? $" + {i}*{m.Scale}" : "")} + {m.Disp}]";
            return $"{Form.Name} {string.Join(", ", Form.Shape.Zip(At, (f, r) => f == 'u' ? $"{number}" : f == 'm' && memory is not null ? place : $"zmm{r}"))}";
        }
    }

    /// <summary>Tries all of them, and says the first that is wrong with its operands, or null. <paramref name="begins"/> gets each name first, for whoever looks after a fault.</summary>
    public static string? Wrong(Action<string> begins) {
        var room = CodePages.Allocate((nuint)Whole);
        var beside = room + Room;
        try {
            if (Unlisted() is { } other) return $"{other} has a form for 64 bytes that no trial knows: add it to {nameof(Halves)}";
            var random = new Random(1);
            foreach (var form in Forms) {
                begins(form.Name);
                foreach (var trial in Trials(form)) if (!Agrees(trial, room, ref beside, random)) return $"`{trial}` on 64 bytes does not do what it stands for";
            }
            return null;
        } finally {
            CodePages.Free(room, (nuint)Whole);
        }
    }

    /// <summary>A name in the table of instructions that takes 64 bytes and is not in <see cref="Forms"/>, or null.</summary>
    static string? Unlisted() {
        var known = Forms.Select(f => (f.Name, f.Shape)).ToHashSet();
        string[] shapes = ["rm", "mr", "rvm", "rvmu", "rmu", "mru"];
        for (var row = 0; row < 255; row++) {
            var text = Listing.Text(new Instruction { Row = (byte)row, Vector = Full, Evex = true, Base = -1, Index = -1 });
            if (text.Length == 0) break;
            var name = text.Split(' ')[0];
            if (name.StartsWith('v')) name = name[1..];
            foreach (var shape in shapes) {
                // The register that VEX names may be left out where it is the first operand, and a shift by a number has only that one.
                string[] alike = [shape, $"rv{shape[1..]}", $"v{shape[1..]}"];
                if (alike.Any(s => known.Contains((name, s))) || !Fits(new(name, shape, ""))) continue;
                return $"{name} {shape}";
            }
        }
        return null;
    }

    static bool Fits(Form form) {
        try {
            var a = new Assembler();
            Put(a, new(form, [1, 2, 3, 0], 0, new Mem(Gpr.Rax, 0)), Full, form.Name, 0);
            a.Finish();
            return true;
        } catch (InvalidOperationException) {
            return false;
        }
    }

    static IEnumerable<Trial> Trials(Form form) {
        Trial One(int k, int[] at, Mem? memory = null) => new(form, at, k * 37 % form.Most, memory);
        var n = 0;
        for (var k = 0; k < Registers; k++) {
            yield return One(n++, [k, 5, 11, 3]);
            yield return One(n++, [6, k, 12, 3]);
            yield return One(n++, [7, 13, k, 3]);
            yield return One(n++, [k, k, k, k]);
            yield return One(n++, [k, (5 * k + 3) % 16, (11 * k + 6) % 16, 3]);
        }
        if (form.Aligned) {
            foreach (var disp in (int[])[0, 64, -64, 127 * 64, 128 * 64, -128 * 64, -129 * 64]) yield return One(n++, [9, 2, 4, 3], new Mem(Gpr.Rax, disp));
            yield break;
        }
        // Offsets around the ends of what one byte holds, counted in operands.
        int[] disps = [0, 1, -1, 2, 8, 16, 32, 64, -64, 127, 128, -128, -129, 127 * form.Memory, 128 * form.Memory, -128 * form.Memory, -129 * form.Memory, 8191];
        foreach (var disp in disps) yield return One(n++, [n % 16, (n + 7) % 16, (n + 3) % 16, 3], new Mem(Gpr.Rax, disp));
        for (var k = 0; k < Registers; k++) {
            if (k == (int)Gpr.Rsp) continue;
            yield return One(n++, [k, 15 - k, 8, 3], new Mem((Gpr)k, disps[k]));
            foreach (var scale in (byte[])[1, 2, 4, 8]) yield return One(n++, [15 - k, k, 8, 3], new Mem((Gpr)((k + 5) % 16 is var b && b == 4 ? 12 : b), disps[(k + scale) % disps.Length], (Gpr)k, scale));
        }
        yield return One(n++, [1, 2, 3, 3], Mem.Of(new Symbol(SymbolKind.Table, "beside")));
    }

    static void Put(Assembler a, Trial t, int size, string name, int past) {
        var of = new Arg[t.Form.Shape.Length];
        for (var k = 0; k < of.Length; k++) {
            of[k] = t.Form.Shape[k] switch {
                'u' => t.Number,
                'm' when t.Memory is { } m => m with { Disp = m.Disp + past },
                _ => (Xmm)t.At[k],
            };
        }
        // No shift below AVX-512 takes memory, so the half of one that does is loaded first.
        if (size == Half && t.Form.Shape == "vmu" && t.Memory is not null) {
            a.Op("movupd", Half, (Xmm)t.At[0], of[1]);
            of[1] = (Xmm)t.At[0];
        }
        a.Op(name, size, of);
    }

    /// <summary>A function that fills the vector registers, does the instruction <paramref name="name"/> of <paramref name="t"/> on <paramref name="size"/> bytes and stores all of them.</summary>
    static (nint At, nuint Size) Made(Trial t, int size, string name, int past, nint room, ref nint beside) {
        Gpr[] saved = [Gpr.Rbx, Gpr.Rbp, Gpr.Rsi, Gpr.Rdi, Gpr.R12, Gpr.R13, Gpr.R14, Gpr.R15];
        var (load, a) = (size == Full ? "movdqu64" : "movupd", new Assembler { Wide = true });
        foreach (var r in saved) a.Push(r);
        a.Move(Gpr.Rax, (ulong)room);
        for (var k = 6; k < Registers; k++) a.Op("movups", 16, new Mem(Gpr.Rax, Kept + 16 * k), (Xmm)k);
        for (var k = 0; k < Registers; k++) a.Op(load, size, (Xmm)k, new Mem(Gpr.Rax, Given + Full * k));
        // The base ends in the middle with the index, which counts so many bytes.
        if (t.Memory is { Symbol: null } m) {
            if (m.Index is { } i) a.Move(i, 24);
            a.Move(m.Base, (ulong)(room + Middle - (m.Index is null ? 0 : 24 * m.Scale)));
        }
        Put(a, t, size, name, past);
        a.Move(Gpr.Rax, (ulong)room);
        for (var k = 0; k < Registers; k++) a.Op(load, size, new Mem(Gpr.Rax, Found + Full * k), (Xmm)k);
        for (var k = 6; k < Registers; k++) a.Op("movups", 16, (Xmm)k, new Mem(Gpr.Rax, Kept + 16 * k));
        a.Op("zeroupper", 4);
        foreach (var r in saved.Reverse()) a.Pop(r);
        a.Return();
        var (code, fixups, _) = a.Finish();
        var at = fixups.Count == 0 ? CodePages.Allocate((nuint)code.Length) : beside;
        if (fixups.Count > 0) beside += Page;
        foreach (var f in fixups) BitConverter.GetBytes(checked((int)(room + Middle + f.Past - (at + f.Next)))).CopyTo(code, f.At);
        code.CopyTo(new Span<byte>((void*)at, code.Length));
        CodePages.Protect(at, (nuint)code.Length, executable: true);
        return (at, (nuint)code.Length);
    }

    static bool Agrees(Trial t, nint room, ref nint beside, Random random) {
        var all = new Span<byte>((void*)room, Room);
        var registers = all.Slice(Given, Full * Registers);
        var memory = all.Slice(Middle - Around, 2 * Around);
        var (given, before) = (new byte[Full * Registers], new byte[2 * Around]);
        random.NextBytes(given);
        random.NextBytes(before);
        void Run(nint room, ref nint beside, int size, string name, int past) {
            var (code, length) = Made(t, size, name, past, room, ref beside);
            ((delegate* unmanaged<void>)code)();
            if (t.Memory is not { Symbol: not null }) CodePages.Free(code, length);
        }
        // The second way.
        var (wanted, after) = (given.ToArray(), before);
        if (t.Form.Way is Way.Put or Way.Take) {
            // The second operand gets, or the first one is, a part of the other one.
            var (from, part) = (t.Form.Way == Way.Put ? t.At[2] : t.At[1], t.Form.Memory);
            if (t.Form.Way == Way.Put) {
                given.AsSpan(Full * t.At[1], Full).CopyTo(wanted.AsSpan(Full * t.At[0]));
                (t.Memory is { } m ? before.AsSpan(Place(m), part) : given.AsSpan(Full * from, part)).CopyTo(wanted.AsSpan(Full * t.At[0] + part * t.Number));
            } else if (t.Memory is { } m) {
                after = before.ToArray();
                given.AsSpan(Full * from + part * t.Number, part).CopyTo(after.AsSpan(Place(m)));
            } else {
                // The rest of a register that gets a part is zeros.
                wanted.AsSpan(Full * t.At[0], Full).Clear();
                given.AsSpan(Full * from + part * t.Number, part).CopyTo(wanted.AsSpan(Full * t.At[0]));
            }
        } else {
            before.CopyTo(memory);
            for (var half = 0; half < 2; half++) {
                registers.Clear();
                var whole = t.Form.Way == Way.Same;
                for (var k = 0; k < Registers; k++) given.AsSpan(Full * k + (whole ? 0 : Half * half), Half).CopyTo(registers[(Full * k)..]);
                Run(room, ref beside, Half, t.Form.Half, whole ? 0 : Half * half);
                for (var k = 0; k < Registers; k++) if (!whole || k == t.At[0]) all.Slice(Found + Full * k, Half).CopyTo(wanted.AsSpan(Full * k + Half * half));
            }
            after = memory.ToArray();
        }
        before.CopyTo(memory);
        given.CopyTo(registers);
        all.Slice(Found, Full * Registers).Clear();
        Run(room, ref beside, Full, t.Form.Name, 0);
        return all.Slice(Found, Full * Registers).SequenceEqual(wanted) && memory.SequenceEqual(after);
    }

    /// <summary>Where an operand begins in the memory around the middle.</summary>
    static int Place(Mem m) => Around + m.Disp;
}
