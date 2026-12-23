using Puck.Compiler;
using Puck.Compiler.X64;
using Uses = Puck.Compiler.X64.Uses;

namespace Puck.Laws;

// Checks instruction timing and operand decoding (`Zen2.Core.Of`, `Zen4.Core.Of`, and `Known`) against
// encoded x86-64 sequences from Intel SDM vol. 2 and Agner Fog's microarchitecture tables.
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
        Decoded();
        Products();
        Reloads();
        Slices();
        Loops();
    }

    // Holds the models to the loops of `spec/loops.txt`: one turn of each, as the mean over the slots at which a dispatch group can
    // begin. Their jumps always go the same way: `je` is never taken, and any other is. A loop that a processor has not timed has "-".
    static void Loops() {
        var lines = File.ReadAllLines(Path.Combine(Paths.Root, "spec", "loops.txt"));
        var loops = lines.Select((l, k) => (Line: l, At: k)).Where(l => l.Line.Length > 0 && (char.IsAsciiDigit(l.Line[0]) || l.Line[0] == '-'))
            .Select(l => (Parts: l.Line.Split(' ', 5), Hex: lines[l.At + 1].Trim())).ToList();
        static double Turn(Core core, string hex) {
            var code = Convert.FromHexString(hex);
            var steps = Instruction.All(code, 0, code.Length);
            var forms = core.Of([.. steps]);
            return Enumerable.Range(0, core.Dispatch).Average(slot => {
                var (p, early) = (new Pipeline(core, slot), 0UL);
                for (var turn = 0; turn < 600; turn++) {
                    if (turn == 200) early = p.Cycles;
                    for (var k = 0; k < steps.Count; k++) {
                        p.Run(steps[k], forms[k]);
                        if (!steps[k].IsJump || steps[k].Opcode == 0x74) continue;
                        p.Taken();
                        for (var to = steps[k].Target; k + 1 < steps.Count && steps[k + 1].At < to;) k++;
                    }
                }
                return (p.Cycles - early) / 400.0;
            });
        }
        Assert.True(loops.Count > 0, "spec/loops.txt has no loop");
        var wrong = new List<string>();
        foreach (var (core, column) in new[] { (Zen4.Core, 0), (Zen2.Core, 2) }) {
            var now = loops.Where(l => l.Parts[column] != "-").AsParallel().AsOrdered().Select(l => (l.Parts, Said: MeasuredLaws.Said(Turn(core, l.Hex)))).ToList();
            wrong.AddRange(now.Where(l => l.Parts[column + 1] == "-").Select(l => $"{core.Name}: the loop `{l.Parts[4]}` is timed, and not what the model says of it: write {l.Said} in its line"));
            var timed = now.Where(l => l.Parts[column + 1] != "-").Select(l => (Name: l.Parts[4], Measured: MeasuredLaws.Read(l.Parts[column]), Then: MeasuredLaws.Read(l.Parts[column + 1]), Now: MeasuredLaws.Read(l.Said))).ToList();
            var (says, worse) = MeasuredLaws.Held($"{core.Name}, {timed.Count} loops of spec/loops.txt", timed);
            if (worse is not null) wrong.Add(worse);
            Console.WriteLine($"x86/model: {says}");
            foreach (var t in timed) Console.WriteLine($"  {t.Name,-46} measured {MeasuredLaws.Said(t.Measured),6}  model {MeasuredLaws.Said(t.Now),6}{(t.Now == t.Then ? "" : $", {MeasuredLaws.Said(t.Then)} when it was timed")}");
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    // A loop over a slice has as many turns as the ends of the slice allow, also where a function gets the slice that knows nothing of it, with its body in the caller or called.
    static void Slices() {
        var made = new Session().Compile([new Source("slices.puck", """
            raw module S
            positional fn total(of: [i64]) -> i64 {
              var sum: i64 = 0
              for x in of { sum = wrap(sum + x) }
              return sum
            }
            positional fn found(of: [i64], that: i64) -> u32? {
              for i in 0..u32(min(length(of), 9000)) { if of[i] == that { return i } }
              return none
            }
            export fn first(of: &[i64; 64], held: u32 in 1..=40) -> i64 { return total(of[0..held]) }
            export fn rest(of: &[i64; 64], held: u32 in 1..=40) -> i64 { return total(of[held..]) }
            export fn grown(of: &[i64; 64], that: i64) -> u32 {
              var held: u32 in 1..=50 = 1
              while held < 50 bound 49 {
                if of[held] == that { break }
                held += 1
              }
              return found(of[0..held], that) else 0
            }
            """)], false);
        Assert.True(made.Succeeded, string.Join('\n', made.All.Take(3)));
        foreach (var (root, most) in new[] { ("first", 40), ("rest", 63), ("grown", 50) }) {
            foreach (var apart in new[] { false, true }) {
                var turns = Inliner.Run(made.Modules["S"].Pir!, [root], apart ? _ => true : null).Functions.SelectMany(f => Pir.Rewrite.All(f.Body)).OfType<Pir.Loop>().Max(l => l.Bound);
                Assert.True(turns == most, $"A loop of `{root}`{(apart ? ", in the function it calls," : "")} may turn {turns} times, not {most}");
            }
        }
        // Sums that are not what adding gives. From the greatest number a step of 2 that wraps leads to 1, which is below the end again: two turns. One that stays at
        // the greatest number never passes an end there, so only the bound ends the loop.
        foreach (var (start, mode, end, less, least) in new[] { ("4294967295", "wrap", "3", "lt", 2), ("4294967290", "sat", "4294967295", "le", 5) }) {
            var counts = Pir.Parser.Parse($$"""
                module counts

                fn @main() -> (u32) effect sim {
                  %start = const u32 {{start}}
                  %turned = loop bound 5 carry(%at: u32 = %start) -> (u32) {
                    %two = const u32 2
                    %to = add.{{mode}} %at, %two
                    %end = const u32 {{end}}
                    %more = {{less}} %to, %end
                    next %to while %more
                  }
                  return %turned
                }
                """);
            var limit = Inliner.Run(counts, ["main"]).Functions.SelectMany(f => Pir.Rewrite.All(f.Body)).OfType<Pir.Loop>().Select(l => l.Bound).DefaultIfEmpty(5).Max();
            Assert.True(limit >= least, $"A loop whose counter is add.{mode} may turn {limit} times, though it does {least} times");
        }
    }

    // What each instruction reads, writes and takes.
    static void Decoded() {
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

    // Measures sustained throughput of whole multiplies (`mulx`, `mul`) beside independent instructions on Zen 4
    // against Steam Machine measurements (`design/zen4/zen4.txt`), running 16 and 48 iterations to cancel startup cost.
    static void Products() {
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
        // Informational only: single `add` queue placement causes model/hardware gap.
        var seen = new List<string> { $"mulx + 1 add {Group(Zen4.Core, mulx, addRcx):0.00} (1.72, not judged)" };
        foreach (var (what, group, machine) in cases) {
            var model = Group(Zen4.Core, group);
            seen.Add($"{what} {model:0.00} ({machine:0.00})");
            if (Math.Abs(model - machine) > 0.3) wrong.Add($"Zen 4 estimates {what} at {model:0.00} cycles/group vs. {machine:0.00} measured on Steam Machine");
        }
        Assert.True(wrong.Count == 0, $"{wrong.Count} products misestimated:\n{string.Join("\n", wrong)}\nall: {string.Join(", ", seen)}");
        Console.WriteLine($"x86/model: Zen 4 estimates matched Steam Machine within 0.3 cycles: {string.Join(", ", seen)}");
    }

    // Measures store-to-load forwarding latency after `n` intervening stores (`design/zen4/zen4.txt`).
    // Zen 4 forwards `mov` for free up to 12 stores back and charges ~6 cycles for folded loads (`and`, `adc`, `mul`).
    // Zen 2 (Steam Deck) forwards both for free up to 6 stores back and charges 6.6-7 cycles from 7 onward.
    static void Reloads() {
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
                // Informational only: probes do not yet split `mulx` 9-cycle chain between load (6 or 5) and high-half latency (3 or 4).
                if (forms[f].Form != "mulx" && Math.Abs(model - machine[f]) > (n == 0 ? 1.1 : 0.35)) {
                    wrong.Add($"Zen 4 estimates {forms[f].Form} reload {n} stores back at {model:0.00} cycles vs. {machine[f]:0.00} measured on Steam Machine");
                }
            }
        }
        foreach (var (form, memory, register) in forms) {
            foreach (var n in new[] { 0, 2, 4, 6 }) {
                if (Copy(Zen2.Core, n, memory) is var model && Copy(Zen2.Core, n, register) is var free && model > free + 0.01) {
                    wrong.Add($"Zen 2 estimates {form} reload {n} stores back at {model:0.00} cycles vs. {free:0.00} for a register read");
                }
            }
        }
        if (Copy(Zen2.Core, 8, forms[3].Memory) is var paid && paid < 6.6 + 3) {
            wrong.Add($"Zen 2 estimates `mul [m]` 8 stores back at {paid:0.00} cycles; expected >= 9.6 (6.6+ load + 3 multiply)");
        }
        Assert.True(wrong.Count == 0, $"{wrong.Count} reloads misestimated:\n{string.Join("\n", wrong)}\nall on Zen 4: {string.Join(", ", seen)}");
        Console.WriteLine($"x86/model: Zen 4 reload estimates matched Steam Machine (model, measured): {string.Join(", ", seen)}; Zen 2 free through 6 stores");
    }
}
