using Puck.Compiler.X64;

namespace Puck.Laws;

// x86/printed: `puckc ask --code` prints emitted code through Listing's table, and lists Bits.spread2 for the low end. Every instruction of the node and of every x86/forms form prints
// by name, none as bytes, and a few written out in bytes (Intel SDM vol. 2) print as the SDM spells them.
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
    ];

    public static void Printed() {
        var wrong = new List<string>();
        foreach (var (bytes, text) in Written) {
            var said = Listing.Text(Instruction.Read(bytes, 0), bytes);
            if (said != text) wrong.Add($"{Convert.ToHexString(bytes)} prints `{said}`, not `{text}`");
        }
        var (node, _) = MappedModules.Headless.Value;
        var codes = node.Modules.Values.Where(m => m.Machine is not null).SelectMany(m => m.Machine!.Functions.Select(f => ($"{m.Name}.{f.Name}", m.Machine.Text[f.Offset..(f.Offset + f.Size)])))
            .Concat(X64Forms.Compiled().Select(f => ($"form {f.Name}", f.Code)));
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
        // The verb itself: Bits.spread2 lists for the low end, by name, under its source line.
        var listed = new List<string>();
        Compiler.CodeListing.Say(Paths.Root, "Bits.spread2", listed.Add);
        if (listed.Count == 0 || !listed[0].Contains("for the low end", StringComparison.Ordinal) || !listed.Any(l => l.Contains("pclmulqdq xmm", StringComparison.Ordinal))
            || !listed.Any(l => l.StartsWith("\nsrc/std/bits.puck:", StringComparison.Ordinal)) || listed.Any(l => System.Text.RegularExpressions.Regex.IsMatch(l, "^  [0-9a-f]{4}  \\("))) {
            wrong.Add($"puckc ask Bits.spread2 --code lists:\n{string.Join("\n", listed)}");
        }
        Assert.True(wrong.Count == 0, $"{wrong.Count} wrong:\n{string.Join("\n", wrong.Take(12))}");
        Console.WriteLine($"x86/printed: {instructions} instructions of {functions} functions of the node and the forms print by name, and {Written.Length} written out print as the SDM spells them");
    }
}
