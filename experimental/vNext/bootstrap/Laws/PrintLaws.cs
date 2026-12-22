using Puck.Compiler.X64;

namespace Puck.Laws;

// Checks `puckc ask --code` disassembly formatting (`Listing`): every instruction in the node, `x86/forms`,
// and `Families` prints by mnemonic, reference bytes match Intel SDM vol. 2, `Bits.spread2` targets Zen 2,
// and `Morton.encode2` emits `pdep` only with `--upper` (Zen 4).
public static class PrintLaws {
    static readonly (byte[] Bytes, string Text)[] Written = [
        ([0x33, 0xC0], "xor eax, eax"),
        ([0x48, 0x8B, 0xC1], "mov rax, rcx"),
        ([0x48, 0x8B, 0x4C, 0x24, 0x08], "mov rcx, qword ptr [rsp + 0x8]"),
        ([0x8B, 0x44, 0x8F, 0x10], "mov eax, dword ptr [rdi + 4*rcx + 0x10]"),
        ([0x48, 0xB8, 0x55, 0x55, 0x55, 0x55, 0x55, 0x55, 0x55, 0x55], "movabs rax, 0x5555555555555555"),
        ([0x66, 0x4C, 0x0F, 0x6E, 0xF7], "movq xmm14, rdi"),
        ([0x66, 0x45, 0x0F, 0x3A, 0x44, 0xF6, 0x00], "pclmulqdq xmm14, xmm14, 0"),
        ([0x48, 0xD3, 0xC7], "rol rdi, cl"),
        ([0xD3, 0xCE], "ror esi, cl"),
        ([0x48, 0x83, 0xE8, 0xFF], "sub rax, -1"),
        ([0xC3], "ret"),
        // Group opcodes keyed by ModR/M `reg` field.
        ([0x81, 0x03, 0x05, 0x00, 0x00, 0x00], "add dword ptr [rbx], 5"),
        ([0xF7, 0x13], "not dword ptr [rbx]"),
        ([0xFF, 0xE0], "jmp rax"),
        ([0x48, 0xD3, 0x23], "shl qword ptr [rbx], cl"),
        ([0x48, 0x0F, 0xBA, 0xF8, 0x03], "btc rax, 3"),
        ([0x0F, 0x94, 0x03], "sete byte ptr [rbx]"),
        // VEX forms whose registers differ, so that each operand prints from its own field.
        ([0xC4, 0xE1, 0x79, 0x7E, 0xC8], "vmovd eax, xmm1"),
        ([0xC4, 0xE1, 0x6A, 0x58, 0xCB], "vaddss xmm1, xmm2, xmm3"),
        ([0xC4, 0xE1, 0x68, 0x57, 0xCB], "vxorps xmm1, xmm2, xmm3"),
        ([0xC4, 0xE1, 0x6D, 0x73, 0xF3, 0x05], "vpsllq ymm2, ymm3, 5"),
    ];

