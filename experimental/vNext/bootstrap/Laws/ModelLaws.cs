using Puck.Compiler.X64;

namespace Puck.Laws;

// x86/model: the price model reads instructions as the processor does. Each case is an instruction or a short sequence
// written out in bytes (Intel SDM vol. 2), and what Zen2.Of and Known make of it.
public static class ModelLaws {
    static Instruction Read(params byte[] code) => Instruction.Read(code, 0);

    static Known Ran(params byte[][] code) {
        var known = new Known();
        foreach (var bytes in code) {
            var i = Instruction.Read(bytes, 0);
            known.Run(i, Zen2.Of(i).Uses);
        }
        return known;
    }

    public static void Model() {
        var wrong = new List<string>();
        void Check(bool holds, string what) {
            if (!holds) wrong.Add(what);
        }
        // A VEX form names its first source in vvvv and does not read its destination. vpxor ymm1, ymm2, ymm1 reads ymm2 and ymm1, so it is no
        // zero idiom; vpxor ymm1, ymm1, ymm1 is one, and so is the legacy pxor xmm1, xmm1.
        var vex = Zen2.Of(Read(0xC4, 0xE1, 0x6D, 0xEF, 0xC9));
        Check(vex.Latency > 0 && vex.Uses.HasFlag(Uses.FirstIn), "vpxor ymm1, ymm2, ymm1 is taken for a zero idiom, or does not read ymm2");
        Check(Zen2.Of(Read(0xC4, 0xE1, 0x75, 0xEF, 0xC9)).Latency == 0, "vpxor ymm1, ymm1, ymm1 is not taken for a zero idiom");
        Check(Zen2.Of(Read(0x66, 0x0F, 0xEF, 0xC9)).Latency == 0, "pxor xmm1, xmm1 is not taken for a zero idiom");
        var add = Zen2.Of(Read(0xC4, 0xE1, 0x6D, 0xD4, 0xCB));
        Check(add.Uses.HasFlag(Uses.FirstIn) && !add.Uses.HasFlag(Uses.RegIn), "vpaddq ymm1, ymm2, ymm3 does not read ymm2, or reads ymm1");
        Check(Zen2.Of(Read(0x66, 0x0F, 0xD4, 0xCB)).Uses.HasFlag(Uses.RegIn), "paddq xmm1, xmm3 does not read xmm1");
        // sha256rnds2 xmm1, xmm2 reads xmm0 without naming it.
        Check(Zen2.Of(Read(0x0F, 0x38, 0xCB, 0xCA)).Uses.HasFlag(Uses.FirstIn), "sha256rnds2 does not read xmm0");
        // movsxd rax, [rbx] loads 4 bytes, whatever REX.W says of the result.
        Check(Read(0x48, 0x63, 0x03).Size == 4, $"movsxd rax, [rbx] loads {Read(0x48, 0x63, 0x03).Size} bytes");
        // A write of a 32-bit register clears its upper half: mov eax, ecx after rcx = -1, and mov edx, -1.
        var moved = Ran([0x48, 0xC7, 0xC1, 0xFF, 0xFF, 0xFF, 0xFF], [0x8B, 0xC1]);
        Check(moved[0] is { IsNumber: true, By: 0xFFFFFFFF }, $"mov eax, ecx after rcx = -1 leaves rax {moved[0].By}");
        var set = Ran([0xC7, 0xC2, 0xFF, 0xFF, 0xFF, 0xFF]);
        Check(set[2] is { IsNumber: true, By: 0xFFFFFFFF }, $"mov edx, -1 leaves rdx {set[2].By}");
        // A 32-bit compare sees the low halves: after rcx = 2^32, cmp ecx, 1 finds ecx below 1, so jb is taken.
        var compared = Ran([0x48, 0xB9, 0, 0, 0, 0, 1, 0, 0, 0], [0x83, 0xF9, 0x01]);
        Check(compared.Flags?.Holds(0x72) == true, $"cmp ecx, 1 after rcx = 2^32 says jb {compared.Flags?.Holds(0x72)}");
        // pdep rax, rcx, rdx and pext rax, rcx, rdx read the bits from vvvv (rcx) and the mask from r/m (rdx), write rax without reading it, and run in
        // microcode on Zen 2.
        foreach (var (bytes, name, uops) in new[] { (new byte[] { 0xC4, 0xE2, 0xF3, 0xF5, 0xC2 }, "pdep", 6), (new byte[] { 0xC4, 0xE2, 0xF2, 0xF5, 0xC2 }, "pext", 7) }) {
            var (i, t) = (Read(bytes), Zen2.Of(Read(bytes)));
            Check((i.Reg, i.First, i.Rm) == (0, 1, 2) && t.Uses.HasFlag(Uses.RmIn | Uses.FirstIn | Uses.RegOut) && !t.Uses.HasFlag(Uses.RegIn) && (t.Latency, t.Holds, t.Counts) == (18, 19, uops),
                $"{name} rax, rcx, rdx reads reg {i.Reg}, first {i.First}, rm {i.Rm}, uses {t.Uses}, takes {t.Latency}, holds {t.Holds}, counts {t.Counts}");
        }
        Assert.True(wrong.Count == 0, $"{wrong.Count} misreadings:\n{string.Join("\n", wrong)}");
        Console.WriteLine("x86/model: VEX sources, zero idioms, sha256rnds2's xmm0, pdep and pext, movsxd's 4-byte load and 32-bit writes and compares read right");
    }
}
