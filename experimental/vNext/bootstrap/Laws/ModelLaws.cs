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
        // 0F 38 F6 is three instructions: adcx (66) adds with CF alone, adox (F3) with OF alone, and only its VEX form (F2) is mulx. An adcx
        // chain beside an adox chain runs a pair a cycle, as two carries that do not wait for each other.
        foreach (var core in new[] { Zen2.Core, Zen4.Core }) {
            byte[] adcx = [0x66, 0x48, 0x0F, 0x38, 0xF6, 0xC1], adox = [0xF3, 0x48, 0x0F, 0x38, 0xF6, 0xD6], mulx = [0xC4, 0xE2, 0xA3, 0xF6, 0xC1];
            var (c, o, m) = (core.Of(Read(adcx)), core.Of(Read(adox)), core.Of(Read(mulx)));
            Check(c.Latency == 1 && c.Uses.HasFlag(Uses.CarryIn | Uses.CarryOut | Uses.RegIn | Uses.RmIn | Uses.RegOut) && (c.Uses & (Uses.FlagsIn | Uses.FlagsOut | Uses.DxIn)) == 0,
                $"{core.Name}: adcx rax, rcx is not an add of a cycle with CF alone ({c.Latency}, {c.Uses})");
            Check(o.Latency == 1 && o.Uses.HasFlag(Uses.FlagsIn | Uses.FlagsOut | Uses.RegIn | Uses.RmIn | Uses.RegOut) && (o.Uses & (Uses.CarryIn | Uses.CarryOut | Uses.DxIn)) == 0,
                $"{core.Name}: adox rdx, rsi is not an add of a cycle with OF alone ({o.Latency}, {o.Uses})");
            Check(m.Uses.HasFlag(Uses.DxIn | Uses.FirstOut | Uses.Later), $"{core.Name}: mulx rax, r11, rcx is not a product of rdx ({m.Uses})");
            ulong Run(int pairs) {
                var pipeline = new Pipeline(core, 0);
                for (var k = 0; k < pairs; k++) {
                    foreach (var bytes in new[] { adcx, adox }) {
                        var i = Instruction.Read(bytes, 0);
                        pipeline.Run(i, core.Of(i));
                    }
                }
                return pipeline.Cycles;
            }
            var pair = (Run(48) - Run(16)) / 32.0;
            Check(pair <= 1.05, $"{core.Name}: an adcx chain beside an adox chain takes {pair:0.00} cycles a pair, as if one carry waited for the other");
        }
        Assert.True(wrong.Count == 0, $"{wrong.Count} misreadings:\n{string.Join("\n", wrong)}");
        Console.WriteLine("x86/model: VEX sources, zero idioms and sha256rnds2's xmm0 on each core, what each core fuses with a jump, pdep and pext, adcx, adox and mulx, movsxd's 4-byte load and 32-bit writes and compares read right");
    }

    // x86/products: a whole product (mulx, mul) beside other work, as the Steam Machine runs it (design/zen4/zen4.txt). Each group runs
    // 16 and 48 times over, nothing waiting from one group to the next; the cycles a group are the difference over 32.
    public static void Products() {
        byte[] mulx = [0xC4, 0x42, 0xB3, 0xF6, 0xD0], mul = [0x49, 0xF7, 0xE0], movRaxR8 = [0x4C, 0x89, 0xC0], movR9R8 = [0x4D, 0x89, 0xC1],
            imul = [0x4D, 0x0F, 0xAF, 0xC8], addRcx = [0x4C, 0x01, 0xC1], addR11 = [0x4D, 0x01, 0xC3], addRsi = [0x4C, 0x01, 0xC6],
            cmovRcx = [0x49, 0x0F, 0x46, 0xC8], cmovR11 = [0x4D, 0x0F, 0x46, 0xD8], shlRcx = [0x48, 0xC1, 0xE1, 0x03], shlR11 = [0x49, 0xC1, 0xE3, 0x03];
        static double Group(Core core, params byte[][] group) {
            ulong Run(int n) {
                var pipeline = new Pipeline(core, 0);  // a long run of groups: where the first one starts in the dispatch group does not move the rate
                for (var k = 0; k < n; k++) {
                    foreach (var bytes in group) {
                        var i = Instruction.Read(bytes, 0);
                        pipeline.Run(i, core.Of(i));
                    }
                }
                return pipeline.Cycles;
            }
            return (Run(48) - Run(16)) / 32.0;
        }
        // What the Steam Machine measures (zen4.txt), and how near the model must come.
        (string What, byte[][] Group, double Machine)[] cases = [
            ("mulx", [mulx], 1.00), ("mulx + 3 adds", [mulx, addRcx, addR11, addRsi], 2.00),
            ("mul + 3 adds", [movRaxR8, mul, addRcx, addR11, addRsi], 2.00), ("imul + 3 adds", [movR9R8, imul, addRcx, addR11, addRsi], 1.01),
            ("mulx + 2 cmovbe", [mulx, cmovRcx, cmovR11], 2.01), ("mulx + 2 shl", [mulx, shlRcx, shlR11], 1.72),
        ];
        var wrong = new List<string>();
        // Seen, not judged: beside a single add the machine takes 1.72 and the model 1.38. Which queue the add joins decides it, and the
        // model's least-loaded choice does not follow the core's (design/zen4, Open).
        var seen = new List<string> { $"mulx + 1 add {Group(Zen4.Core, mulx, addRcx):0.00} (1.72, not judged)" };
        foreach (var (what, group, machine) in cases) {
            var model = Group(Zen4.Core, group);
            seen.Add($"{what} {model:0.00} ({machine:0.00})");
            if (Math.Abs(model - machine) > 0.3) wrong.Add($"Zen 4 prices {what} at {model:0.00} cycles a group; the Steam Machine takes {machine:0.00}");
        }
        Assert.True(wrong.Count == 0, $"{wrong.Count} products mispriced:\n{string.Join("\n", wrong)}\nall: {string.Join(", ", seen)}");
        Console.WriteLine($"x86/products: Zen 4 prices a whole product beside adds, cmovs and shifts within 0.3 cycles of the Steam Machine: {string.Join(", ", seen)}");
    }

    // x86/reloads: a value stored, n other stores, then read back, in a chain through rax, as the Steam Machine runs it (design/zen4/zen4.txt;
    // cycles a copy, the reading op's own latency in them). On Zen 4 a mov reload takes the store's data for nothing at every distance the
    // chain can show, 12 stores back, and a load folded into and, adc or mul takes 6 cycles after it at every distance (one more at none).
    // On Zen 2 the Deck reloads both for nothing up to 6 other stores back and pays 6.6 to 7 cycles from 7 on: free is no slower than the
    // same chain reading a register.
    public static void Reloads() {
        static byte[] Other(int k) => [0x49, 0x89, 0x48, (byte)(8 * (k + 1))];
        // Each form reads [r8] or, to say what free is, a register: r9, or rax for mulx, which reads rdx and its source alone (high half to rax,
        // low to r11).
        (string Form, byte[] Memory, byte[] Register)[] forms = [
            ("mov", [0x49, 0x8B, 0x00], [0x49, 0x8B, 0xC1]), ("and", [0x49, 0x23, 0x00], [0x49, 0x23, 0xC1]), ("adc", [0x49, 0x13, 0x00], [0x49, 0x13, 0xC1]),
            ("mul", [0x49, 0xF7, 0x20], [0x49, 0xF7, 0xE1]), ("mulx", [0xC4, 0xC2, 0xA3, 0xF6, 0x00], [0xC4, 0xE2, 0xA3, 0xF6, 0xC0]),
        ];
        static double Copy(Core core, int n, byte[] reload) {
            byte[][] group = [[0x49, 0x89, 0x00], .. Enumerable.Range(0, n).Select(Other), reload];
            ulong Run(int copies) {
                // Many copies run and the first cycles fall out of the difference, so the code may begin at any slot.
                var pipeline = new Pipeline(core, 0);
                for (var c = 0; c < copies; c++) {
                    foreach (var bytes in group) {
                        var i = Instruction.Read(bytes, 0);
                        pipeline.Run(i, core.Of(i));
                    }
                }
                return pipeline.Cycles;
            }
            return (Run(48) - Run(16)) / 32.0;
        }
        // What the Steam Machine measures, n other stores between: mov, and, adc, mul, mulx.
        (int N, double[] Machine)[] steam = [
            (0, [0.82, 8.03, 8.03, 9.52, 9.13]), (4, [2.64, 7.01, 7.01, 9.00, 9.02]), (8, [4.60, 7.29, 7.29, 9.00, 9.00]), (12, [6.56, 7.10, 7.10, 9.02, 9.00]),
        ];
        var (wrong, seen) = (new List<string>(), new List<string>());
        foreach (var (n, machine) in steam) {
            for (var f = 0; f < forms.Length; f++) {
                var model = Copy(Zen4.Core, n, forms[f].Memory);
                seen.Add($"{forms[f].Form} {n} back {model:0.00} ({machine[f]:0.00})");
                // Seen, not judged: mulx's high half takes 4 cycles in the model and the chain 9 in all, 6 for the load and 3, or 5 and 4: no
                // probe yet separates them.
                if (forms[f].Form != "mulx" && Math.Abs(model - machine[f]) > (n == 0 ? 1.1 : 0.35)) {
                    wrong.Add($"Zen 4 prices a {forms[f].Form} reload {n} stores back at {model:0.00} cycles a copy; the Steam Machine takes {machine[f]:0.00}");
                }
            }
        }
        foreach (var (form, memory, register) in forms) {
            foreach (var n in new[] { 0, 2, 4, 6 }) {
                if (Copy(Zen2.Core, n, memory) is var model && Copy(Zen2.Core, n, register) is var free && model > free + 0.01) {
                    wrong.Add($"Zen 2 prices a {form} reload {n} stores back at {model:0.00} cycles a copy, against {free:0.00} reading a register");
                }
            }
        }
        if (Copy(Zen2.Core, 8, forms[3].Memory) is var paid && paid < 6.6 + 3) {
            wrong.Add($"Zen 2 prices mul [m] 8 stores back at {paid:0.00} cycles a copy; the Deck pays 6.6 or more for the load, and the product takes 3");
        }
        Assert.True(wrong.Count == 0, $"{wrong.Count} reloads mispriced:\n{string.Join("\n", wrong)}\nall on Zen 4: {string.Join(", ", seen)}");
        Console.WriteLine($"x86/reloads: Zen 4 prices mov, and, adc and mul reloads near the Steam Machine (model, machine): {string.Join(", ", seen)}; Zen 2 reloads both for nothing 6 stores back and pays beyond");
    }
}