    // Every member of each family that the assembler makes by a parameter: each condition of a jump (short and near), set and cmov; each
    // operation of the ALU, shift and unary groups; each register of push, pop, a move of an immediate and bswap; each width; a register or
    // memory. A member not yet emitted prints by name all the same.
    internal static byte[] Families() {
        var a = new Assembler();
        Mem m = new(Gpr.Rbx, 8);
        bool[] both = [false, true];
        int[] sizes = [1, 4, 8];
        var far = a.NewLabel();
        foreach (var c in Enum.GetValues<Cc>()) a.Jump(c, far);
        foreach (var c in Enum.GetValues<Cc>()) {
            var near = a.NewLabel();
            a.Jump(c, near);
            a.Bind(near);
            a.SetByte(c, Gpr.Rax);
            a.Select(c, Gpr.Rax, Gpr.Rcx);
            a.Select(c, Gpr.Rax, m);
        }
        foreach (var op in Enum.GetValues<Alu>()) {
            foreach (var wide in both) {
                a.Arith(op, Gpr.Rax, Gpr.Rcx, wide);
                a.Arith(op, Gpr.Rax, m, wide);
                a.Arith(op, Gpr.Rax, 5, wide);
                a.Arith(op, Gpr.Rax, 500, wide);
            }
            foreach (var size in sizes) {
                a.Arith(op, m, 5, size);
                a.Arith(op, m, Gpr.Rcx, size);
            }
        }
        foreach (var wide in both) {
            foreach (var op in Enum.GetValues<Shift>()) a.Shifted(op, Gpr.Rax, 3, wide);
            a.Not(Gpr.Rax, wide);
            a.Divide(Gpr.Rcx, false, Assembler.WholeQuotient, wide);
            a.Divide(Gpr.Rcx, true, Assembler.WholeQuotient, wide);
            a.Multiply(Gpr.Rax, Gpr.Rcx, wide);
            a.Multiply(Gpr.Rax, m, wide);
            a.Multiply(Gpr.Rax, Gpr.Rcx, 5, wide);
            a.Multiply(Gpr.Rax, Gpr.Rcx, 500, wide);
            a.Test(Gpr.Rax, Gpr.Rcx, wide);
        }
        foreach (var size in new[] { 4, 8 }) {
            a.RotateByCl(false, Gpr.Rax, size);
            a.RotateByCl(true, Gpr.Rax, size);
            a.LeadingZeros(Gpr.Rax, Gpr.Rcx, size);
            a.TrailingZeros(Gpr.Rax, Gpr.Rcx, size);
            a.CountOnes(Gpr.Rax, Gpr.Rcx, size);
            a.Exchange(m, Gpr.Rcx, size);
            a.Store(m, 5, size);
        }
        foreach (var size in sizes) {
            a.Test(m, Gpr.Rcx, size);
            a.Test(m, 5, size);
            a.Test(Gpr.Rax, 5, size);
        }
        foreach (var size in new[] { 1, 2, 4, 8 }) {
            a.Store(m, Gpr.Rcx, size);
            foreach (var signed in both) {
                a.Load(Gpr.Rax, m, size, signed);
                a.Extend(Gpr.Rax, Gpr.Rcx, size, signed);
            }
        }
        foreach (var signed in both) {
            a.MultiplyWide(Gpr.Rcx, signed);
            a.MultiplyWide(m, signed);
        }
        a.Negate(Gpr.Rax);
        a.BitTest(Gpr.Rax, 3);
        a.Call(Gpr.Rax);
        a.Call(m);
        foreach (var r in Enum.GetValues<Gpr>()) {
            a.Push(r);
            a.Pop(r);
            a.Move(r, 5UL);
            a.Move(r, 0x1234_5678_9ABCUL);
            a.SwapBytes(r, 4);
            a.SwapBytes(r, 8);
        }
        foreach (var op in Enum.GetValues<Sse>()) a.Arith(op, Xmm.X1, Xmm.X2);
        a.Sqrt(Xmm.X1, Xmm.X2);
        foreach (var extracts in both) {
            foreach (var wide in both) a.Deposit(Gpr.Rax, Gpr.Rcx, Gpr.Rdx, extracts, wide, 3);
        }
        a.Bind(far);
        a.Return();
        return a.Finish().Code;
    }

