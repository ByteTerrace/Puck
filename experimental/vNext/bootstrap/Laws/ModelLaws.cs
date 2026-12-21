using Puck.Compiler.X64;

namespace Puck.Laws;

// x86/model: the price model reads instructions as the processor does. Each case is an instruction or a short sequence
// written out in bytes (Intel SDM vol. 2), and what each core (Zen2.Core.Of, Zen4.Core.Of) and Known make of it.
public static class ModelLaws {
    static Instruction Read(params byte[] code) => Instruction.Read(code, 0);

    static Known Ran(params byte[][] code) {
        var known = new Known();
        foreach (var bytes in code) {
            var i = Instruction.Read(bytes, 0);
            known.Run(i, Zen2.Core.Of(i).Uses);
        }
        return known;
    }

    public static void Model() {
        var wrong = new List<string>();
        void Check(bool holds, string what) {
            if (!holds) wrong.Add(what);
        }
        foreach (var core in new[] { Zen2.Core, Zen4.Core }) {
            // A VEX form names its first source in vvvv and does not read its destination. vpxor ymm1, ymm2, ymm1 reads ymm2 and ymm1, so it is
            // no zero idiom; vpxor ymm1, ymm1, ymm1 is one, and so is the legacy pxor xmm1, xmm1.
            var vex = core.Of(Read(0xC4, 0xE1, 0x6D, 0xEF, 0xC9));
            Check(vex.Latency > 0 && vex.Uses.HasFlag(Uses.FirstIn), $"{core.Name}: vpxor ymm1, ymm2, ymm1 is taken for a zero idiom, or does not read ymm2");
            Check(core.Of(Read(0xC4, 0xE1, 0x75, 0xEF, 0xC9)).Latency == 0, $"{core.Name}: vpxor ymm1, ymm1, ymm1 is not taken for a zero idiom");
            Check(core.Of(Read(0x66, 0x0F, 0xEF, 0xC9)).Latency == 0, $"{core.Name}: pxor xmm1, xmm1 is not taken for a zero idiom");
            var add = core.Of(Read(0xC4, 0xE1, 0x6D, 0xD4, 0xCB));
            Check(add.Uses.HasFlag(Uses.FirstIn) && !add.Uses.HasFlag(Uses.RegIn), $"{core.Name}: vpaddq ymm1, ymm2, ymm3 does not read ymm2, or reads ymm1");
            Check(core.Of(Read(0x66, 0x0F, 0xD4, 0xCB)).Uses.HasFlag(Uses.RegIn), $"{core.Name}: paddq xmm1, xmm3 does not read xmm1");
            // sha256rnds2 xmm1, xmm2 reads xmm0 without naming it.
            Check(core.Of(Read(0x0F, 0x38, 0xCB, 0xCA)).Uses.HasFlag(Uses.FirstIn), $"{core.Name}: sha256rnds2 does not read xmm0");
        }
        // Zen 2 fuses only a compare or test with the jump after it, Zen 4 also an add, or, and, sub or xor, but no instruction that addresses
        // memory relative to rip or has both a displacement and an immediate (Agner Fog's microarchitecture, §22.4 and §24.4).
        Timing[] Fused(Core core, params byte[][] code) => core.Of([.. code.Select(b => Instruction.Read(b, 0))]);
        byte[] subRaxRcx = [0x48, 0x2B, 0xC1], cmpRaxRcx = [0x48, 0x3B, 0xC1], jne = [0x75, 0x00], cmpMemImm = [0x48, 0x83, 0x7B, 0x08, 0x01];
        Check(Fused(Zen2.Core, cmpRaxRcx, jne)[1].Counts == 0 && Fused(Zen2.Core, subRaxRcx, jne)[1].Counts == 1, "Zen 2 fuses other than cmp with jne");
        Check(Fused(Zen4.Core, cmpRaxRcx, jne)[1].Counts == 0 && Fused(Zen4.Core, subRaxRcx, jne)[1].Counts == 0, "Zen 4 does not fuse sub or cmp with jne");
        Check(Fused(Zen4.Core, cmpMemImm, jne)[1].Counts == 1, "Zen 4 fuses cmp qword [rbx + 8], 1 with jne");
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
        // pdep rax, rcx, rdx and pext rax, rcx, rdx read the bits from vvvv (rcx) and the mask from r/m (rdx) and write rax without reading it.
        // On Zen 2 they run in microcode, 11 cycles and 4 more a set bit of the mask: at the longest all 64, and with a mask of 3 set bits as
        // usual mode takes them from Hints.Widths, 23. On Zen 4 they take 3 cycles, one a cycle, whatever the mask.
        foreach (var (bytes, name, uops) in new[] { (new byte[] { 0xC4, 0xE2, 0xF3, 0xF5, 0xC2 }, "pdep", 6), (new byte[] { 0xC4, 0xE2, 0xF2, 0xF5, 0xC2 }, "pext", 7) }) {
            var i = Read(bytes);
            Check((i.Reg, i.First, i.Rm) == (0, 1, 2), $"{name} rax, rcx, rdx reads reg {i.Reg}, first {i.First}, rm {i.Rm}");
            foreach (var (core, longest, three, counts) in new[] { (Zen2.Core, (267, 268), (23, 24), uops), (Zen4.Core, (3, 1), (3, 1), 1) }) {
                var t = core.Of(i);
                var sized = core.Sized(i, t, 3);
                Check(t.Uses.HasFlag(Uses.RmIn | Uses.FirstIn | Uses.RegOut) && !t.Uses.HasFlag(Uses.RegIn) && (t.Latency, t.Holds) == longest && t.Counts == counts
                    && (sized.Latency, sized.Holds) == three, $"{core.Name}: {name} uses {t.Uses}, takes {t.Latency}, holds {t.Holds}, counts {t.Counts}; with 3 set bits {sized.Latency}, {sized.Holds}");
            }
        }
        Assert.True(wrong.Count == 0, $"{wrong.Count} misreadings:\n{string.Join("\n", wrong)}");
        Console.WriteLine("x86/model: VEX sources, zero idioms and sha256rnds2's xmm0 on each core, what each core fuses with a jump, pdep and pext, movsxd's 4-byte load and 32-bit writes and compares read right");
    }
}