    public static void Printed() {
        var wrong = new List<string>();
        foreach (var (bytes, text) in Written) {
            var said = Listing.Text(Instruction.Read(bytes, 0), bytes);
            if (said != text) wrong.Add($"{Convert.ToHexString(bytes)} prints `{said}`, not `{text}`");
        }
        var (node, _) = MappedModules.Headless.Value;
        var codes = node.Modules.Values.Where(m => m.Machine is not null).SelectMany(m => m.Machine!.Functions.Select(f => ($"{m.Name}.{f.Name}", m.Machine.Text[f.Offset..(f.Offset + f.Size)])))
            .Concat(X64Forms.Compiled().Select(f => ($"form {f.Name}", f.Code))).Append(("the families", Families()));
        var (functions, instructions) = (0, 0);
        foreach (var (name, code) in codes) {
            functions++;
            for (var at = 0; at < code.Length;) {
                var i = Instruction.Read(code, at);
                if (!Listing.Knows(i)) wrong.Add($"{name}: at {at} `{Listing.Text(i, code)}` has no name");
                instructions++;
                at = i.Next;
            }
        }
        // Verify `Bits.spread2` disassembles for Zen 2 (baseline target) with source line annotations.
        var listed = new List<string>();
        Compiler.CodeListing.Say(Paths.Root, "Bits.spread2", false, listed.Add);
        if (listed.Count == 0 || !listed[0].Contains("for the baseline target", StringComparison.Ordinal) || !listed.Any(l => l.Contains("pclmulqdq xmm", StringComparison.Ordinal))
            || !listed.Any(l => l.StartsWith("\nsrc/std/bits.puck:", StringComparison.Ordinal)) || listed.Any(l => System.Text.RegularExpressions.Regex.IsMatch(l, "^  [0-9a-f]{4}  \\("))) {
            wrong.Add($"puckc ask Bits.spread2 --code lists:\n{string.Join("\n", listed)}");
        }
        // A number in the code that a constant of the function is worth carries the constant's name and formula, and no other line does.
        var known = new List<string>();
        Compiler.CodeListing.Say(Paths.Root, "Aliases.offset", false, known.Add, [Path.Combine(Paths.Root, "cases", "aliases.puck")]);
        var numbered = known.Where(l => System.Text.RegularExpressions.Regex.IsMatch(l, @"^  [0-9a-f]{4}  ")).ToList();
        if (numbered.Count(l => l.EndsWith("  ; in_page = page - 1", StringComparison.Ordinal)) != 1 || numbered.Any(l => l.Contains(" ; ", StringComparison.Ordinal) != System.Text.RegularExpressions.Regex.IsMatch(l, @"\b(4095|0xfff)\b"))) {
            wrong.Add($"puckc ask Aliases.offset --code names `in_page` beside the instruction that holds 4095 and nowhere else:\n{string.Join("\n", known)}");
        }
        // Two constants of one function, each beside its own number: `Views.copy` compares with 32, which is `vector`, and with 64, which is `chunk`.
        var both = new List<string>();
        Compiler.CodeListing.Say(Paths.Root, "Views.copy", false, both.Add);
        var (vector, chunk) = (both.Where(l => l.Contains("; vector = size(u64x4)", StringComparison.Ordinal)).ToList(), both.Where(l => l.Contains("chunk = 2 * vector", StringComparison.Ordinal)).ToList());
        if (vector.Count == 0 || chunk.Count == 0 || vector.Any(l => !l.Contains(", 32 ", StringComparison.Ordinal)) || chunk.Any(l => !l.Contains(", 64 ", StringComparison.Ordinal))) {
            wrong.Add($"puckc ask Views.copy --code names `vector` beside 32 and `chunk` beside 64, and neither beside another number:\n{string.Join("\n", both.Where(l => l.Contains(" ; ", StringComparison.Ordinal)))}");
        }
        // `--upper`: `Morton.encode2` emits `pdep` on Zen 4 and plain operations on Zen 2.
        foreach (var upper in new[] { false, true }) {
            var key = new List<string>();
            Compiler.CodeListing.Say(Paths.Root, "Morton.encode2", upper, key.Add);
            var (end, deposits) = (upper ? "for the upper target (Zen 4" : "for the baseline target (Zen 2", key.Any(l => System.Text.RegularExpressions.Regex.IsMatch(l, "^  [0-9a-f]{4}  pdep ")));
            if (key.Count == 0 || !key[0].Contains(end, StringComparison.Ordinal) || deposits != upper) {
                wrong.Add($"puckc ask Morton.encode2 --code{(upper ? " --upper" : "")} lists:\n{string.Join("\n", key)}");
            }
        }
        Assert.True(wrong.Count == 0, $"{wrong.Count} wrong:\n{string.Join("\n", wrong.Take(12))}");
        Console.WriteLine($"x86/printed: {instructions} instructions of the node, the forms and the families print by name, and {Written.Length} written out print as the SDM spells them");
    }
}
